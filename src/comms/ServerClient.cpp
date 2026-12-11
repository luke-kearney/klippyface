#include "comms/ServerClient.h"

#include <WiFi.h>

#include <new>

#include "comms/ConfigFetcher.h"
#include "comms/ImageStore.h"
#include "engine/ConfigHealth.h"
#include "display/DisplayManager.h"
#include "config/Board.h"
#include "config/Settings.h"
#include "KlippyfaceVersion.h"

static const char* TAG = "SRVCLIENT";

ServerClient* ServerClient::_instance = nullptr;

ServerClient::ServerClient() {
    _instance = this;
}

ServerClient::~ServerClient() {
    disconnect();
    if (_instance == this) _instance = nullptr;
}

bool ServerClient::begin(const String& host, uint16_t port, bool useTls) {
    _host = host;
    _port = port;
    _useTls = useTls;

    _nodeId = Settings::getNodeMac();
    _friendlyName = Settings::getFriendlyName();

    String wsScheme = useTls ? "wss" : "ws";
    String path = "/api/ws/node/" + _nodeId;

    Serial.printf("[%s] Connecting to %s://%s:%u%s\n",
                  TAG, wsScheme.c_str(), host.c_str(), port, path.c_str());

    if (useTls) {
        _ws.beginSSL(host, port, path);
    } else {
        _ws.begin(host, port, path);
    }

    _ws.onEvent(onWSEvent);
    _ws.setReconnectInterval(5000);
    _lastOnline = millis();

    return true;
}

void ServerClient::retarget(const String& host, uint16_t port, bool useTls) {
    if (host == _host && port == _port && useTls == _useTls) return;

    Serial.printf("[%s] Switching server from %s:%u to %s:%u\n",
                  TAG, _host.c_str(), _port, host.c_str(), port);
    disconnect();
    begin(host, port, useTls);
}

void ServerClient::tick() {
    if (WiFi.isConnected()) {
        _ws.loop();
    }

    if (_fetchPending) {
        _fetchPending = false;
        fetchAndQueueConfig();
    }

    if (_connected) _lastOnline = millis();

    if (!_chipReadOnce || millis() - _lastChipRead > CHIP_TEMP_INTERVAL) {
        readChipTemperature();
        _lastChipRead = millis();
        _chipReadOnce = true;
    }

    // A config that failed to load, or loaded after failing, is news the server should have now
    bool configNews = ConfigHealth::version() != _configHealthSent;
    if (_connected && (configNews || millis() - _lastHeartbeat > HEARTBEAT_INTERVAL)) {
        _configHealthSent = ConfigHealth::version();
        sendHeartbeat();
        _lastHeartbeat = millis();
    }
}

void ServerClient::disconnect() {
    _ws.disconnect();
    _connected = false;
}

void ServerClient::onWSEvent(WStype_t type, uint8_t* payload, size_t length) {
    if (_instance) {
        _instance->handleWSEvent(type, payload, length);
    }
}

void ServerClient::handleWSEvent(WStype_t type, uint8_t* payload, size_t length) {
    switch (type) {
        case WStype_DISCONNECTED:
            _connected = false;
            _moonrakerConnected = false;
            _pending = false;
            if (payload && length > 0) {
                Serial.printf("[%s] Disconnected: %s\n", TAG, (const char*)payload);
            } else {
                Serial.printf("[%s] Disconnected\n", TAG);
            }
            break;

        case WStype_CONNECTED:
            _connected = true;
            Serial.printf("[%s] Connected to server\n", TAG);
            sendHello();
            break;

        case WStype_TEXT:
            handleTextMessage(payload, length);
            break;

        case WStype_BIN:
            break;

        case WStype_ERROR:
            Serial.printf("[%s] WebSocket error\n", TAG);
            break;

        case WStype_PING:
            break;

        case WStype_PONG:
            break;

        default:
            break;
    }
}

void ServerClient::reannounce() {
    if (_connected) {
        sendHello();
    }
}

void ServerClient::sendHello() {
    JsonDocument doc;
    doc["type"] = "hello";
    doc["node_id"] = _nodeId;
    doc["friendly_name"] = _friendlyName;
    doc["config_version"] = _configVersion;
    doc["fw_version"] = KLIPPYFACE_VERSION;
    doc["board"] = BOARD_NAME;

    String output;
    serializeJson(doc, output);
    _ws.sendTXT(output);
    Serial.printf("[%s] Sent hello (fw %s, board %s, config_version: %u)\n",
                  TAG, KLIPPYFACE_VERSION, BOARD_NAME, _configVersion);
}

void ServerClient::sendHeartbeat() {
    JsonDocument doc;
    doc["type"] = "heartbeat";
    doc["heap_free"] = ESP.getFreeHeap();
    doc["heap_total"] = ESP.getHeapSize();
    // The extra RAM, on boards that have it: where long animations and images live
    if (psramFound()) {
        doc["psram_free"] = ESP.getFreePsram();
        doc["psram_total"] = ESP.getPsramSize();
    }
    // Only while the last config couldn't be loaded; the node is then still on its old one
    char configError[ConfigHealth::REASON_LEN];
    if (ConfigHealth::error(configError, sizeof(configError))) doc["config_error"] = configError;
    doc["uptime_s"] = millis() / 1000;
    doc["rssi"] = WiFi.RSSI();
    doc["display_count"] = 2;
    // null: this chip has no usable sensor. Left out while a supported chip has no reading
    if (!CHIP_TEMP_SUPPORTED) {
        doc["chip_temp_c"] = nullptr;
    } else if (!isnan(_chipTemperature)) {
        doc["chip_temp_c"] = roundf(_chipTemperature * 10.0f) / 10.0f;
    }

    String output;
    serializeJson(doc, output);
    _ws.sendTXT(output);
}

void ServerClient::readChipTemperature() {
    _chipTemperature = CHIP_TEMP_SUPPORTED ? temperatureRead() : NAN;
    if (!_chipReadOnce) {
        if (!CHIP_TEMP_SUPPORTED) {
            Serial.printf("[%s] Chip temperature: not supported on this chip\n", TAG);
        } else if (isnan(_chipTemperature)) {
            Serial.printf("[%s] Chip temperature: no reading\n", TAG);
        } else {
            Serial.printf("[%s] Chip temperature: %.1f°C\n", TAG, _chipTemperature);
        }
    }
    if (_display) _display->setChipTemperature(_chipTemperature);
}

void ServerClient::handleTextMessage(uint8_t* payload, size_t length) {
    JsonDocument doc;
    DeserializationError error = deserializeJson(doc, (const char*)payload, length);

    if (error) {
        Serial.printf("[%s] JSON parse error: %s\n", TAG, error.c_str());
        return;
    }

    const char* type = doc["type"].as<const char*>();
    if (!type) return;

    // Anything but a goodbye means the server is (back) up
    if (strcmp(type, "server_shutdown") == 0) {
        Serial.printf("[%s] Server is shutting down\n", TAG);
        _serverStopped = true;
        return;
    }
    _serverStopped = false;

    if (strcmp(type, "node_status") == 0) {
        _pending = strcmp(doc["status"] | "", "pending") == 0;
        if (_pending) Serial.printf("[%s] Waiting to be accepted on the server's Nodes page\n", TAG);
    } else if (strcmp(type, "refresh_config") == 0) {
        Serial.printf("[%s] Server requested config refresh\n", TAG);
        _pending = false;
        _fetchPending = true;
    } else if (strcmp(type, "refresh_library") == 0) {
        Serial.printf("[%s] Server requested library refresh (not yet implemented)\n", TAG);
    } else if (strcmp(type, "state") == 0) {
        handleState(doc["values"].as<JsonObjectConst>(), doc["full"] | false);
    } else if (strcmp(type, "moonraker_status") == 0) {
        _moonrakerConnected = doc["connected"] | false;
        Serial.printf("[%s] Moonraker %s\n", TAG, _moonrakerConnected ? "connected" : "disconnected");
    } else if (strcmp(type, "display_cmd") == 0) {
        handleDisplayCommand(doc);
    } else if (strcmp(type, "config_status") == 0) {
        _pending = false;
        bool upToDate = doc["up_to_date"].as<bool>();
        if (upToDate) {
            Serial.printf("[%s] Config is up to date — no fetch needed\n", TAG);
        } else {
            Serial.printf("[%s] Config is stale — fetching\n", TAG);
            _fetchPending = true;
        }
    }
}

void ServerClient::handleState(JsonObjectConst values, bool full) {
    if (!_display) return;
    _display->applyState(values, full);

    // klippyface.state (idle, busy, heating, printing, paused, complete, cancelled,
    // error — worked out by the server) drives the state:* triggers. A full
    // snapshot comes after every hello, including the one after a new config is
    // applied, so it fires the trigger again for the freshly configured engines.
    JsonVariantConst state = values["klippyface.state"];
    if (state.is<const char*>()) {
        String next = state.as<const char*>();
        if (full || next != _printerState) {
            _printerState = next;
            Serial.printf("[%s] Printer state: %s\n", TAG, next.c_str());
            _display->onStateChange("state:" + next);
        }
    }
}

void ServerClient::handleDisplayCommand(const JsonDocument& doc) {
    if (!_display) return;
    const char* group = doc["group"] | "";
    if (group[0] == '\0') return;

    const char* set = doc["set"] | "";
    int16_t loop = doc["loop"] | -1;
    Serial.printf("[%s] Display command: group=%s set=%s loop=%d\n", TAG, group, set, loop);
    _display->directCommand(group, set, loop);
}

void ServerClient::fetchAndQueueConfig() {
    if (!_configQueue) {
        Serial.printf("[%s] Config queue not set — skipping fetch\n", TAG);
        return;
    }

    ConfigFetcher fetcher;
    String mac = Settings::getNodeMac();
    bool svTlsVerify = Settings::getServerTlsVerify();

    // The server this socket is on, which may be a discovered one rather than the saved address
    String json = fetcher.fetchConfig(_host, _port, _useTls, svTlsVerify, mac);
    // Images named in the config come from the same server
    imageStore().setServer(_host, _port, _useTls, svTlsVerify);

    if (json.length() == 0) {
        Serial.printf("[%s] Config fetch failed\n", TAG);
        return;
    }

    char* jsonBuf = new (std::nothrow) char[json.length() + 1];
    if (!jsonBuf) {
        Serial.printf("[%s] No memory for %u byte config\n", TAG, (unsigned)json.length());
        char reason[ConfigHealth::REASON_LEN];
        snprintf(reason, sizeof(reason), "too large: %u bytes", (unsigned)json.length());
        ConfigHealth::fail(reason);
        return;
    }
    memcpy(jsonBuf, json.c_str(), json.length() + 1);
    json = String();  // free the fetch copy before queueing

    // The newest config wins: evict anything older still waiting.
    while (xQueueSend(_configQueue, &jsonBuf, 0) != pdTRUE) {
        char* stale = nullptr;
        if (xQueueReceive(_configQueue, &stale, 0) == pdTRUE) {
            Serial.printf("[%s] Replacing queued config with newer one\n", TAG);
            delete[] stale;
        }
    }
}
