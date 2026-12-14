#include "ConfigDeserializer.h"

#include <esp_heap_caps.h>

#include <cstring>
#include <new>
#include <utility>

#include "engine/ConfigHealth.h"
#include "engine/MemoryReserve.h"

static const char* TAG = "CONFIG";

// The parsed config lives only while it is being read into NodeConfig, and a
// long animation makes it large: well over what the internal heap can spare.
// ArduinoJson asks for it in pieces too small to land in PSRAM by themselves,
// so on a board with PSRAM they are sent there. heap_caps is the only way to
// say where memory comes from, hence no new/delete here.
namespace {
struct ConfigAllocator : ArduinoJson::Allocator {
    static uint32_t caps() {
        return psramFound() ? (MALLOC_CAP_SPIRAM | MALLOC_CAP_8BIT) : MALLOC_CAP_8BIT;
    }
    void* allocate(size_t size) override {
        return heap_caps_malloc(size, caps());
    }
    void deallocate(void* pointer) override {
        heap_caps_free(pointer);
    }
    void* reallocate(void* pointer, size_t size) override {
        return heap_caps_realloc(pointer, size, caps());
    }
};

// A String that can't get the memory for its text is left with none at all
// and says nothing: a sprite lost its bitmap, and a null name crashed the log
// line printing it. Every String here is copied this way, so running short
// fails the whole load instead. Short text fits inside the String and never fails.
void copyText(String& out, const char* text) {
    out = text;
    if (!out || out.length() != strlen(text)) MemoryReserve::throwOutOfMemory();
}

FrameElement::Format parseFormat(const char* format) {
    static const struct { const char* name; FrameElement::Format format; } FORMATS[] = {
        {"duration_long", FrameElement::DurationLong},
        {"duration_short", FrameElement::DurationShort},
        {"duration_upper", FrameElement::DurationUpper},
        {"duration_clock", FrameElement::DurationClock},
        {"time_24h", FrameElement::Time24h},
        {"time_12h", FrameElement::Time12h},
    };
    for (const auto& known : FORMATS) {
        if (strcmp(format, known.name) == 0) return known.format;
    }
    return FrameElement::Default;
}

String text(const char* value) {
    String out;
    copyText(out, value);
    return out;
}
}

bool ConfigDeserializer::deserialize(char* json, NodeConfig& outConfig) {
    // A board without PSRAM can run out part way through a large config. Left
    // uncaught, that aborted the node, which fetched the same config on restart
    // and aborted again, for good.
    try {
        return deserializeOrThrow(json, outConfig);
    } catch (const std::bad_alloc&) {
        outConfig = NodeConfig();
        Serial.printf("[%s] Out of memory while loading the config\n", TAG);
        ConfigHealth::fail("too large: ran out of memory loading it");
        return false;
    }
}

bool ConfigDeserializer::deserializeOrThrow(char* json, NodeConfig& outConfig) {
    ConfigAllocator allocator;
    JsonDocument doc(&allocator);
    // An element's "bar" object is 11 levels down, one past ArduinoJson's default limit
    DeserializationError error = deserializeJson(doc, json, DeserializationOption::NestingLimit(16));

    if (error) {
        Serial.printf("[%s] JSON parse error: %s\n", TAG, error.c_str());
        char reason[ConfigHealth::REASON_LEN];
        snprintf(reason, sizeof(reason), "parse: %s", error.c_str());
        ConfigHealth::fail(reason);
        return false;
    }

    JsonObject root = doc.as<JsonObject>();
    if (root.isNull()) {
        Serial.printf("[%s] Root is not an object\n", TAG);
        return false;
    }

    outConfig.config_version = root["config_version"] | 1;

    JsonObject nodeObj = root["node"];
    if (nodeObj.isNull()) {
        Serial.printf("[%s] Missing 'node' key\n", TAG);
        return false;
    }

    copyText(outConfig.node_id, nodeObj["id"] | "");
    copyText(outConfig.friendly_name, nodeObj["friendly_name"] | "");
    outConfig.sleep_after_s = nodeObj["sleep_after_s"] | 300;
    outConfig.sleep_dim = strcmp(nodeObj["sleep_mode"] | "off", "dim") == 0;
    outConfig.sleep_brightness = constrain(nodeObj["sleep_brightness"] | 5, 1, 100);

    // Parse displays
    JsonArray displays = nodeObj["displays"];
    if (!displays.isNull()) {
        for (JsonVariant dispV : displays) {
            JsonObject dispJson = dispV.as<JsonObject>();
            if (dispJson.isNull()) continue;

            DisplaySlotConfig slot;
            parseDisplay(dispJson, slot);
            outConfig.displays.push_back(std::move(slot));
        }
    }

    // Parse assignments and merge into displays
    JsonArray assignments = nodeObj["assignments"];
    if (!assignments.isNull()) {
        for (JsonVariant assV : assignments) {
            JsonObject assJson = assV.as<JsonObject>();
            if (assJson.isNull()) continue;

            const char* displayId = assJson["display_id"] | "";
            const char* defaultGroup = assJson["default_group"] | "";

            // Find matching display and set its default group + triggers
            for (auto& slot : outConfig.displays) {
                if (slot.id == displayId) {
                    copyText(slot.default_group, defaultGroup);

                    JsonObject triggers = assJson["triggers"];
                    if (!triggers.isNull()) {
                        for (JsonPair kv : triggers) {
                            copyText(slot.triggers[text(kv.key().c_str())], kv.value() | "");
                        }
                    }
                    break;
                }
            }
        }
    }

    // Parse library groups
    JsonObject libraryObj = root["library"];
    if (!libraryObj.isNull()) {
        JsonObject groupsObj = libraryObj["groups"];
        if (!groupsObj.isNull()) {
            for (JsonPair kv : groupsObj) {
                String groupId = text(kv.key().c_str());
                JsonObject groupJson = kv.value().as<JsonObject>();
                if (groupJson.isNull()) continue;

                Group group;
                parseGroup(groupJson, group, groupId);
                outConfig.library_groups[groupId] = std::move(group);
            }
        }

        // Parse library sprites
        JsonObject spritesObj = libraryObj["sprites"];
        if (!spritesObj.isNull()) {
            for (JsonPair kv : spritesObj) {
                String spriteId = text(kv.key().c_str());
                JsonObject spriteJson = kv.value().as<JsonObject>();
                if (spriteJson.isNull()) continue;

                SpriteInfo info;
                parseSprite(spriteJson, info, spriteId);
                outConfig.sprites[spriteId] = std::move(info);
            }
        }
    }

    Serial.printf("[%s] Parsed config: node=%s, %u displays, %u groups, %u sprites\n",
                  TAG,
                  outConfig.node_id.c_str(),
                  (unsigned)outConfig.displays.size(),
                  (unsigned)outConfig.library_groups.size(),
                  (unsigned)outConfig.sprites.size());

    return true;
}

void ConfigDeserializer::parseDisplay(JsonObject& dispJson, DisplaySlotConfig& outSlot) {
    copyText(outSlot.id, dispJson["id"] | "");
    copyText(outSlot.label, dispJson["label"] | "");
    copyText(outSlot.driver_type, dispJson["driver_type"] | "");
    outSlot.width = dispJson["width"] | 128;
    outSlot.height = dispJson["height"] | 64;
    outSlot.rotation = dispJson["rotation"] | 0;
    outSlot.brightness = constrain(dispJson["brightness"] | 100, 0, 100);

    JsonObject busJson = dispJson["bus"];
    if (!busJson.isNull()) {
        parseBusConfig(busJson, outSlot.bus);

        // Serialize full bus JSON for drivers that need raw pin config
        JsonDocument rawDoc;
        if (!rawDoc.set(busJson) || rawDoc.overflowed()) MemoryReserve::throwOutOfMemory();
        size_t length = measureJson(rawDoc);
        outSlot.rawBusJson = rawDoc.as<String>();
        if (!outSlot.rawBusJson || outSlot.rawBusJson.length() != length) MemoryReserve::throwOutOfMemory();
    }

    Serial.printf("[%s]   Display: %s (%s, %dx%d)\n",
                  TAG, outSlot.id.c_str(), outSlot.driver_type.c_str(),
                  outSlot.width, outSlot.height);
}

void ConfigDeserializer::parseBusConfig(JsonObject& busJson, DisplayBusConfig& outBus) {
    copyText(outBus.type, busJson["type"] | "");
    copyText(outBus.address, busJson["address"] | "");
    outBus.cs = busJson["cs"] | -1;
    outBus.dc = busJson["dc"] | -1;
    outBus.rst = busJson["rst"] | -1;
}

void ConfigDeserializer::parseGroup(JsonObject& groupJson, Group& outGroup, const String& groupId) {
    copyText(outGroup.id, groupId.c_str());
    copyText(outGroup.label, groupJson["label"] | groupId.c_str());

    JsonArray sets = groupJson["sets"];
    if (!sets.isNull()) {
        for (JsonVariant setV : sets) {
            JsonObject setJson = setV.as<JsonObject>();
            if (setJson.isNull()) continue;

            Set set;
            parseSet(setJson, set);
            outGroup.sets.push_back(std::move(set));
        }
    }

    Serial.printf("[%s]   Group: %s (%u sets, %s)\n",
                  TAG, groupId.c_str(), (unsigned)outGroup.sets.size(),
                  outGroup.label.c_str());
}

void ConfigDeserializer::parseSet(JsonObject& setJson, Set& outSet) {
    copyText(outSet.id, setJson["id"] | "");
    copyText(outSet.label, setJson["label"] | outSet.id.c_str());
    outSet.frame_time = setJson["frame_time"] | 0;

    int loopCount = setJson["loop_count"] | 1;
    if (loopCount <= 0) {
        outSet.loop_forever = true;
        outSet.loop_count = 0;
    } else {
        outSet.loop_forever = false;
        outSet.loop_count = loopCount;
    }

    JsonArray frames = setJson["frames"];
    if (!frames.isNull()) {
        for (JsonVariant frameV : frames) {
            JsonObject frameJson = frameV.as<JsonObject>();
            if (frameJson.isNull()) continue;

            Frame frame;
            parseFrame(frameJson, frame);
            outSet.frames.push_back(std::move(frame));
        }
    }
}

void ConfigDeserializer::parseFrame(JsonObject& frameJson, Frame& outFrame) {
    outFrame.duration_ms = frameJson["duration_ms"] | 0;  // 0 = fall back to set frame_time

    const char* bgColorStr = frameJson["bg_color"] | "";
    if (bgColorStr[0]) {
        outFrame.bg_color = hexColorToUint32(bgColorStr);
    } else {
        outFrame.bg_color = 0x000000;
    }

    JsonArray elements = frameJson["elements"];
    if (!elements.isNull()) {
        for (JsonVariant elV : elements) {
            JsonObject elJson = elV.as<JsonObject>();
            if (elJson.isNull()) continue;

            FrameElement el;
            parseElement(elJson, el);
            outFrame.elements.push_back(std::move(el));
        }
    }
}

void ConfigDeserializer::parseElement(JsonObject& elJson, FrameElement& outEl) {
    const char* typeStr = elJson["type"] | "";
    if (strcmp(typeStr, "sprite") == 0) {
        outEl.type = FrameElement::Sprite;
    } else if (strcmp(typeStr, "datavalue") == 0) {
        outEl.type = FrameElement::DataValue;
    } else if (strcmp(typeStr, "bar") == 0) {
        outEl.type = FrameElement::Bar;
    } else {
        outEl.type = FrameElement::Text;
    }

    copyText(outEl.value, elJson["value"] | "");
    copyText(outEl.label, elJson["label"] | "");
    outEl.x = elJson["x"] | 0;
    outEl.size = constrain((int)(elJson["size"] | 1), 1, 8);
    outEl.y = elJson["y"] | 0;

    const char* colorStr = elJson["color"] | "";
    if (colorStr[0]) {
        outEl.color = hexColorToUint32(colorStr);
    } else {
        outEl.color = 0xFFFFFF;
    }
    copyText(outEl.colorKey, elJson["color_key"] | "");
    outEl.format = parseFormat(elJson["format"] | "");
    outEl.width = constrain((int)(elJson["w"] | 0), 0, 800);
    outEl.height = constrain((int)(elJson["h"] | 0), 0, 800);

    if (outEl.type == FrameElement::Bar) {
        JsonObjectConst barJson = elJson["bar"];
        BarSpec& bar = outEl.bar;
        bar.shape = strcmp(barJson["shape"] | "", "arc") == 0 ? BarSpec::Arc : BarSpec::Line;
        bar.w = barJson["w"] | bar.w;
        bar.h = barJson["h"] | bar.h;
        bar.radius = barJson["radius"] | bar.radius;
        bar.thickness = barJson["thickness"] | bar.thickness;
        bar.start = barJson["start"] | bar.start;
        bar.end = barJson["end"] | bar.end;
        bar.segments = constrain((int)(barJson["segments"] | 1), 1, 255);
        bar.gap = constrain((int)(barJson["gap"] | 0), 0, 255);
        const char* track = barJson["bg"] | "";
        bar.track = track[0] != 0;
        if (bar.track) bar.trackColor = hexColorToUint32(track);
    }
}

void ConfigDeserializer::parseSprite(JsonObject& spriteJson, SpriteInfo& outSprite, const String& spriteId) {
    outSprite.width = spriteJson["width"] | 0;
    outSprite.height = spriteJson["height"] | 0;
    copyText(outSprite.data, spriteJson["data"] | "");
    outSprite.image = strcmp(spriteJson["format"] | "", "rgb565") == 0;
    // Unsigned on purpose: a version is any 32-bit value, and reading it as an int gives 0 for half of them
    outSprite.bytes = spriteJson["bytes"] | (uint32_t)0;
    outSprite.version = spriteJson["version"] | (uint32_t)0;

    if (outSprite.image) {
        Serial.printf("[%s]   Image: %s (%dx%d, %u bytes to fetch)\n",
                      TAG, spriteId.c_str(), outSprite.width, outSprite.height, (unsigned)outSprite.bytes);
        return;
    }
    Serial.printf("[%s]   Sprite: %s (%dx%d, %u bytes base64)\n",
                  TAG, spriteId.c_str(), outSprite.width, outSprite.height,
                  (unsigned)outSprite.data.length());
}
