#include "display/DisplayManager.h"
#include "comms/ImageStore.h"
#include "display/Bar.h"
#include "display/Renderer.h"
#include "display/Sprite.h"
#include "display/DisplayFactory.h"
#include "display/StatusScreen.h"
#include "config/Board.h"
#include "config/Settings.h"
#include <ArduinoJson.h>
#include <Wire.h>
#include <SPI.h>

static const char* TAG = "DISPLAY";

DisplayManager::DisplayManager() {}

DisplayManager::~DisplayManager() {
    cleanup();
}

void DisplayManager::cleanup() {
    for (auto& slot : _slots) {
        delete slot.driver;
        slot.driver = nullptr;
    }
    _slots.clear();
    _sprites.clear();
}

// The board's own panel, for the status screen until the server's config
// replaces it. Boards without one draw nothing until then.
void DisplayManager::buildBootDisplay() {
    if (!BOARD_DISPLAY_DRIVER) {
        Serial.printf("[%s] No built-in display — waiting for server config\n", TAG);
        return;
    }

    JsonDocument busDoc;
    deserializeJson(busDoc, BOARD_DISPLAY_BUS);
    JsonObject busObj = busDoc.as<JsonObject>();

    DisplaySlot slot;
    slot.id = "boot";
    slot.boot = true;
    slot.driver = createDriver(BOARD_DISPLAY_DRIVER, busObj,
                               BOARD_DISPLAY_WIDTH, BOARD_DISPLAY_HEIGHT, Settings::getBootRotation());
    if (!slot.driver || !slot.driver->init()) {
        Serial.printf("[%s] Built-in %s display failed to start\n", TAG, BOARD_DISPLAY_DRIVER);
        delete slot.driver;
        return;
    }
    _slots.push_back(slot);
    Serial.printf("[%s] Built-in %s display up for the status screen\n", TAG, BOARD_DISPLAY_DRIVER);
}

bool DisplayManager::begin() {
    cleanup();
    _cmdQueue = xQueueCreate(10, sizeof(CmdMessage));
    if (!_cmdQueue) {
        Serial.printf("[%s] Failed to create command queue\n", TAG);
    }
    buildBootDisplay();
    _lastActivity = millis();
    _screenSaverActive = false;
    return !_slots.empty();
}

// Arduino_GFX panels set up their own SPI host and pins; a shared SPI.begin()
// would only fight them for the same peripheral.
// How long a scrolling data value stays on each character
static const uint32_t SCROLL_STEP_MS = 300;

static bool driverOwnsBus(const String& driverType) {
    return driverType == "st7789" || driverType == "gc9a01";
}

// Everything that decides how a driver is built; content (groups, sprites) is not part of it.
static String hardwareKey(const DisplaySlotConfig& d) {
    return d.driver_type + "|" + String(d.width) + "x" + String(d.height) + "@" + String(d.rotation)
         + "|" + d.bus.type + "|" + d.bus.address + "|" + String(d.bus.cs) + "," + String(d.bus.dc)
         + "," + String(d.bus.rst) + "|" + d.rawBusJson;
}

bool DisplayManager::sameHardware(const NodeConfig& config) const {
    if (_slots.empty() || _slots.size() != config.displays.size()) return false;
    for (size_t i = 0; i < _slots.size(); i++) {
        if (!_slots[i].driver || _slots[i].id != config.displays[i].id
            || _slots[i].hardwareKey != hardwareKey(config.displays[i]))
            return false;
    }
    return true;
}

void DisplayManager::decodeSprites(const NodeConfig& config) {
    _sprites.clear();
    for (const auto& kv : config.sprites) {
        _sprites[kv.first] = decodeSpriteFromInfo(kv.second);
    }
    if (!config.sprites.empty()) {
        Serial.printf("[%s] Decoded %u sprites\n", TAG, (unsigned)config.sprites.size());
    }
}

void DisplayManager::logHeap() const {
    Serial.printf("[%s] Heap free %u, largest block %u\n",
                  TAG, (unsigned)ESP.getFreeHeap(), (unsigned)ESP.getMaxAllocHeap());
    if (psramFound()) {
        Serial.printf("[%s] PSRAM free %u of %u\n", TAG, (unsigned)ESP.getFreePsram(), (unsigned)ESP.getPsramSize());
    }
}

// Same displays, new groups/sprites: keep the drivers (no bus or panel re-init,
// no flicker) and keep each display on the group it was showing if it still exists.
void DisplayManager::applyContent(const NodeConfig& config) {
    decodeSprites(config);
    for (size_t i = 0; i < _slots.size(); i++) {
        DisplaySlot& slot = _slots[i];
        String current = slot.engine.currentGroupId();
        configureEngine(slot, config.displays[i], config);
        slot.brightness = config.displays[i].brightness;
        if (!_screenSaverActive && !current.isEmpty() && current != slot.engine.currentGroupId()
            && config.library_groups.count(current))
            slot.engine.switchToGroup(current);
        slot.lastRenderedFrame = nullptr;
    }
}

void DisplayManager::configureEngine(DisplaySlot& slot, const DisplaySlotConfig& dispConfig,
                                     const NodeConfig& config) {
    std::set<String> refGroupIds;
    if (!dispConfig.default_group.isEmpty()) {
        refGroupIds.insert(dispConfig.default_group);
    }
    for (const auto& trig : dispConfig.triggers) {
        if (!trig.second.isEmpty()) {
            refGroupIds.insert(trig.second);
        }
    }

    std::map<String, Group> usedGroups;
    for (const auto& gid : refGroupIds) {
        auto it = config.library_groups.find(gid);
        if (it != config.library_groups.end()) {
            usedGroups[gid] = it->second;
        } else {
            Serial.printf("[%s] Group '%s' referenced but not found\n", TAG, gid.c_str());
        }
    }

    String defaultGroup = dispConfig.default_group;
    if (defaultGroup.isEmpty() && !usedGroups.empty()) {
        defaultGroup = usedGroups.begin()->first;
    }

    slot.engine.configure(usedGroups, defaultGroup, dispConfig.triggers);

    auto mapped = [&](const char* trigger) {
        auto it = dispConfig.triggers.find(trigger);
        return it != dispConfig.triggers.end() && usedGroups.count(it->second) > 0;
    };
    slot.hasWifiFace = mapped("wifi:disconnected");
    slot.hasServerFace = mapped("server:disconnected");

    Serial.printf("[%s] Display '%s': %s %dx%d, %u groups, brightness %u%%\n",
                  TAG, slot.id.c_str(),
                  dispConfig.driver_type.c_str(),
                  dispConfig.width, dispConfig.height,
                  (unsigned)usedGroups.size(), dispConfig.brightness);
}

bool DisplayManager::applyConfig(const NodeConfig& config) {
    Serial.printf("[%s] Applying config version %u...\n", TAG, config.config_version);

    if (sameHardware(config)) {
        Serial.printf("[%s] Displays unchanged — updating content only\n", TAG);
        applyContent(config);
        applySleepSettings(config);
        _configVersion = config.config_version;
        _lastActivity = millis();
        _screenSaverActive = false;
        logHeap();
        return true;
    }

    // Nothing to replace the built-in panel with: keep it, to say so
    if (config.displays.empty() && !_slots.empty() && _slots[0].boot) {
        Serial.printf("[%s] Config has no displays — keeping the status screen\n", TAG);
        _configVersion = config.config_version;
        _configState = ConfigState::Empty;
        return false;
    }

    cleanup();
    decodeSprites(config);

    // Initialize display buses from config before creating drivers
    int8_t i2cSda = -1, i2cScl = -1;
    int8_t spiMosi = -1, spiMiso = -1, spiSclk = -1;
    for (const auto& dispConfig : config.displays) {
        JsonDocument busDoc;
        if (!dispConfig.rawBusJson.isEmpty()) {
            deserializeJson(busDoc, dispConfig.rawBusJson);
        }
        JsonObject busObj = busDoc.as<JsonObject>();

        if (dispConfig.bus.type == "i2c") {
            int8_t sda = DEFAULT_I2C_SDA, scl = DEFAULT_I2C_SCL;
            if (busObj["sda"].is<int>()) sda = busObj["sda"].as<int>();
            if (busObj["scl"].is<int>()) scl = busObj["scl"].as<int>();
            if (i2cSda < 0) {
                i2cSda = sda;
                i2cScl = scl;
            } else if (sda != i2cSda || scl != i2cScl) {
                Serial.printf("[%s] Warning: I2C display '%s' uses different pins (%d/%d) than first (%d/%d)\n",
                              TAG, dispConfig.id.c_str(), sda, scl, i2cSda, i2cScl);
            }
        } else if (dispConfig.bus.type == "spi" && !driverOwnsBus(dispConfig.driver_type)) {
            int8_t mosi = DEFAULT_SPI_MOSI, miso = DEFAULT_SPI_MISO, sclk = DEFAULT_SPI_SCLK;
            if (busObj["mosi"].is<int>()) mosi = busObj["mosi"].as<int>();
            if (busObj["miso"].is<int>()) miso = busObj["miso"].as<int>();
            if (busObj["sclk"].is<int>()) sclk = busObj["sclk"].as<int>();
            if (spiMosi < 0) {
                spiMosi = mosi;
                spiMiso = miso;
                spiSclk = sclk;
            } else if (mosi != spiMosi || miso != spiMiso || sclk != spiSclk) {
                Serial.printf("[%s] Warning: SPI display '%s' uses different pins than first\n",
                              TAG, dispConfig.id.c_str());
            }
        }
    }

    if (i2cSda >= 0) {
        Wire.begin(i2cSda, i2cScl);
        Serial.printf("[%s] I2C: pins %d/%d\n", TAG, i2cSda, i2cScl);
    }
    if (spiMosi >= 0) {
        SPI.begin(spiSclk, spiMiso, spiMosi);
        Serial.printf("[%s] SPI: pins MOSI:%d MISO:%d SCLK:%d\n", TAG, spiMosi, spiMiso, spiSclk);
    }

    // Create display slots
    for (const auto& dispConfig : config.displays) {
        DisplaySlot slot;
        slot.id = dispConfig.id;

        // Build bus config JsonObject for the factory
        JsonDocument busDoc;
        JsonObject busObj = busDoc.to<JsonObject>();
        if (!dispConfig.rawBusJson.isEmpty()) {
            deserializeJson(busDoc, dispConfig.rawBusJson);
            busObj = busDoc.as<JsonObject>();
        } else {
            busObj["type"] = dispConfig.bus.type;
            if (dispConfig.bus.type == "i2c") {
                busObj["address"] = dispConfig.bus.address;
            } else {
                if (dispConfig.bus.cs >= 0)  busObj["cs"] = dispConfig.bus.cs;
                if (dispConfig.bus.dc >= 0)  busObj["dc"] = dispConfig.bus.dc;
                if (dispConfig.bus.rst >= 0) busObj["rst"] = dispConfig.bus.rst;
            }
        }

        slot.driver = createDriver(
            dispConfig.driver_type.c_str(),
            busObj,
            dispConfig.width,
            dispConfig.height,
            dispConfig.rotation
        );

        if (!slot.driver) {
            Serial.printf("[%s] Failed to create driver for '%s' (type=%s)\n",
                          TAG, dispConfig.id.c_str(), dispConfig.driver_type.c_str());
            continue;
        }

        if (!slot.driver->init()) {
            Serial.printf("[%s] Failed to init driver for '%s'\n",
                          TAG, dispConfig.id.c_str());
            delete slot.driver;
            continue;
        }

        slot.hardwareKey = hardwareKey(dispConfig);
        slot.brightness = dispConfig.brightness;
        configureEngine(slot, dispConfig, config);
        _slots.push_back(slot);
    }

    _configVersion = config.config_version;
    applySleepSettings(config);
    _lastActivity = millis();
    _screenSaverActive = false;

    bool ok = !_slots.empty();
    Serial.printf("[%s] Config applied: %u displays, %u sprites (%s)\n",
                  TAG, (unsigned)_slots.size(), (unsigned)_sprites.size(),
                  ok ? "OK" : "NO DISPLAYS");
    if (!ok) buildBootDisplay();
    _configState = ok ? ConfigState::Loaded : ConfigState::Empty;
    // The built-in panel's rotation, for the status screen on the next boot
    if (ok && BOARD_DISPLAY_DRIVER && config.displays[0].driver_type == BOARD_DISPLAY_DRIVER)
        Settings::setBootRotation(config.displays[0].rotation);
    applyPower();
    logHeap();
    return ok;
}

// The server says the printer is working (printing, paused, heating, busy, error).
// Without a live connection that can't be trusted, so it doesn't hold the screens on.
bool DisplayManager::printerActive() const {
    return _printerState.online() && _printerState.text("klippyface.active") == "Yes";
}

void DisplayManager::applySleepSettings(const NodeConfig& config) {
    _sleepAfterMs = config.sleep_after_s * 1000UL;
    _sleepDim = config.sleep_dim;
    _sleepBrightness = config.sleep_brightness;
}

// Off, or dimmed and still drawing: a display with a group on "screen:sleep"
// shows it, the others keep their current face.
void DisplayManager::sleep() {
    if (_sleepDim) {
        for (auto& slot : _slots) slot.engine.onTrigger("screen:sleep");
    }
    _screenSaverActive = true;
    applyPower();
    Serial.printf("[%s] Screen sleep (%s) after %lums inactivity\n",
                  TAG, _sleepDim ? "dim" : "off", _sleepAfterMs);
}

void DisplayManager::wake() {
    // Restart on the current printer state's face, not whatever the wake command maps to
    String state = _printerState.text("klippyface.state");
    // Still offline: back to the face for that, which a reset would lose
    const char* offline = nullptr;
    if (_stage == NodeStatus::WifiConnecting) offline = "wifi:disconnected";
    else if (_stage == NodeStatus::FindingServer || _stage == NodeStatus::ServerConnecting
             || _stage == NodeStatus::ServerOffline) offline = "server:disconnected";
    for (auto& slot : _slots) {
        slot.engine.resetToDefault();
        if (!state.isEmpty()) slot.engine.onTrigger("state:" + state);
        if (offline) slot.engine.onTrigger(offline);
        slot.lastRenderedFrame = nullptr;
    }
    if (_screenSaverActive) Serial.printf("[%s] Woken from screen sleep\n", TAG);
    _screenSaverActive = false;
    applyPower();
}

// Backlight and panel power for every display, from what it is showing: the
// status screen follows the status timers, faces follow the node's sleep settings.
void DisplayManager::applyPower() {
    for (auto& slot : _slots) {
        if (!slot.driver) continue;

        uint8_t brightness = slot.brightness;
        bool off;
        if (slot.showsStatus) {
            off = _statusPhase == StatusPhase::Off;
            if (_statusPhase == StatusPhase::Dim) brightness = min(brightness, (uint8_t)STATUS_DIM_PERCENT);
        } else {
            off = _screenSaverActive && !_sleepDim;
            if (_screenSaverActive && _sleepDim) brightness = min(brightness, _sleepBrightness);
        }

        if (brightness != slot.appliedBrightness) {
            slot.driver->setBrightness(brightness);
            slot.appliedBrightness = brightness;
        }
        if (off != slot.appliedOff) {
            slot.driver->powerSave(off);
            slot.appliedOff = off;
            // Whatever was on the panel before is stale by now
            slot.statusDrawn = false;
        }
    }
}

static bool serverUnreachable(NodeStatus::Stage stage) {
    return stage == NodeStatus::FindingServer || stage == NodeStatus::ServerConnecting
        || stage == NodeStatus::ServerOffline;
}

// Decides whether the status screen is up, on which displays, and how bright.
void DisplayManager::updateStatusMode(NodeStatus::Stage stage, bool wakePressed, uint32_t now) {
    NodeStatus::Stage previous = _stage;
    _stage = stage;

    bool offline = stage != NodeStatus::Online;
    bool stopped = stage == NodeStatus::ServerStopped;
    if (!offline) _offlineSince = 0;
    else if (_offlineSince == 0) _offlineSince = now ? now : 1;

    // No faces to show, or offline long enough that it isn't a blip. A server
    // that said goodbye turns the screens off straight away.
    bool active = offline && (_configState != ConfigState::Loaded || stopped
                              || now - _offlineSince >= STATUS_AFTER_MS);

    if (active && !_statusActive) {
        _statusSince = now;
        if (stopped) {
            _statusPhase = StatusPhase::Off;
        } else if (!_screenSaverActive) {
            _statusPhase = StatusPhase::Full;
        } else if (_sleepDim) {
            // Screens already asleep stay that way: no lighting up a dark room
            _statusPhase = StatusPhase::Dim;
            _statusSince = now - STATUS_DIM_MS;
        } else {
            _statusPhase = StatusPhase::Off;
        }
        Serial.printf("[%s] Status screen up\n", TAG);
    } else if (active && stage != previous) {
        bool connected = stage == NodeStatus::Pending || stage == NodeStatus::LoadingConfig
                      || stage == NodeStatus::NoDisplays;
        if (stopped) {
            _statusPhase = StatusPhase::Off;
        } else if (previous == NodeStatus::ServerStopped && connected) {
            // The server is back but there are still no faces: say why
            _statusPhase = StatusPhase::Full;
            _statusSince = now;
        }
    }

    if (active && wakePressed) {
        _statusPhase = StatusPhase::Full;
        _statusSince = now;
    }
    if (active && _statusPhase != StatusPhase::Off) {
        unsigned long shown = now - _statusSince;
        StatusPhase phase = shown >= STATUS_OFF_MS ? StatusPhase::Off
                          : shown >= STATUS_DIM_MS ? StatusPhase::Dim : StatusPhase::Full;
        if (phase != _statusPhase) {
            _statusPhase = phase;
            Serial.printf("[%s] Status screen %s\n", TAG, phase == StatusPhase::Off ? "off" : "dimmed");
        }
    }

    bool hadFaces = _configState == ConfigState::Loaded;
    for (auto& slot : _slots) {
        bool faceCovers = hadFaces && !stopped
            && ((stage == NodeStatus::WifiConnecting && slot.hasWifiFace)
                || (serverUnreachable(stage) && slot.hasServerFace));
        bool shows = active && !faceCovers;
        if (shows != slot.showsStatus) {
            slot.showsStatus = shows;
            slot.statusDrawn = false;
            slot.lastRenderedFrame = nullptr;
        }
    }

    if (!active && _statusActive) {
        Serial.printf("[%s] Status screen down\n", TAG);
        _statusActive = false;
        _lastActivity = now;
        wake();
    }
    _statusActive = active;
    applyPower();
}

void DisplayManager::tickAll(uint32_t now) {
    bool wakePressed = _wakeRequested;
    updateStatusMode(NodeStatus::get().stage, wakePressed, now);

    // Phase A — Process CmdMessage queue (wake if sleeping)
    if (_cmdQueue) {
        CmdMessage cmd;
        while (xQueueReceive(_cmdQueue, &cmd, 0) == pdTRUE) {
            // A lost connection changes the face but doesn't light up sleeping screens
            bool quiet = cmd.type == CmdMessage::TriggerChange
                && (strcmp(cmd.data, "wifi:disconnected") == 0
                    || strcmp(cmd.data, "server:disconnected") == 0);
            if (_screenSaverActive && !quiet) wake();

            switch (cmd.type) {
                case CmdMessage::TriggerChange:
                    for (auto& slot : _slots) {
                        slot.engine.onTrigger(String(cmd.data));
                    }
                    break;
                case CmdMessage::GroupSwitch:
                    for (auto& slot : _slots) {
                        if (cmd.extra[0] != '\0') {
                            slot.engine.switchToGroupAndSet(
                                String(cmd.data), String(cmd.extra));
                        } else {
                            slot.engine.switchToGroup(String(cmd.data));
                        }
                    }
                    break;
            }
            if (!quiet) _lastActivity = now;
        }
    }

    // A touch or button press counts as activity
    if (wakePressed) {
        _wakeRequested = false;
        if (_screenSaverActive) wake();
        _lastActivity = now;
    }

    // Phase B — Sleep after the node's timeout, counted from the printer going to rest
    if (printerActive()) {
        _lastActivity = now;
        if (_screenSaverActive) wake();
    }
    if (!_screenSaverActive && _sleepAfterMs > 0 && (now - _lastActivity >= _sleepAfterMs)) {
        sleep();
    }

    // Phase C — Render (skip screens that are off; dimmed ones keep drawing)
    NodeStatus::Snapshot status;
    bool statusRead = false;
    for (auto& slot : _slots) {
        if (!slot.driver) continue;

        if (slot.showsStatus) {
            if (_statusPhase == StatusPhase::Off) continue;
            if (!statusRead) {
                status = NodeStatus::get();
                statusRead = true;
            }
            uint32_t dots = statusAnimates(status.stage) ? now / STATUS_DOT_MS : 0;
            if (slot.statusDrawn && status.version == slot.statusVersion && dots == slot.statusDots)
                continue;
            for (uint8_t band = 0; band < slot.driver->bandCount(); band++) {
                slot.driver->beginBand(band);
                renderStatus(*slot.driver, status, dots);
                slot.driver->show();
            }
            slot.statusDrawn = true;
            slot.statusVersion = status.version;
            slot.statusDots = dots;
            continue;
        }
        if (_screenSaverActive && !_sleepDim) continue;

        const Frame* frame = slot.engine.tick(now);
        if (!frame) continue;

        // Redraw on a new frame, or when a value this frame shows reads differently
        // (a single-frame face would otherwise never update its data values)
        bool redraw = frame != slot.lastRenderedFrame;
        uint32_t version = _printerState.version();
        std::vector<String> values;
        if (redraw || version != slot.stateVersion) {
            slot.stateVersion = version;
            values = dataValues(*frame);
            redraw = redraw || values != slot.lastValues;
        }
        // An image this frame may have been waiting for has arrived
        uint32_t imageGeneration = imageStore().generation();
        if (imageGeneration != slot.imageGeneration) {
            slot.imageGeneration = imageGeneration;
            redraw = true;
        }
        // A value too long for its line scrolls: redraw on every step
        uint32_t scrollStep = now / SCROLL_STEP_MS;
        bool valuesRead = redraw || !values.empty();
        redraw = redraw || (slot.scrolls && scrollStep != slot.scrollStep);

        if (redraw) {
            for (uint8_t band = 0; band < slot.driver->bandCount(); band++) {
                slot.driver->beginBand(band);
                renderFrame(*frame, *slot.driver, &_sprites, &_printerState, scrollStep);
                slot.driver->show();
            }
            slot.lastRenderedFrame = frame;
            if (valuesRead) slot.lastValues = std::move(values);
            slot.scrolls = frameScrolls(*frame, *slot.driver, &_printerState);
            slot.scrollStep = scrollStep;
        }
    }
}

std::vector<String> DisplayManager::dataValues(const Frame& frame) const {
    std::vector<String> values;
    for (const auto& element : frame.elements) {
        if (element.type == FrameElement::DataValue) {
            values.push_back(_printerState.resolve(element.value, element.format));
        }
        if (element.type == FrameElement::Bar) {
            values.push_back(String(barPermille(element, &_printerState)));
        }
        if (element.colorKey.length() > 0) {
            values.push_back(_printerState.text(element.colorKey));
        }
    }
    return values;
}

void DisplayManager::onStateChange(const String& trigger) {
    if (!_cmdQueue) return;

    CmdMessage msg;
    msg.type = CmdMessage::TriggerChange;
    strncpy(msg.data, trigger.c_str(), sizeof(msg.data) - 1);
    msg.data[sizeof(msg.data) - 1] = '\0';
    msg.extra[0] = '\0';
    msg.loopCount = 0;

    if (xQueueSend(_cmdQueue, &msg, 0) != pdTRUE) {
        Serial.printf("[%s] Cmd queue full — dropping state change\n", TAG);
    }
}

void DisplayManager::directCommand(const String& groupId,
                                   const String& setId,
                                   int16_t loopCount) {
    if (!_cmdQueue) return;

    CmdMessage msg;
    msg.type = CmdMessage::GroupSwitch;
    strncpy(msg.data, groupId.c_str(), sizeof(msg.data) - 1);
    msg.data[sizeof(msg.data) - 1] = '\0';
    strncpy(msg.extra, setId.c_str(), sizeof(msg.extra) - 1);
    msg.extra[sizeof(msg.extra) - 1] = '\0';
    msg.loopCount = loopCount;

    if (xQueueSend(_cmdQueue, &msg, 0) != pdTRUE) {
        Serial.printf("[%s] Cmd queue full — dropping direct command\n", TAG);
    }
}
