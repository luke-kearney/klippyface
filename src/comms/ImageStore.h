#ifndef KLIPPYFACE_IMAGE_STORE_H
#define KLIPPYFACE_IMAGE_STORE_H

#include <Arduino.h>
#include <stdint.h>
#include <atomic>
#include <map>
#include <freertos/FreeRTOS.h>
#include <freertos/queue.h>
#include <freertos/semphr.h>

// Image sprites aren't in the config: the node fetches each one from the server
// (GET /api/sprites/<id>/raw) the first time a face draws it, keeps it while it's
// in use, and drops the one drawn longest ago when a new one needs the room.
//
// The display task asks with acquire()/release(); a task of its own does the
// fetching, so drawing never waits on the network. Every access takes the mutex.
class ImageStore {
public:
    // Creates the fetch task. Call once, before the display task draws.
    void begin();

    // Where images come from: the server the node's socket is on
    void setServer(const String& host, uint16_t port, bool useTls, bool tlsVerify);

    // The image's bytes (RGB565, then its mask if it has one) when it's here in
    // this version. The store stays locked until release(), so the bytes can't go
    // away mid-draw. nullptr when it isn't here: it has been asked for, and
    // generation() moves when it arrives. Don't call release() after a nullptr.
    const uint8_t* acquire(const String& id, uint32_t version, uint32_t bytes);
    void release();

    // Bumped whenever an image arrives, so faces waiting on one redraw
    uint32_t generation() const { return _generation.load(); }

    // On a board without PSRAM, images and a config reload share the chip's own
    // RAM, and an image held through a reload leaves too little to parse it.
    // makeWayForConfig() drops every image and stops fetching until resume(), or
    // until HOLD_MS has passed in case resume() never comes. Both do nothing on
    // a board with PSRAM.
    void makeWayForConfig();
    void resume();

private:
    struct Entry {
        uint32_t version    = 0;
        uint32_t bytes      = 0;
        uint8_t* data       = nullptr;
        uint32_t lastUsedMs = 0;
        bool     loading    = false;
        bool     failed     = false;
        uint32_t retryAtMs  = 0;
    };

    struct Request {
        char     id[48];
        uint32_t version;
        uint32_t bytes;
    };

    static void taskEntry(void* self);
    void run();
    bool fetch(const Request& request, uint8_t* into);
    bool makeRoom(uint32_t bytes);
    bool holding() const;

    SemaphoreHandle_t       _mutex = nullptr;
    QueueHandle_t           _queue = nullptr;
    std::map<String, Entry> _entries;
    uint32_t                _used = 0;
    uint32_t                _budget = 0;
    std::atomic<uint32_t>   _generation{0};
    std::atomic<bool>       _hold{false};
    std::atomic<uint32_t>   _holdSinceMs{0};
    std::atomic<bool>       _fetching{false};

    String   _host;
    uint16_t _port = 0;
    bool     _useTls = false;
    bool     _tlsVerify = true;
};

ImageStore& imageStore();

#endif
