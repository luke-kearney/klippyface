#include <Arduino.h>
#include <new>
#include <WiFi.h>
#include <Wire.h>
#include "config/Board.h"
#include "config/Settings.h"
#include "wifi/WifiManager.h"
#include "display/DisplayManager.h"
#include "display/NodeStatus.h"
#include "comms/ImageStore.h"
#include "comms/ServerClient.h"
#include "comms/ServerDiscovery.h"
#include "engine/ConfigDeserializer.h"
#include "engine/ConfigHealth.h"
#include "engine/MemoryReserve.h"
#include "wifi/CaptivePortal.h"
#include "wifi/ImprovSerial.h"
#include "KlippyfaceVersion.h"
#include <esp_heap_caps.h>

// Allocations larger than this come from PSRAM on boards that have it
static const size_t PSRAM_MALLOC_OVER_BYTES = 64;

// -------------------------------------------------------------------
// Global instances
// -------------------------------------------------------------------
WifiManager wifiManager;
DisplayManager displayManager;
ServerClient serverClient;

// -------------------------------------------------------------------
// Task handles
// -------------------------------------------------------------------
TaskHandle_t wifiTaskHandle = nullptr;
TaskHandle_t displayTaskHandle = nullptr;
TaskHandle_t captivePortalTaskHandle = nullptr;
TaskHandle_t serverClientTaskHandle = nullptr;

// -------------------------------------------------------------------
// Inter-task queues
// -------------------------------------------------------------------
QueueHandle_t configQueue = nullptr;

// -------------------------------------------------------------------
// WiFi Task (Core 0)
// -------------------------------------------------------------------
void wifiTask(void *pvParameters) {
    String ssid = Settings::getWifiSsid();
    String pass = Settings::getWifiPassword();

    if (ssid.length() > 0) {
        wifiManager.begin(ssid, pass);
    } else {
        Serial.println("[WIFI] No credentials saved — skipping WiFi");
    }

    for (;;) {
        wifiManager.tick();
        vTaskDelay(pdMS_TO_TICKS(1000));
    }
}

static const unsigned long DISCOVERY_RETRY_MS = 5000;
static const unsigned long REDISCOVER_AFTER_MS = 30000;
// Status screen: the IP/signal line refreshes this often, a server that hasn't
// answered for this long counts as offline, and a config that hasn't come gets a hint
static const unsigned long SIGNAL_REFRESH_MS = 5000;
static const unsigned long SERVER_OFFLINE_AFTER_MS = 10000;
static const unsigned long CONFIG_HINT_AFTER_MS = 15000;

// Works out what the node is waiting for, for the status screen. Called from
// the server client task only.
static void publishStatus() {
    static String signal;
    static unsigned long signalAt = 0;
    static unsigned long loadingSince = 0;
    unsigned long now = millis();

    if (!WiFi.isConnected()) {
        signalAt = 0;
        loadingSince = 0;
        // From settings, not the WiFi task's copy, which it may still be filling in
        static const String ssid = Settings::getWifiSsid();
        NodeStatus::set(NodeStatus::WifiConnecting, ssid.c_str(),
                        wifiManager.failureText().c_str());
        return;
    }
    if (signalAt == 0 || now - signalAt > SIGNAL_REFRESH_MS) {
        signalAt = now ? now : 1;
        signal = WiFi.localIP().toString() + " " + String(WiFi.RSSI()) + "dBm";
    }

    String server = serverClient.address();
    if (server.isEmpty()) {
        NodeStatus::set(NodeStatus::FindingServer, signal.c_str());
        return;
    }
    if (!serverClient.isConnected()) {
        loadingSince = 0;
        if (serverClient.serverStopped()) {
            NodeStatus::set(NodeStatus::ServerStopped);
        } else {
            bool offline = serverClient.offlineMs() > SERVER_OFFLINE_AFTER_MS;
            NodeStatus::set(offline ? NodeStatus::ServerOffline : NodeStatus::ServerConnecting,
                            server.c_str(), signal.c_str());
        }
        return;
    }
    if (serverClient.isPending()) {
        loadingSince = 0;
        NodeStatus::set(NodeStatus::Pending, Settings::getNodeMac().c_str());
        return;
    }

    switch (displayManager.configState()) {
        case DisplayManager::ConfigState::None:
            if (loadingSince == 0) loadingSince = now ? now : 1;
            // A server older than this firmware doesn't say when a node is pending
            NodeStatus::set(NodeStatus::LoadingConfig,
                            now - loadingSince > CONFIG_HINT_AFTER_MS ? "Accepted on the Nodes page?" : "");
            break;
        case DisplayManager::ConfigState::Empty:
            NodeStatus::set(NodeStatus::NoDisplays);
            break;
        case DisplayManager::ConfigState::Loaded:
            NodeStatus::set(NodeStatus::Online);
            break;
    }
}

// -------------------------------------------------------------------
// Server Client Task (Core 0) — WebSocket to the companion server, which
// also relays printer state from Moonraker
// -------------------------------------------------------------------
void serverClientTask(void *pvParameters) {
    // Wait for WiFi before connecting
    publishStatus();
    while (!wifiManager.waitForConnection(pdMS_TO_TICKS(1000))) {
        Serial.println("[MAIN] Waiting for WiFi...");
        publishStatus();
        vTaskDelay(pdMS_TO_TICKS(100));
    }
    publishStatus();

    serverClient.setConfigQueue(configQueue);
    serverClient.setDisplayManager(&displayManager);
    String host = Settings::getServerHost();
    uint16_t port = Settings::getServerPort();
    bool svUseTls = Settings::getServerUseTls();

    // No saved address: look for the server over mDNS until one answers. The
    // result isn't saved, so a server that moves is found again on next boot.
    if (host.length() == 0) {
        Serial.println("[MAIN] No server address saved — looking for one");
        DiscoveredServer found;
        while (!ServerDiscovery::find(found)) {
            publishStatus();
            vTaskDelay(pdMS_TO_TICKS(DISCOVERY_RETRY_MS));
        }
        host = found.host;
        port = found.port;
        svUseTls = found.useTls;
    }
    serverClient.begin(host, port, svUseTls);
    unsigned long lastDiscovery = millis();

    enum ConnMonitor : uint8_t {
        CONN_ONLINE,
        CONN_WIFI_OFFLINE,
        CONN_SERVER_OFFLINE,
        CONN_MOONRAKER_OFFLINE
    };
    ConnMonitor lastConn = CONN_ONLINE;

    for (;;) {
        serverClient.tick();
        publishStatus();

        // Server unreachable for a while: it may have a new IP, so look again
        if (WiFi.isConnected() && serverClient.offlineMs() > REDISCOVER_AFTER_MS
                && millis() - lastDiscovery > REDISCOVER_AFTER_MS) {
            lastDiscovery = millis();
            Serial.println("[MAIN] Server unreachable — looking for it");
            DiscoveredServer found;
            if (ServerDiscovery::find(found)) {
                serverClient.retarget(found.host, found.port, found.useTls);
            }
        }

        // Connection state monitor — priority: WiFi > server > Moonraker > online
        ConnMonitor newConn;
        if (!WiFi.isConnected())                        newConn = CONN_WIFI_OFFLINE;
        else if (!serverClient.isConnected())           newConn = CONN_SERVER_OFFLINE;
        else if (!serverClient.isMoonrakerConnected())  newConn = CONN_MOONRAKER_OFFLINE;
        else                                            newConn = CONN_ONLINE;

        if (newConn != lastConn) {
            lastConn = newConn;
            displayManager.setMoonrakerConnected(newConn == CONN_ONLINE);
            switch (newConn) {
                case CONN_WIFI_OFFLINE:
                    Serial.println("[MAIN] Connection: WIFI_OFFLINE");
                    displayManager.onStateChange("wifi:disconnected");
                    break;
                case CONN_SERVER_OFFLINE:
                    Serial.println("[MAIN] Connection: SERVER_OFFLINE");
                    displayManager.onStateChange("server:disconnected");
                    break;
                case CONN_MOONRAKER_OFFLINE:
                    Serial.println("[MAIN] Connection: MOONRAKER_OFFLINE");
                    displayManager.onStateChange("moonraker:disconnected");
                    break;
                case CONN_ONLINE:
                    Serial.println("[MAIN] Connection: ONLINE");
                    break;
            }
        }

        vTaskDelay(pdMS_TO_TICKS(50));
    }
}

// -------------------------------------------------------------------
// GPIO Monitor Task (Core 0) — BOOT button: short press wakes the screens,
// 3s hold is a factory reset. A touch (boards with a touch panel) wakes too.
// -------------------------------------------------------------------
static volatile bool touchSeen = false;

static void IRAM_ATTR onTouchInterrupt() {
    touchSeen = true;
}

void gpioMonitorTask(void *pvParameters) {
    pinMode(BOOT_BUTTON_PIN, INPUT_PULLUP);
    unsigned long pressStart = 0;
    bool wasPressed = false;
    bool touchLogged = false;

    if (TOUCH_INT_PIN >= 0) {
        if (TOUCH_RST_PIN >= 0) {
            pinMode(TOUCH_RST_PIN, OUTPUT);
            digitalWrite(TOUCH_RST_PIN, LOW);
            vTaskDelay(pdMS_TO_TICKS(10));
            digitalWrite(TOUCH_RST_PIN, HIGH);
            vTaskDelay(pdMS_TO_TICKS(50));
        }
        pinMode(TOUCH_INT_PIN, INPUT_PULLUP);
        attachInterrupt(digitalPinToInterrupt(TOUCH_INT_PIN), onTouchInterrupt, FALLING);
        Serial.printf("[BOOT] Touch wake on GPIO%d\n", TOUCH_INT_PIN);
    }

    for (;;) {
        if (touchSeen) {
            touchSeen = false;
            displayManager.requestWake();
            if (!touchLogged) {
                touchLogged = true;
                Serial.println("[BOOT] First touch seen");
            }
        }

        bool isPressed = (digitalRead(BOOT_BUTTON_PIN) == LOW);

        if (isPressed && !wasPressed) {
            pressStart = millis();
            Serial.println("[BOOT] GPIO0 held — hold 3s for factory reset");
        }

        if (isPressed && (millis() - pressStart > 3000)) {
            Serial.println("[BOOT] GPIO0 held 3s — factory reset");
            Settings::clear();
            ESP.restart();
        }

        if (!isPressed && wasPressed && (millis() - pressStart >= 30)) {
            displayManager.requestWake();
        }

        wasPressed = isPressed;
        vTaskDelay(pdMS_TO_TICKS(50));
    }
}

// -------------------------------------------------------------------
// Captive Portal Task (Core 0) — only active when not provisioned
// -------------------------------------------------------------------
void captivePortalTask(void *pvParameters) {
    CaptivePortal portal;
    if (!portal.begin()) {
        Serial.println("[PORTAL] Failed to start — rebooting");
        vTaskDelay(pdMS_TO_TICKS(1000));
        ESP.restart();
    }

    for (;;) {
        portal.tick();
        vTaskDelay(pdMS_TO_TICKS(50));
    }
}

// -------------------------------------------------------------------
// Display Task (Core 1) — ~30fps tick + config updates
// -------------------------------------------------------------------
void displayTask(void *pvParameters) {
    TickType_t lastWake = xTaskGetTickCount();
    for (;;) {
        // Check for new config from server
        char* jsonBuf = nullptr;
        if (configQueue && xQueueReceive(configQueue, &jsonBuf, 0) == pdTRUE) {
            if (jsonBuf) {
                // A failed nothrow `new` elsewhere also gives the reserve back
                MemoryReserve::refill();
                NodeConfig nodeCfg;
                bool parsed = ConfigDeserializer::deserialize(jsonBuf, nodeCfg);
                delete[] jsonBuf;
                bool applied = false;
                if (parsed) {
                    Serial.println("[DISPLAY] Applying server config");
                    // Handing the faces to each display copies them: on a board
                    // without PSRAM that can run out too. Uncaught it aborts,
                    // and the node would do the same again on every restart.
                    try {
                        displayManager.applyConfig(nodeCfg);
                        applied = true;
                    } catch (const std::bad_alloc&) {
                        Serial.println("[DISPLAY] Out of memory applying the config");
                        ConfigHealth::fail("too large: ran out of memory applying it");
                    }
                }
                if (applied) {
                    serverClient.setConfigVersion(nodeCfg.config_version);
                    ConfigHealth::ok();
                    serverClient.reannounce();
                } else if (!parsed) {
                    Serial.println("[DISPLAY] Failed to deserialize server config");
                    // A reason is already recorded for a JSON error; this covers JSON that isn't a config
                    char reason[ConfigHealth::REASON_LEN];
                    if (!ConfigHealth::error(reason, sizeof(reason))) ConfigHealth::fail("parse: not a config");
                }
                // Running out gave the reserve back so it could be reported
                MemoryReserve::refill();
                imageStore().resume();
            }
        }

        displayManager.tickAll(millis());
        vTaskDelayUntil(&lastWake, pdMS_TO_TICKS(33));
    }
}

// -------------------------------------------------------------------
// Setup
// -------------------------------------------------------------------
void setup() {
    // Latch battery power first, before anything slow can let it drop
    if (POWER_HOLD_PIN >= 0) {
        pinMode(POWER_HOLD_PIN, OUTPUT);
        digitalWrite(POWER_HOLD_PIN, HIGH);
    }

    Serial.begin(115200);
    delay(1000);
    Serial.println();
    Serial.printf("[BOOT] Klippyface Display System v%s\n", KLIPPYFACE_VERSION);

    // A config with long animations is thousands of small pieces: frames, their
    // elements, their strings. By default only allocations over 4 KB go to
    // PSRAM, so all of those came out of the ~300 KB internal heap and two big
    // animations left it with about 1 KB. Send everything but the smallest
    // there instead; WiFi and the drivers ask for internal memory by name and
    // are unaffected.
    if (psramFound()) heap_caps_malloc_extmem_enable(PSRAM_MALLOC_OVER_BYTES);
    Serial.printf("[BOOT] Board %s, %s rev %d, %d cores, %d MB flash, %d KB PSRAM\n",
                  BOARD_NAME,
                  ESP.getChipModel(),
                  ESP.getChipRevision(),
                  ESP.getChipCores(),
                  ESP.getFlashChipSize() / (1024 * 1024),
                  ESP.getPsramSize() / 1024);

    Settings::begin();

    // Auto-detect and persist MAC address if not already stored
    if (Settings::getNodeMac().length() == 0) {
        String mac = WiFi.macAddress();
        Settings::setNodeMac(mac);
        Serial.printf("[BOOT] Auto-detected MAC: %s\n", mac.c_str());
    }

    // GPIO monitor task — detects 3s BOOT button press for factory reset
    xTaskCreatePinnedToCore(
        gpioMonitorTask, "gpioMonitorTask", 2048, nullptr, 1, nullptr, 0);

    // Improv over serial on every boot: the browser flasher can set WiFi
    // before setup, or change it later
    ImprovSerial::start();

    // The display runs from the start, setup included: boards with a built-in
    // panel show what they're doing before there is any config
    MemoryReserve::begin();
    configQueue = xQueueCreate(2, sizeof(char*));
    imageStore().begin();
    displayManager.begin();
    xTaskCreatePinnedToCore(
        displayTask, "displayTask", 8192, nullptr, 10, &displayTaskHandle, portNUM_PROCESSORS - 1);

    // Provisioning check: if not configured, start captive portal
    if (!Settings::isProvisioned()) {
        Serial.println("[BOOT] Not provisioned — starting captive portal");
        NodeStatus::set(NodeStatus::Setup);
        xTaskCreatePinnedToCore(
            captivePortalTask, "captivePortalTask", 4096, nullptr, 5,
            &captivePortalTaskHandle, 0);
        return;
    }

    xTaskCreatePinnedToCore(
        wifiTask, "wifiTask", 4096, nullptr, 8, &wifiTaskHandle, 0);

    xTaskCreatePinnedToCore(
        serverClientTask, "serverClientTask", 6144, nullptr, 6, &serverClientTaskHandle, 0);
}

// -------------------------------------------------------------------
// Loop — unused (FreeRTOS owns the cores)
// -------------------------------------------------------------------
void loop() {
    vTaskDelay(portMAX_DELAY);
}
