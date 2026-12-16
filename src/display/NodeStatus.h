#ifndef KLIPPYFACE_NODE_STATUS_H
#define KLIPPYFACE_NODE_STATUS_H

#include <Arduino.h>
#include <stdint.h>

// What the node is doing on its way to showing faces, for the built-in status
// screen. Written by the network tasks (core 0), read by the display task.
class NodeStatus {
public:
    enum Stage : uint8_t {
        Starting,
        Setup,              // not provisioned: setup access point is up. detail1: note
        WifiConnecting,     // detail1: network name, detail2: why the last try failed,
                            // detail3: signal at that failure
        FindingServer,      // looking for the server over mDNS. detail1: IP and signal
        ServerConnecting,   // detail1: server address, detail2: IP and signal
        ServerOffline,      // as ServerConnecting, after it hasn't answered for a while
        ServerStopped,      // the server said it was shutting down
        Pending,            // connected, waiting to be accepted. detail1: MAC address
        LoadingConfig,      // connected, no config yet. detail1: hint
        NoDisplays,         // the config has no display for this node
        Online,             // faces are showing
    };

    static const size_t DETAIL_LEN = 48;

    struct Snapshot {
        Stage    stage = Starting;
        char     detail1[DETAIL_LEN] = "";
        char     detail2[DETAIL_LEN] = "";
        char     detail3[DETAIL_LEN] = "";
        uint32_t version = 0;  // goes up whenever anything above changes
    };

    static void set(Stage stage, const char* detail1 = "", const char* detail2 = "",
                    const char* detail3 = "");
    static Snapshot get();
};

#endif
