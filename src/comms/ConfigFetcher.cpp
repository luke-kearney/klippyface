#include "ConfigFetcher.h"

#include "engine/ConfigHealth.h"

#include <HTTPClient.h>
#include <WiFi.h>
#include <WiFiClientSecure.h>

static const char* TAG = "CONFIG";

// The newest config this firmware reads, sent with the request so the server
// leaves out what it wouldn't understand. 2: bar elements. 3: image sprites
// as a reference to fetch (see ImageStore), not 1-bit data
static const uint8_t CONFIG_CONTRACT = 3;

String ConfigFetcher::fetchConfig(const String& host, uint16_t port,
                                   bool useTls, bool tlsVerify,
                                   const String& mac) {
    if (!WiFi.isConnected()) {
        Serial.printf("[%s] WiFi not connected — skipping fetch\n", TAG);
        return "";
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
        return "";
    }

    char reason[ConfigHealth::REASON_LEN];
    int httpCode = http.GET();
    if (httpCode <= 0) {
        Serial.printf("[%s] HTTP GET failed: %s\n", TAG, http.errorToString(httpCode).c_str());
        snprintf(reason, sizeof(reason), "fetch: %s", http.errorToString(httpCode).c_str());
        ConfigHealth::fail(reason);
        http.end();
        return "";
    }

    if (httpCode != 200) {
        Serial.printf("[%s] HTTP %d — unexpected status\n", TAG, httpCode);
        snprintf(reason, sizeof(reason), "fetch: HTTP %d", httpCode);
        ConfigHealth::fail(reason);
        http.end();
        return "";
    }

    int size = http.getSize();
    String body = http.getString();
    Serial.printf("[%s] HTTP 200 (%u bytes)\n", TAG, (unsigned)body.length());
    http.end();
    // An empty body for a config with a length: there was no room for it. A board
    // without PSRAM can't hold a string over 64 KB at all.
    if (body.length() == 0 && size > 0) {
        snprintf(reason, sizeof(reason), "too large: %d bytes", size);
        ConfigHealth::fail(reason);
    } else if (body.length() == 0) {
        ConfigHealth::fail("fetch: empty reply");
    }
    return body;
}
