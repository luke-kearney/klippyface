#ifndef KLIPPYFACE_CONFIG_H
#define KLIPPYFACE_CONFIG_H

#include <Arduino.h>
#include <stdint.h>
#include <atomic>
#include <map>
#include <vector>
#include <freertos/FreeRTOS.h>
#include <freertos/semphr.h>
#include <ArduinoJson.h>

// -------------------------------------------------------------------
// BarSpec — the shape of a bar element: a straight bar, or an arc of a ring
// -------------------------------------------------------------------
struct BarSpec {
    enum Shape : uint8_t {
        Line,
        Arc
    };

    Shape       shape       = Shape::Line;
    bool        track       = false;    // draw the unfilled part too
    uint32_t    trackColor  = 0x000000;
    int16_t     w           = 60;       // straight: fills along its longer side
    int16_t     h           = 8;
    int16_t     radius      = 30;       // arc: outer radius, and how far in the ring goes
    int16_t     thickness   = 6;
    int16_t     start       = 0;        // arc: degrees clockwise from the top; filled from start
    int16_t     end         = 360;
    uint8_t     segments    = 1;        // 1 = one solid bar
    uint8_t     gap         = 0;        // between segments: pixels, or degrees on an arc
};

// -------------------------------------------------------------------
// FrameElement — a single positioned element within a Frame
// -------------------------------------------------------------------
struct FrameElement {
    enum Type : uint8_t {
        Text,
        Sprite,
        DataValue,
        Bar
    };

    // How a data value that is a time is written. Durations are seconds,
    // times of day minutes past midnight (1440 and up: a later day).
    // Default: by the key, "11h 32m" or "14:35"
    enum Format : uint8_t {
        Default,
        DurationLong,    // "11 hours, 32 minutes"
        DurationShort,   // "11h 32m"
        DurationUpper,   // "11H 32M"
        DurationClock,   // "11:32"
        Time24h,         // "14:35"
        Time12h          // "2:35 PM"
    };

    Type        type    = Type::Text;
    Format      format  = Format::Default;
    String      value;       // text content, sprite name, or binding key
    String      label;       // optional display label
    uint32_t    color   = 0xFFFFFF;
    String      colorKey;    // data key with a "#RRGGBB" value that overrides color, e.g. "spool.color"
    int16_t     x       = 0;
    int16_t     y       = 0;
    uint8_t     size    = 1;   // font scale for text/data values, pixel scale for sprites
    int16_t     width   = 0;   // sprites and images: drawn at this size when both are set,
    int16_t     height  = 0;   // else at their own size times `size`
    BarSpec     bar;           // bars only; value is the data key (0-1) and x, y the centre
};

// -------------------------------------------------------------------
// Frame — a container of elements rendered on one screen
// -------------------------------------------------------------------
struct Frame {
    uint32_t                    duration_ms = 0;     // 0 = use set frame_time
    uint32_t                    bg_color    = 0x000000;
    std::vector<FrameElement>   elements;
};

// -------------------------------------------------------------------
// PrinterState — live printer values relayed by the server, by data key
// ("extruder.temperature"). Written from the server task (core 0), read
// by the renderer (core 1), so every access takes the mutex.
// -------------------------------------------------------------------
class PrinterState {
public:
    PrinterState();
    ~PrinterState();

    // Apply a "state" message's values; full replaces everything, null removes a key
    void apply(JsonObjectConst values, bool full);
    void setMoonrakerConnected(bool connected) {
        if (_moonrakerConnected != connected) {
            _moonrakerConnected = connected;
            _version++;
        }
    }

    // The node's own chip temperature in °C (NAN: no reading), shown as
    // node.chip.temperature. Kept apart from the relayed values so a full
    // state message doesn't clear it; redraws only when the whole degree changes.
    static constexpr const char* ChipTemperatureKey = "node.chip.temperature";
    void setChipTemperature(float celsius) {
        int16_t rounded = isnan(celsius) ? NoChipTemperature : (int16_t)lroundf(celsius);
        if (_chipTemperature != rounded) {
            _chipTemperature = rounded;
            _version++;
        }
    }

    // Display string for a binding key: "210°C", "42.0%", "--" when unknown.
    // "<heater>.temps" joins that heater's temperature and target: "210/220°C".
    // A time is written in `format` (see FrameElement::Format)
    String resolve(const String& key, FrameElement::Format format = FrameElement::Default) const;

    // A numeric value as sent (print progress is 0-1); false when unknown or text
    bool number(const String& key, float& out) const;

    // A text value as sent ("printing"; booleans read "Yes"/"No"); empty when unknown or numeric
    String text(const String& key) const;

    // A "#RRGGBB" value as 0xRRGGBB; fallback when the key is unknown or isn't a colour
    uint32_t color(const String& key, uint32_t fallback) const;

    // Server and Moonraker both reachable, Klipper ready
    bool online() const { return _moonrakerConnected; }

    // Bumped on every change, so the renderer only re-resolves values when it moves
    uint32_t version() const { return _version.load(); }

private:
    struct Value {
        bool    isNumber = false;
        float   number   = 0.0f;
        String  text;
    };

    SemaphoreHandle_t       _mutex = nullptr;
    std::map<String, Value> _values;
    volatile bool           _moonrakerConnected = false;
    static constexpr int16_t NoChipTemperature = INT16_MIN;
    volatile int16_t        _chipTemperature = NoChipTemperature;
    std::atomic<uint32_t>   _version{0};

    PrinterState(const PrinterState&) = delete;
    PrinterState& operator=(const PrinterState&) = delete;
};

// -------------------------------------------------------------------
// Utility: hex color "#RRGGBB" → uint32_t 0xRRGGBB
// Returns 0x000000 on parse failure.
// -------------------------------------------------------------------
uint32_t hexColorToUint32(const char* hex);

// -------------------------------------------------------------------
// Set — a sequence of frames with loop control
// -------------------------------------------------------------------
struct Set {
    String                  id;
    String                  label;
    int32_t                 loop_count    = 1;   // 0 = loop forever
    bool                    loop_forever  = false;
    uint32_t                frame_time    = 0;   // fallback for frames with no duration_ms (0 = 1000ms)
    std::vector<Frame>      frames;
};

// -------------------------------------------------------------------
// Group — a named collection of sets
// -------------------------------------------------------------------
struct Group {
    String              id;
    String              label;
    std::vector<Set>    sets;
};

// -------------------------------------------------------------------
// DisplayBusConfig — I2C or SPI bus parameters for a physical display
// -------------------------------------------------------------------
struct DisplayBusConfig {
    String      type;       // "i2c" or "spi"
    String      address;    // I2C address e.g. "0x3C" (I2C only)
    int8_t      cs  = -1;  // SPI chip select   (SPI only, -1 = unused)
    int8_t      dc  = -1;  // SPI data/command  (SPI only, -1 = unused)
    int8_t      rst = -1;  // SPI reset         (SPI only, -1 = unused)
};

// -------------------------------------------------------------------
// DisplaySlotConfig — configures one physical display on a node
// -------------------------------------------------------------------
struct DisplaySlotConfig {
    String                          id;
    String                          label;
    String                          driver_type;   // "sh1106", "ssd1306", etc.
    DisplayBusConfig                bus;
    String                          rawBusJson;  // full bus config JSON for driver
    int16_t                         width       = 128;
    int16_t                         height      = 64;
    uint8_t                         rotation    = 0;
    uint8_t                         brightness  = 100;  // percent, already scaled by the node's
    String                          default_group;
    std::map<String, String>        triggers;   // "state:printing" → "printing_faces"
};

// -------------------------------------------------------------------
// SpriteInfo — metadata + base64-encoded bitmap
// -------------------------------------------------------------------
struct SpriteInfo {
    uint16_t    width   = 16;
    uint16_t    height  = 16;
    String      data;       // base64-encoded bitmap bytes; empty for an image
    // An image ("rgb565") is fetched when a face draws it, not sent here
    bool        image   = false;
    uint32_t    bytes   = 0;
    uint32_t    version = 0;
};

// -------------------------------------------------------------------
// NodeConfig — top-level per-node configuration
// -------------------------------------------------------------------
struct NodeConfig {
    uint32_t                                config_version  = 1;
    String                                  node_id;
    String                                  friendly_name;
    uint32_t                                sleep_after_s   = 300;  // 0 = never
    bool                                    sleep_dim       = false;  // asleep: dim instead of off
    uint8_t                                 sleep_brightness = 5;     // percent, when dimming
    std::vector<DisplaySlotConfig>          displays;
    std::map<String, Group>                 library_groups;
    std::map<String, SpriteInfo>            sprites;
};

#endif
