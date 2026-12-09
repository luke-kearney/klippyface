#ifndef KLIPPYFACE_WIFI_MANAGER_H
#define KLIPPYFACE_WIFI_MANAGER_H

#include <Arduino.h>
#include <WiFi.h>
#include <freertos/event_groups.h>

class WifiManager {
public:
    WifiManager();
    ~WifiManager();

    void begin(const String& ssid, const String& password);
    void tick();

    bool isConnected() const;
    IPAddress getIP() const;
    String getSSID() const;
    int8_t getRSSI() const;
    // Why it isn't connected, in a few words for the status screen; "" if
    // connected or nothing has failed yet
    String failureText() const;

    EventGroupHandle_t getEventGroup() const;
    bool waitForConnection(TickType_t timeout = portMAX_DELAY);

    static const uint8_t EVENT_CONNECTED    = BIT0;
    static const uint8_t EVENT_DISCONNECTED = BIT1;

private:
    EventGroupHandle_t _eventGroup;
    String _ssid;
    String _password;
    bool _initialized;
    unsigned long _lastReconnectAttempt;
    // Last disconnect reason (wifi_err_reason_t), 0 = none
    volatile uint8_t _lastReason = 0;
    // Joined the network but no address yet: since when (0 = not waiting)
    volatile unsigned long _associatedAt = 0;
    static const unsigned long NO_ADDRESS_AFTER_MS = 8000;

    static void onWiFiEvent(WiFiEvent_t event, WiFiEventInfo_t info);
};

#endif
