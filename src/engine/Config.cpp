#include "Config.h"
#include <string.h>

static const char* TAG = "CONFIG";

// -------------------------------------------------------------------
// Hex color parser "#RRGGBB" → 0xRRGGBB
// -------------------------------------------------------------------
uint32_t hexColorToUint32(const char* hex) {
    if (!hex || *hex == '\0') {
        return 0x000000;
    }

    if (*hex == '#') {
        hex++;
    }

    size_t len = strlen(hex);
    if (len != 6) {
        Serial.printf("[%s] Invalid hex color: %s\n", TAG, hex);
        return 0x000000;
    }

    uint32_t result = 0;
    for (size_t i = 0; i < 6; i++) {
        char c = hex[i];
        result <<= 4;
        if (c >= '0' && c <= '9') {
            result |= (c - '0');
        } else if (c >= 'a' && c <= 'f') {
            result |= (c - 'a' + 10);
        } else if (c >= 'A' && c <= 'F') {
            result |= (c - 'A' + 10);
        } else {
            Serial.printf("[%s] Invalid hex digit '%c' in %s\n", TAG, c, hex);
            return 0x000000;
        }
    }

    return result;
}

// -------------------------------------------------------------------
// PrinterState — data key → value, as relayed by the server
// -------------------------------------------------------------------
PrinterState::PrinterState() {
    _mutex = xSemaphoreCreateMutex();
}

PrinterState::~PrinterState() {
    if (_mutex) vSemaphoreDelete(_mutex);
}

void PrinterState::apply(JsonObjectConst values, bool full) {
    // Convert outside the lock so the renderer waits as little as possible
    std::vector<std::pair<String, Value>> updates;
    std::vector<String> removals;
    for (JsonPairConst kv : values) {
        JsonVariantConst v = kv.value();
        Value value;
        if (v.isNull()) {
            removals.push_back(kv.key().c_str());
            continue;
        } else if (v.is<bool>()) {
            value.text = v.as<bool>() ? "Yes" : "No";
        } else if (v.is<float>()) {
            value.isNumber = true;
            value.number = v.as<float>();
        } else if (v.is<const char*>()) {
            value.text = v.as<const char*>();
        } else {
            continue;  // arrays/objects have no display form yet
        }
        updates.emplace_back(kv.key().c_str(), value);
    }

    if (!_mutex || xSemaphoreTake(_mutex, portMAX_DELAY) != pdTRUE) return;
    if (full) _values.clear();
    for (const auto& key : removals) _values.erase(key);
    for (auto& u : updates) _values[u.first] = std::move(u.second);
    xSemaphoreGive(_mutex);
    _version++;
}

static const char* TEMPS_SUFFIX = ".temps";

static bool endsWith(const String& s, const char* suffix) {
    size_t n = strlen(suffix);
    return s.length() >= n && strcmp(s.c_str() + s.length() - n, suffix) == 0;
}

String PrinterState::text(const String& key) const {
    String result;
    if (_mutex && xSemaphoreTake(_mutex, portMAX_DELAY) == pdTRUE) {
        auto it = _values.find(key);
        if (it != _values.end() && !it->second.isNumber) result = it->second.text;
        xSemaphoreGive(_mutex);
    }
    return result;
}

bool PrinterState::number(const String& key, float& out) const {
    bool found = false;
    if (_mutex && xSemaphoreTake(_mutex, portMAX_DELAY) == pdTRUE) {
        auto it = _values.find(key);
        if (it != _values.end() && it->second.isNumber) {
            out = it->second.number;
            found = true;
        }
        xSemaphoreGive(_mutex);
    }
    return found;
}

uint32_t PrinterState::color(const String& key, uint32_t fallback) const {
    String hex = text(key);
    if (hex.startsWith("#")) hex.remove(0, 1);
    if (hex.length() != 6) return fallback;
    for (size_t i = 0; i < 6; i++) {
        if (!isxdigit((unsigned char)hex[i])) return fallback;
    }
    return (uint32_t)strtoul(hex.c_str(), nullptr, 16);
}

// Keys whose value is a duration in seconds, or a time of day in minutes past midnight
static bool isDurationKey(const String& key) {
    return key.startsWith("klippyface.print.remaining") || endsWith(key, "_duration");
}

static bool isTimeOfDayKey(const String& key) {
    return key.startsWith("klippyface.print.finish");
}

static String formatDuration(float seconds, FrameElement::Format format) {
    long minutes = seconds > 0 ? (long)(seconds / 60) : 0;
    long days = minutes / 1440;
    long hours = (minutes % 1440) / 60;
    long mins = minutes % 60;
    char buf[48];

    if (format == FrameElement::DurationClock) {
        snprintf(buf, sizeof(buf), "%ld:%02ld", days * 24 + hours, mins);
        return buf;
    }

    // Days and hours, or hours and minutes: never all three. A zero part is left
    // out, unless it is all there is ("0 minutes")
    bool longForm = format == FrameElement::DurationLong;
    bool upper = format == FrameElement::DurationUpper;
    String text;
    auto add = [&](long n, const char* unit, char letter) {
        if (text.length() > 0) text += longForm ? ", " : " ";
        if (longForm) snprintf(buf, sizeof(buf), "%ld %s%s", n, unit, n == 1 ? "" : "s");
        else snprintf(buf, sizeof(buf), "%ld%c", n, upper ? toupper(letter) : letter);
        text += buf;
    };
    if (days > 0) {
        add(days, "day", 'd');
        if (hours > 0) add(hours, "hour", 'h');
    } else {
        if (hours > 0) add(hours, "hour", 'h');
        if (mins > 0 || hours == 0) add(mins, "minute", 'm');
    }
    return text;
}

static String formatTimeOfDay(float minutesPastMidnight, FrameElement::Format format) {
    long minutes = minutesPastMidnight > 0 ? (long)minutesPastMidnight : 0;
    long day = minutes / 1440;
    long hour = (minutes % 1440) / 60;
    long minute = minutes % 60;
    char buf[24];
    int n;
    if (format == FrameElement::Time12h) {
        n = snprintf(buf, sizeof(buf), "%ld:%02ld %s", hour % 12 == 0 ? 12 : hour % 12, minute, hour < 12 ? "AM" : "PM");
    } else {
        n = snprintf(buf, sizeof(buf), "%02ld:%02ld", hour, minute);
    }
    // A later day: "14:35 +1"
    if (day > 0 && n > 0 && n < (int)sizeof(buf)) snprintf(buf + n, sizeof(buf) - n, " +%ld", day);
    return buf;
}

String PrinterState::resolve(const String& key, FrameElement::Format format) const {
    if (key == "moonraker.connected") {
        return _moonrakerConnected ? "Online" : "Offline";
    }
    if (key == ChipTemperatureKey) {
        int16_t celsius = _chipTemperature;
        if (celsius == NoChipTemperature) return "--";
        char buf[12];
        snprintf(buf, sizeof(buf), "%d°C", celsius);
        return buf;
    }

    // "<heater>.temps": actual and target in one, "210/220°C". The target is
    // left out while the heater is off, so an idle printer reads "25°C"
    if (endsWith(key, TEMPS_SUFFIX)) {
        String heater = key.substring(0, key.length() - strlen(TEMPS_SUFFIX));
        float actual = NAN;
        float target = NAN;
        if (_mutex && xSemaphoreTake(_mutex, portMAX_DELAY) == pdTRUE) {
            auto it = _values.find(heater + ".temperature");
            if (it != _values.end() && it->second.isNumber) actual = it->second.number;
            it = _values.find(heater + ".target");
            if (it != _values.end() && it->second.isNumber) target = it->second.number;
            xSemaphoreGive(_mutex);
        }

        if (isnan(actual)) return "--";
        char temps[24];
        if (isnan(target)) snprintf(temps, sizeof(temps), "%.0f/--°C", actual);
        else if (target < 0.5f) snprintf(temps, sizeof(temps), "%.0f°C", actual);
        else snprintf(temps, sizeof(temps), "%.0f/%.0f°C", actual, target);
        return temps;
    }

    Value value;
    bool found = false;
    if (_mutex && xSemaphoreTake(_mutex, portMAX_DELAY) == pdTRUE) {
        auto it = _values.find(key);
        if (it != _values.end()) {
            value = it->second;
            found = true;
        }
        xSemaphoreGive(_mutex);
    }

    if (!found) return "--";
    if (!value.isNumber) return value.text;

    // A format chosen for the element wins; otherwise the key says what the number is
    bool durationFormat = format >= FrameElement::DurationLong && format <= FrameElement::DurationClock;
    bool timeFormat = format == FrameElement::Time24h || format == FrameElement::Time12h;
    if (durationFormat || (format == FrameElement::Default && isDurationKey(key))) {
        return formatDuration(value.number, durationFormat ? format : FrameElement::DurationShort);
    }
    if (timeFormat || (format == FrameElement::Default && isTimeOfDayKey(key))) {
        return formatTimeOfDay(value.number, timeFormat ? format : FrameElement::Time24h);
    }

    char buf[24];
    if (endsWith(key, ".temperature") || endsWith(key, ".target")) {
        snprintf(buf, sizeof(buf), "%.0f°C", value.number);
    } else if (endsWith(key, "_weight")) {
        // Spoolman weights, in grams
        snprintf(buf, sizeof(buf), "%.0fg", value.number);
    } else if (endsWith(key, "_length")) {
        // Filament lengths, in metres
        snprintf(buf, sizeof(buf), value.number < 10 ? "%.2fm" : "%.1fm", value.number);
    } else if (endsWith(key, "progress")) {
        // Klipper reports progress as 0–1
        snprintf(buf, sizeof(buf), "%.1f%%", value.number * 100.0f);
    } else if (value.number == (float)(long)value.number) {
        snprintf(buf, sizeof(buf), "%ld", (long)value.number);
    } else {
        snprintf(buf, sizeof(buf), "%.1f", value.number);
    }
    return String(buf);
}
