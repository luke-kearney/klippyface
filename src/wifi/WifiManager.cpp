#include "WifiManager.h"

static WifiManager* gInstance = nullptr;

static const char* TAG = "WIFI";
static const unsigned long RECONNECT_INTERVAL_MS = 10000;

WifiManager::WifiManager()
    : _eventGroup(nullptr)
    , _initialized(false)
    , _lastReconnectAttempt(0) {
}

WifiManager::~WifiManager() {
    if (_eventGroup) {
        vEventGroupDelete(_eventGroup);
    }
    if (gInstance == this) {
        gInstance = nullptr;
    }
}

void WifiManager::begin(const String& ssid, const String& password) {
    _ssid = ssid;
    _password = password;

    _eventGroup = xEventGroupCreate();

    WiFi.onEvent(onWiFiEvent);

    gInstance = this;
    _initialized = true;

    WiFi.mode(WIFI_STA);
    WiFi.begin(_ssid.c_str(), _password.c_str());
    // Counts as the first attempt: tick() reconnecting straight away would cut
    // this one off before the router has answered
    _lastReconnectAttempt = millis() ? millis() : 1;

    Serial.printf("[%s] Connecting to %s...\n", TAG, _ssid.c_str());
}

void WifiManager::tick() {
    if (!_initialized) return;

    if (WiFi.status() != WL_CONNECTED) {
        if (_lastReconnectAttempt == 0 ||
            millis() - _lastReconnectAttempt >= RECONNECT_INTERVAL_MS) {
            _lastReconnectAttempt = millis();
            Serial.printf("[%s] Reconnecting to %s...\n", TAG, _ssid.c_str());
            WiFi.reconnect();
        }
    }
}

// Short enough for one line of the status screen
static const char* reasonText(uint8_t reason) {
    switch (reason) {
        case WIFI_REASON_NO_AP_FOUND:
            return "Network not found";
        case WIFI_REASON_AUTH_FAIL:
        case WIFI_REASON_4WAY_HANDSHAKE_TIMEOUT:
        case WIFI_REASON_HANDSHAKE_TIMEOUT:
        case WIFI_REASON_MIC_FAILURE:
            return "Wrong password?";
        case WIFI_REASON_AUTH_EXPIRE:
        case WIFI_REASON_ASSOC_EXPIRE:
            return "Router didn't reply";
        case WIFI_REASON_ASSOC_FAIL:
        case WIFI_REASON_ASSOC_TOOMANY:
        case WIFI_REASON_NOT_AUTHED:
        case WIFI_REASON_NOT_ASSOCED:
            return "Router refused";
        case WIFI_REASON_BEACON_TIMEOUT:
            return "Signal lost";
        case WIFI_REASON_CONNECTION_FAIL:
            return "Couldn't connect";
        default:
            return nullptr;
    }
}

String WifiManager::failureText() const {
    if (isConnected()) return "";

    unsigned long associatedAt = _associatedAt;
    if (associatedAt != 0 && millis() - associatedAt > NO_ADDRESS_AFTER_MS)
        return "No IP from router";

    uint8_t reason = _lastReason;
    if (reason == 0) return "";
    const char* text = reasonText(reason);
    return text ? String(text) : "Failed (code " + String(reason) + ")";
}

String WifiManager::failureSignal() const {
    if (failureText().isEmpty()) return "";
    int8_t rssi = _lastRssi;
    return rssi != 0 ? "Signal " + String(rssi) + "dBm" : "";
}

bool WifiManager::isConnected() const {
    return WiFi.status() == WL_CONNECTED;
}

IPAddress WifiManager::getIP() const {
    return WiFi.localIP();
}

String WifiManager::getSSID() const {
    return WiFi.SSID();
}

int8_t WifiManager::getRSSI() const {
    return WiFi.RSSI();
}

EventGroupHandle_t WifiManager::getEventGroup() const {
    return _eventGroup;
}

bool WifiManager::waitForConnection(TickType_t timeout) {
    if (!_eventGroup) return false;
    EventBits_t bits = xEventGroupWaitBits(
        _eventGroup, EVENT_CONNECTED, pdFALSE, pdFALSE, timeout);
    return (bits & EVENT_CONNECTED) != 0;
}

void WifiManager::onWiFiEvent(WiFiEvent_t event, WiFiEventInfo_t info) {
    if (!gInstance) return;

    switch (event) {
        case ARDUINO_EVENT_WIFI_STA_CONNECTED:
            gInstance->_associatedAt = millis() ? millis() : 1;
            break;

        case ARDUINO_EVENT_WIFI_STA_GOT_IP:
            Serial.printf("[%s] Connected, IP: %s, signal %d dBm\n", TAG,
                          WiFi.localIP().toString().c_str(), WiFi.RSSI());
            gInstance->_associatedAt = 0;
            gInstance->_lastReason = 0;
            gInstance->_lastRssi = 0;
            xEventGroupClearBits(gInstance->_eventGroup, EVENT_DISCONNECTED);
            xEventGroupSetBits(gInstance->_eventGroup, EVENT_CONNECTED);
            break;

        case ARDUINO_EVENT_WIFI_STA_DISCONNECTED: {
            uint8_t reason = info.wifi_sta_disconnected.reason;
            int8_t rssi = info.wifi_sta_disconnected.rssi;
            const char* text = reasonText(reason);
            Serial.printf("[%s] Disconnected (reason %u%s%s, signal %d dBm)\n", TAG, reason,
                          text ? ": " : "", text ? text : "", rssi);
            gInstance->_associatedAt = 0;
            // Our own reconnect() drops the link first: that isn't the reason it's failing
            if (reason != WIFI_REASON_ASSOC_LEAVE) {
                gInstance->_lastReason = reason;
                gInstance->_lastRssi = rssi;
            }
            xEventGroupClearBits(gInstance->_eventGroup, EVENT_CONNECTED);
            xEventGroupSetBits(gInstance->_eventGroup, EVENT_DISCONNECTED);
            break;
        }

        default:
            break;
    }
}
