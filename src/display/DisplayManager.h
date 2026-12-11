#ifndef KLIPPYFACE_DISPLAY_MANAGER_H
#define KLIPPYFACE_DISPLAY_MANAGER_H

#include <Arduino.h>
#include <stdint.h>
#include <map>
#include <set>
#include <vector>
#include <freertos/FreeRTOS.h>
#include <freertos/queue.h>
#include "engine/Config.h"
#include "engine/AnimationEngine.h"
#include "display/DisplayDriver.h"
#include "display/NodeStatus.h"
#include "display/Sprite.h"

class DisplayManager {
public:
    DisplayManager();
    ~DisplayManager();

    bool begin();
    void tickAll(uint32_t now);
    void onStateChange(const String& trigger);
    // Printer values from the server's "state" message (called on core 0)
    void applyState(JsonObjectConst values, bool full) { _printerState.apply(values, full); }
    void setMoonrakerConnected(bool connected) { _printerState.setMoonrakerConnected(connected); }
    void setChipTemperature(float celsius) { _printerState.setChipTemperature(celsius); }
    void directCommand(const String& groupId,
                       const String& setId = "",
                       int16_t loopCount = 0);

    bool applyConfig(const struct NodeConfig& config);

    // A touch or button press: wakes sleeping screens and restarts the sleep
    // timer. Safe from any task; handled on the next tick.
    void requestWake() { _wakeRequested = true; }

    // None until the server's first config; Empty when it has no usable display
    enum class ConfigState : uint8_t { None, Empty, Loaded };
    ConfigState configState() const { return _configState; }

    const std::map<String, Sprite>* sprites() const { return &_sprites; }
    bool isReady() const { return !_slots.empty(); }

private:
    struct CmdMessage {
        enum Type : uint8_t {
            TriggerChange = 0,
            GroupSwitch   = 1,
        };
        Type    type;
        char    data[48];
        char    extra[32];
        int16_t loopCount;
    };

    struct DisplaySlot {
        String              id;
        String              hardwareKey;   // see hardwareKey(); equal keys reuse the driver
        DisplayDriver*      driver = nullptr;
        uint8_t             brightness = 100;  // percent while awake
        AnimationEngine     engine;
        const Frame*        lastRenderedFrame = nullptr;
        // Data values as last drawn, so a still frame redraws when one changes
        uint32_t            stateVersion = 0;
        std::vector<String> lastValues;
        // ImageStore generation as last drawn: an image arriving redraws the frame
        uint32_t            imageGeneration = 0;
        // A data value on the current frame is scrolling; step it was last drawn at
        bool                scrolls = false;
        uint32_t            scrollStep = 0;

        // Built from the board's own panel (Board.h) before any config
        bool                boot = false;
        // Faces assigned for a lost WiFi / server: they show instead of the status screen
        bool                hasWifiFace = false;
        bool                hasServerFace = false;
        // Showing the built-in status screen rather than faces
        bool                showsStatus = false;
        uint32_t            statusVersion = 0;
        uint32_t            statusDots = 0;
        bool                statusDrawn = false;
        // Backlight and panel power as last written to the driver
        uint8_t             appliedBrightness = 255;
        bool                appliedOff = false;
    };

    std::vector<DisplaySlot> _slots;
    std::map<String, Sprite> _sprites;
    QueueHandle_t _cmdQueue = nullptr;
    PrinterState _printerState;

    unsigned long _lastActivity = 0;
    bool _screenSaverActive = false;
    uint32_t _configVersion = 0;
    unsigned long _sleepAfterMs = 300000;  // 0 = never; from the node config
    bool _sleepDim = false;                // asleep: dim to _sleepBrightness instead of off
    uint8_t _sleepBrightness = 5;
    volatile bool _wakeRequested = false;
    volatile ConfigState _configState = ConfigState::None;

    // Status screen: shown with no config, or once the node has been offline for
    // STATUS_AFTER_MS. Dims, then turns off, on its own timers: there may be no
    // config to take sleep settings from.
    enum class StatusPhase : uint8_t { Full, Dim, Off };
    static const unsigned long STATUS_AFTER_MS = 30000;
    static const unsigned long STATUS_DIM_MS = 5UL * 60 * 1000;
    static const unsigned long STATUS_OFF_MS = 15UL * 60 * 1000;
    static const uint8_t STATUS_DIM_PERCENT = 10;
    static const unsigned long STATUS_DOT_MS = 500;
    bool _statusActive = false;
    StatusPhase _statusPhase = StatusPhase::Full;
    NodeStatus::Stage _stage = NodeStatus::Starting;
    unsigned long _offlineSince = 0;   // 0 = online
    unsigned long _statusSince = 0;    // when the status screen appeared, or the last wake press

    void updateStatusMode(NodeStatus::Stage stage, bool wakePressed, uint32_t now);
    void applyPower();

    bool printerActive() const;
    void applySleepSettings(const struct NodeConfig& config);
    void sleep();
    void wake();

    void buildBootDisplay();
    void cleanup();
    bool sameHardware(const struct NodeConfig& config) const;
    void applyContent(const struct NodeConfig& config);
    void decodeSprites(const struct NodeConfig& config);
    void configureEngine(DisplaySlot& slot, const struct DisplaySlotConfig& dispConfig,
                         const struct NodeConfig& config);
    void logHeap() const;
    std::vector<String> dataValues(const Frame& frame) const;
};

#endif
