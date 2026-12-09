#include "Settings.h"

nvs_handle_t Settings::_handle = 0;
bool Settings::_ready = false;

static const char* TAG = "SETTINGS";
static const char* NVS_NS = "klippyface";

// ---- Key names ----
static const char* KEY_PROVISIONED = "provisioned";
static const char* KEY_WIFI_SSID   = "wifi_ssid";
static const char* KEY_WIFI_PASS   = "wifi_pass";
// Nodes set up before the server relayed Moonraker saved its host here, and
// the server usually runs on the same machine; read only as a fallback.
static const char* KEY_LEGACY_MK_HOST = "mk_host";
static const char* KEY_SV_HOST     = "sv_host";
static const char* KEY_SV_PORT     = "sv_port";
static const char* KEY_SV_TLS      = "sv_tls";
static const char* KEY_SV_TLS_VER  = "sv_tls_ver";
static const char* KEY_NODE_MAC    = "node_mac";
static const char* KEY_FRIENDLY    = "friendly";
static const char* KEY_BOOT_ROT    = "boot_rot";

bool Settings::begin() {
    esp_err_t err = nvs_flash_init();
    if (err == ESP_ERR_NVS_NO_FREE_PAGES || err == ESP_ERR_NVS_NEW_VERSION_FOUND) {
        // NVS partition was truncated or has a new version — erase and retry
        nvs_flash_erase();
        err = nvs_flash_init();
    }
    if (err != ESP_OK) {
        Serial.printf("[%s] NVS init failed: %s\n", TAG, esp_err_to_name(err));
        return false;
    }

    err = nvs_open(NVS_NS, NVS_READWRITE, &_handle);
    if (err != ESP_OK) {
        Serial.printf("[%s] NVS open failed: %s\n", TAG, esp_err_to_name(err));
        return false;
    }

    _ready = true;
    Serial.printf("[%s] Initialized — NVS namespace \"%s\"\n", TAG, NVS_NS);
    Serial.printf("[%s] Provisioned: %s\n", TAG, isProvisioned() ? "yes" : "no");
    return true;
}

bool Settings::isProvisioned() {
    if (!_ready) return false;
    uint8_t val = 0;
    nvs_get_u8(_handle, KEY_PROVISIONED, &val);
    return val == 1;
}

void Settings::setProvisioned(bool provisioned) {
    if (!_ready) return;
    nvs_set_u8(_handle, KEY_PROVISIONED, provisioned ? 1 : 0);
    commit();
    Serial.printf("[%s] Provisioned: %s\n", TAG, provisioned ? "yes" : "no");
}

// ---- WiFi ----

String Settings::getWifiSsid()       { return readString(KEY_WIFI_SSID, ""); }
String Settings::getWifiPassword()   { return readString(KEY_WIFI_PASS, ""); }

void Settings::setWifiCredentials(const String& ssid, const String& password) {
    writeString(KEY_WIFI_SSID, ssid);
    writeString(KEY_WIFI_PASS, password);
    Serial.printf("[%s] WiFi: %s (********)\n", TAG, ssid.c_str());
}

// ---- Companion server ----

String Settings::getServerHost() {
    String sv = readString(KEY_SV_HOST, "");
    if (sv.length() > 0) return sv;
    return readString(KEY_LEGACY_MK_HOST, "");
}

uint16_t Settings::getServerPort() {
    if (!_ready) return 5000;
    uint16_t port = 0;
    nvs_get_u16(_handle, KEY_SV_PORT, &port);
    if (port > 0) return port;
    return 5000;
}

bool Settings::getServerUseTls() {
    if (!_ready) return false;
    uint8_t val = 0;
    nvs_get_u8(_handle, KEY_SV_TLS, &val);
    return val == 1;
}

bool Settings::getServerTlsVerify() {
    if (!_ready) return false;
    uint8_t val = 0;
    nvs_get_u8(_handle, KEY_SV_TLS_VER, &val);
    return val == 1;
}

void Settings::setServerHost(const String& host, uint16_t port) {
    writeString(KEY_SV_HOST, host);
    if (_ready) {
        nvs_set_u16(_handle, KEY_SV_PORT, port);
    }
    Serial.printf("[%s] Server: %s:%u\n", TAG, host.c_str(), port);
}

void Settings::setServerUseTls(bool useTls) {
    if (!_ready) return;
    nvs_set_u8(_handle, KEY_SV_TLS, useTls ? 1 : 0);
    commit();
    Serial.printf("[%s] Server TLS: %s\n", TAG, useTls ? "https" : "http");
}

void Settings::setServerTlsVerify(bool verify) {
    if (!_ready) return;
    nvs_set_u8(_handle, KEY_SV_TLS_VER, verify ? 1 : 0);
    commit();
    Serial.printf("[%s] Server TLS verify: %s\n", TAG, verify ? "on" : "off");
}

// ---- Node identity ----

String Settings::getNodeMac()        { return readString(KEY_NODE_MAC, ""); }
String Settings::getFriendlyName()   { return readString(KEY_FRIENDLY, ""); }

void Settings::setNodeMac(const String& mac)  { writeString(KEY_NODE_MAC, mac); }
void Settings::setFriendlyName(const String& name) { writeString(KEY_FRIENDLY, name); }

uint8_t Settings::getBootRotation() {
    if (!_ready) return 0;
    uint8_t val = 0;
    nvs_get_u8(_handle, KEY_BOOT_ROT, &val);
    return val & 3;
}

void Settings::setBootRotation(uint8_t rotation) {
    if (!_ready || getBootRotation() == (rotation & 3)) return;
    nvs_set_u8(_handle, KEY_BOOT_ROT, rotation & 3);
    commit();
    Serial.printf("[%s] Status screen rotation: %u\n", TAG, rotation & 3);
}

// ---- Lifecycle ----

void Settings::clear() {
    if (!_ready) return;
    nvs_erase_all(_handle);
    commit();
    Serial.printf("[%s] Factory reset — all NVS erased\n", TAG);
}

void Settings::commit() {
    if (!_ready) return;
    nvs_commit(_handle);
}

// ---- Private helpers ----

String Settings::readString(const char* key, const String& fallback) {
    if (!_ready) return fallback;
    size_t len = 0;
    if (nvs_get_str(_handle, key, nullptr, &len) != ESP_OK || len == 0) {
        return fallback;
    }
    char* buf = new char[len];
    nvs_get_str(_handle, key, buf, &len);
    String result = String(buf);
    delete[] buf;
    return result;
}

void Settings::writeString(const char* key, const String& value) {
    if (!_ready) return;
    nvs_set_str(_handle, key, value.c_str());
}
