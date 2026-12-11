#ifndef KLIPPYFACE_CONFIG_HEALTH_H
#define KLIPPYFACE_CONFIG_HEALTH_H

#include <Arduino.h>
#include <stdint.h>

// Whether the last config from the server could be loaded. A config that
// can't be fetched, held or parsed leaves the node on its old one, which looks
// fine from outside: this is how the server finds out. Set from the server
// task (fetch) and the display task (parse), read by the heartbeat, so every
// access is behind a spinlock.
namespace ConfigHealth {
    static const size_t REASON_LEN = 64;

    // The config couldn't be loaded: "fetch: HTTP 500", "too large: 134000 bytes",
    // "parse: InvalidInput". Kept until one loads.
    void fail(const char* reason);
    // A config loaded: nothing to report
    void ok();
    // Copies the reason into `out`; false when the last config loaded
    bool error(char* out, size_t size);
    // Moves whenever the state changes, so the heartbeat can go out at once
    uint32_t version();
}

#endif
