#include "comms/ImageStore.h"

#include <HTTPClient.h>
#include <WiFi.h>
#include <WiFiClientSecure.h>

#include <new>

static const char* TAG = "IMAGE";

static const uint32_t HTTP_TIMEOUT_MS = 8000;
static const uint32_t STALL_TIMEOUT_MS = 5000;
// A failed fetch is tried again after this long, while a face still wants the image
static const uint32_t RETRY_MS = 15000;
// An image drawn this recently is on screen now: never dropped for another
static const uint32_t IN_USE_MS = 3000;
// What images may take: half the spare PSRAM up to a megabyte, or this much without any
static const uint32_t MAX_BUDGET = 1024 * 1024;
static const uint32_t NO_PSRAM_BUDGET = 40 * 1024;

ImageStore& imageStore() {
    static ImageStore store;
    return store;
}

void ImageStore::begin() {
    if (_mutex) return;
    _mutex = xSemaphoreCreateMutex();
    _queue = xQueueCreate(8, sizeof(Request));
    _budget = psramFound() ? min((uint32_t)(ESP.getFreePsram() / 2), MAX_BUDGET) : NO_PSRAM_BUDGET;
    Serial.printf("[%s] Up to %u KB of images%s\n", TAG, (unsigned)(_budget / 1024), psramFound() ? " in PSRAM" : "");
    xTaskCreatePinnedToCore(taskEntry, "imageTask", 8192, this, 4, nullptr, 0);
}

void ImageStore::setServer(const String& host, uint16_t port, bool useTls, bool tlsVerify) {
    if (!_mutex || xSemaphoreTake(_mutex, portMAX_DELAY) != pdTRUE) return;
    _host = host;
    _port = port;
    _useTls = useTls;
    _tlsVerify = tlsVerify;
    xSemaphoreGive(_mutex);
}

const uint8_t* ImageStore::acquire(const String& id, uint32_t version, uint32_t bytes) {
    if (!_mutex || xSemaphoreTake(_mutex, portMAX_DELAY) != pdTRUE) return nullptr;

    Entry& entry = _entries[id];
    if (entry.data && entry.version == version && entry.bytes == bytes) {
        entry.lastUsedMs = millis();
        return entry.data;   // still locked: release() unlocks
    }

    if (!entry.loading) {
        // An older version of the picture is no use to anyone
        if (entry.data) {
            delete[] entry.data;
            _used -= entry.bytes;
            entry = Entry();
        }
        uint32_t now = millis();
        if (!entry.failed || (int32_t)(now - entry.retryAtMs) >= 0) {
            Request request;
            request.version = version;
            request.bytes = bytes;
            bool fits = strlcpy(request.id, id.c_str(), sizeof(request.id)) < sizeof(request.id);
            if (fits && xQueueSend(_queue, &request, 0) == pdTRUE) {
                entry.loading = true;
                entry.failed = false;
                entry.version = version;
                entry.bytes = bytes;
            } else {
                entry.failed = true;
                entry.retryAtMs = now + RETRY_MS;
            }
        }
    }

    xSemaphoreGive(_mutex);
    return nullptr;
}

void ImageStore::release() {
    if (_mutex) xSemaphoreGive(_mutex);
}

void ImageStore::taskEntry(void* self) {
    static_cast<ImageStore*>(self)->run();
}

void ImageStore::run() {
    for (;;) {
        Request request;
        if (xQueueReceive(_queue, &request, portMAX_DELAY) != pdTRUE) continue;

        uint8_t* data = nullptr;
        bool fetched = false;
        if (request.bytes == 0 || request.bytes > _budget) {
            Serial.printf("[%s] '%s' is %u bytes: too large for this board (%u)\n",
                          TAG, request.id, (unsigned)request.bytes, (unsigned)_budget);
        } else {
            bool room = false;
            if (xSemaphoreTake(_mutex, portMAX_DELAY) == pdTRUE) {
                room = makeRoom(request.bytes);
                xSemaphoreGive(_mutex);
            }
            if (!room) {
                Serial.printf("[%s] No room for '%s' (%u bytes) among the images on screen\n",
                              TAG, request.id, (unsigned)request.bytes);
            } else {
                data = new (std::nothrow) uint8_t[request.bytes];
                if (!data) {
                    Serial.printf("[%s] Out of memory for '%s' (%u bytes)\n", TAG, request.id, (unsigned)request.bytes);
                } else {
                    fetched = fetch(request, data);
                }
            }
        }

        if (xSemaphoreTake(_mutex, portMAX_DELAY) == pdTRUE) {
            Entry& entry = _entries[request.id];
            entry.loading = false;
            // The config may have moved on to another version while this one was on its way
            if (fetched && entry.version == request.version && entry.bytes == request.bytes) {
                entry.data = data;
                entry.lastUsedMs = millis();
                entry.failed = false;
                _used += request.bytes;
                data = nullptr;
                Serial.printf("[%s] Loaded '%s' (%u bytes, %u KB of %u KB used)\n", TAG, request.id,
                              (unsigned)request.bytes, (unsigned)(_used / 1024), (unsigned)(_budget / 1024));
            } else {
                entry.failed = true;
                entry.retryAtMs = millis() + RETRY_MS;
            }
            xSemaphoreGive(_mutex);
        }
        delete[] data;
        // Faces redraw either way: with the picture, or to ask again later
        if (fetched) _generation++;
    }
}

// Drops the images drawn longest ago until `bytes` more fit. Call with the mutex held.
bool ImageStore::makeRoom(uint32_t bytes) {
    uint32_t now = millis();
    while (_used + bytes > _budget) {
        Entry* oldest = nullptr;
        for (auto& kv : _entries) {
            Entry& entry = kv.second;
            if (!entry.data || now - entry.lastUsedMs < IN_USE_MS) continue;
            if (!oldest || now - entry.lastUsedMs > now - oldest->lastUsedMs) oldest = &entry;
        }
        if (!oldest) return false;
        delete[] oldest->data;
        _used -= oldest->bytes;
        *oldest = Entry();
    }
    return true;
}

bool ImageStore::fetch(const Request& request, uint8_t* into) {
    String host;
    uint16_t port = 0;
    bool useTls = false;
    bool tlsVerify = true;
    if (xSemaphoreTake(_mutex, portMAX_DELAY) == pdTRUE) {
        host = _host;
        port = _port;
        useTls = _useTls;
        tlsVerify = _tlsVerify;
        xSemaphoreGive(_mutex);
    }
    if (host.length() == 0 || !WiFi.isConnected()) return false;

    String url = String(useTls ? "https" : "http") + "://" + host + ":" + String(port)
               + "/api/sprites/" + request.id + "/raw?v=" + String(request.version);

    // Declared before `http` so they outlive it (see ConfigFetcher)
    WiFiClient plain;
    WiFiClientSecure tls;
    HTTPClient http;
    http.setTimeout(HTTP_TIMEOUT_MS);
    bool begun;
    if (useTls) {
        if (!tlsVerify) tls.setInsecure();
        begun = http.begin(tls, url);
    } else {
        begun = http.begin(plain, url);
    }
    if (!begun) return false;

    int code = http.GET();
    if (code != 200) {
        Serial.printf("[%s] '%s': HTTP %d\n", TAG, request.id, code);
        http.end();
        return false;
    }
    if (http.getSize() != (int)request.bytes) {
        Serial.printf("[%s] '%s': expected %u bytes, server has %d\n",
                      TAG, request.id, (unsigned)request.bytes, http.getSize());
        http.end();
        return false;
    }

    WiFiClient* stream = http.getStreamPtr();
    uint32_t got = 0;
    uint32_t lastData = millis();
    while (got < request.bytes) {
        int available = stream->available();
        if (available > 0) {
            got += stream->readBytes(into + got, min((uint32_t)available, request.bytes - got));
            lastData = millis();
        } else if (!http.connected() || millis() - lastData > STALL_TIMEOUT_MS) {
            break;
        } else {
            vTaskDelay(pdMS_TO_TICKS(2));
        }
    }
    http.end();

    if (got != request.bytes) {
        Serial.printf("[%s] '%s': connection ended at %u of %u bytes\n",
                      TAG, request.id, (unsigned)got, (unsigned)request.bytes);
        return false;
    }
    return true;
}
