#ifndef KLIPPYFACE_SERVER_CLIENT_H
#define KLIPPYFACE_SERVER_CLIENT_H

#include <Arduino.h>
#include <stdint.h>
#include <freertos/FreeRTOS.h>
#include <freertos/queue.h>
#include <WebSocketsClient.h>
#include <ArduinoJson.h>

class DisplayManager;

// WebSocket to the companion server: config refreshes, plus the printer state,
// Moonraker connection status and display commands the server relays.
class ServerClient {
public:
    ServerClient();
    ~ServerClient();

    bool begin(const String& host, uint16_t port, bool useTls = false);
    // Reconnect to a different server (found by discovery); no-op if unchanged
    void retarget(const String& host, uint16_t port, bool useTls);
    void tick();
    void disconnect();
    // How long the socket has been down; 0 while connected
    unsigned long offlineMs() const { return _connected ? 0 : millis() - _lastOnline; }

    void setConfigQueue(QueueHandle_t q) { _configQueue = q; }
    void setConfigVersion(uint32_t version) { _configVersion = version; }
    void setDisplayManager(DisplayManager* dm) { _display = dm; }
    void reannounce();
    bool isConnected() const { return _connected; }
    // "host:port" of the server it's set to; empty before begin()
    String address() const { return _host.isEmpty() ? String() : _host + ":" + String(_port); }
    // Connected, but the server has this node waiting to be accepted
    bool isPending() const { return _connected && _pending; }
    // The server said it was shutting down, and hasn't been heard from since
    bool serverStopped() const { return _serverStopped; }
    // As last reported by the server (Moonraker up and Klipper ready)
    bool isMoonrakerConnected() const { return _connected && _moonrakerConnected; }

private:
    WebSocketsClient _ws;
    String _host;
    uint16_t _port;
    bool _useTls = false;
    QueueHandle_t _configQueue = nullptr;
    DisplayManager* _display = nullptr;
    bool _connected = false;
    bool _moonrakerConnected = false;
    bool _pending = false;
    bool _serverStopped = false;
    String _printerState;   // last klippyface.state, to fire state:* triggers on change
    // Set by refresh_config / stale config_status; tick() runs one fetch for any
    // number of requests, outside the WebSocket callback.
    bool _fetchPending = false;

    unsigned long _lastHeartbeat = 0;
    // ConfigHealth::version() as last told to the server
    uint32_t _configHealthSent = 0;
    unsigned long _lastOnline = 0;
    static const unsigned long HEARTBEAT_INTERVAL = 30000;

    // Chip temperature in °C, NAN until read or on chips without a usable sensor;
    // read every CHIP_TEMP_INTERVAL, sent with the heartbeat and shown as
    // node.chip.temperature
    float _chipTemperature = NAN;
#if CONFIG_IDF_TARGET_ESP32
    // The classic ESP32's sensor is missing on most chips (temperatureRead() then
    // returns a fixed 53.3 °C), so it reports "not supported" rather than a made-up value
    static constexpr bool CHIP_TEMP_SUPPORTED = false;
#else
    static constexpr bool CHIP_TEMP_SUPPORTED = true;
#endif
    unsigned long _lastChipRead = 0;
    bool _chipReadOnce = false;
    static const unsigned long CHIP_TEMP_INTERVAL = 30000;

    String _nodeId;
    String _friendlyName;
    uint32_t _configVersion = 0;

    static ServerClient* _instance;
    static void onWSEvent(WStype_t type, uint8_t* payload, size_t length);

    void handleWSEvent(WStype_t type, uint8_t* payload, size_t length);
    void sendHello();
    void sendHeartbeat();
    void readChipTemperature();
    void handleTextMessage(uint8_t* payload, size_t length);
    void handleState(JsonObjectConst values, bool full);
    void handleDisplayCommand(const JsonDocument& doc);
    void fetchAndQueueConfig();
};

#endif
