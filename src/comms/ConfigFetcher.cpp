#include "ConfigFetcher.h"

#include "engine/ConfigHealth.h"

#include <HTTPClient.h>
#include <WiFi.h>
#include <WiFiClientSecure.h>

#include <new>

static const char* TAG = "CONFIG";

// The newest config this firmware reads, sent with the request so the server
// leaves out what it wouldn't understand. 2: bar elements. 3: image sprites
// as a reference to fetch (see ImageStore), not 1-bit data. 4: time formats
// on data values, and the time-left and done-at keys
static const uint8_t CONFIG_CONTRACT = 4;

char* ConfigFetcher::fetchConfig(const String& host, uint16_t port,
                                  bool useTls, bool tlsVerify,
                                  const String& mac) {
    if (!WiFi.isConnected()) {
        Serial.printf("[%s] WiFi not connected — skipping fetch\n", TAG);
        return nullptr;
    }

    String scheme = useTls ? "https" : "http";
    String url = scheme + "://" + host + ":" + String(port)
               + "/api/config/node?mac=" + mac + "&contract=" + String(CONFIG_CONTRACT);

    Serial.printf("[%s] Fetching config from %s://%s:%u ...\n",
                  TAG, scheme.c_str(), host.c_str(), port);

    // Declared before `http` so they outlive it: HTTPClient reads the body
    // through the client and stops it in end()/its destructor.
    WiFiClient plain;
    WiFiClientSecure tls;
    HTTPClient http;
    http.setTimeout(HTTP_TIMEOUT_MS);

    bool begun;
    if (useTls) {
        if (!tlsVerify) {
            tls.setInsecure();
            Serial.printf("[%s] HTTPS without cert verification\n", TAG);
        } else {
            Serial.printf("[%s] HTTPS with cert verification (built-in CA bundle)\n", TAG);
        }
        begun = http.begin(tls, url);
    } else {
        begun = http.begin(plain, url);
    }
    if (!begun) {
        Serial.printf("[%s] Bad config URL\n", TAG);
        ConfigHealth::fail("fetch: bad address");
        return nullptr;
    }

    char reason[ConfigHealth::REASON_LEN];
    int httpCode = http.GET();
    if (httpCode <= 0) {
        Serial.printf("[%s] HTTP GET failed: %s\n", TAG, http.errorToString(httpCode).c_str());
        snprintf(reason, sizeof(reason), "fetch: %s", http.errorToString(httpCode).c_str());
        ConfigHealth::fail(reason);
        http.end();
        return nullptr;
    }

    if (httpCode != 200) {
        Serial.printf("[%s] HTTP %d — unexpected status\n", TAG, httpCode);
        snprintf(reason, sizeof(reason), "fetch: HTTP %d", httpCode);
        ConfigHealth::fail(reason);
        http.end();
        return nullptr;
    }

    // Told the length, the body is read straight into the one buffer the parser
    // will use. Going through a String and copying it out needs two blocks that
    // size at once, and a board without PSRAM that already holds a config doesn't
    // have a second: every reload failed there.
    int size = http.getSize();
    if (size > 0) {
        char* json = new (std::nothrow) char[(size_t)size + 1];
        if (!json) {
            Serial.printf("[%s] No memory for %d byte config\n", TAG, size);
            snprintf(reason, sizeof(reason), "too large: %d bytes", size);
            ConfigHealth::fail(reason);
            http.end();
            return nullptr;
        }
        WiFiClient* stream = http.getStreamPtr();
        int got = 0;
        uint32_t lastData = millis();
        while (got < size) {
            int available = stream->available();
            if (available > 0) {
                got += stream->readBytes(json + got, min(available, size - got));
                lastData = millis();
            } else if (!http.connected() || millis() - lastData > (uint32_t)HTTP_TIMEOUT_MS) {
                break;
            } else {
                vTaskDelay(pdMS_TO_TICKS(2));
            }
        }
        http.end();
        if (got != size) {
            Serial.printf("[%s] Connection ended at %d of %d bytes\n", TAG, got, size);
            ConfigHealth::fail("fetch: connection lost");
            delete[] json;
            return nullptr;
        }
        json[size] = '\0';
        Serial.printf("[%s] HTTP 200 (%d bytes)\n", TAG, size);
        return json;
    }

    // A server from before 0.12.0 doesn't say how long the config is
    String body = http.getString();
    Serial.printf("[%s] HTTP 200 (%u bytes)\n", TAG, (unsigned)body.length());
    http.end();
    if (body.length() == 0) {
        ConfigHealth::fail("fetch: empty reply");
        return nullptr;
    }
    char* json = new (std::nothrow) char[body.length() + 1];
    if (!json) {
        Serial.printf("[%s] No memory for %u byte config\n", TAG, (unsigned)body.length());
        snprintf(reason, sizeof(reason), "too large: %u bytes", (unsigned)body.length());
        ConfigHealth::fail(reason);
        return nullptr;
    }
    memcpy(json, body.c_str(), body.length() + 1);
    return json;
}
