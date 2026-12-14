#include "engine/MemoryReserve.h"

#include <Arduino.h>
#include <stdlib.h>

#include <new>

static const char* TAG = "MEMORY";

// Only the display task loads configs, but `new` can fail on any task, so the
// pointer is swapped atomically: whoever gets it frees it.
static void* volatile reserve = nullptr;
static portMUX_TYPE reserveLock = portMUX_INITIALIZER_UNLOCKED;

static void giveBack() {
    portENTER_CRITICAL(&reserveLock);
    void* block = reserve;
    reserve = nullptr;
    portEXIT_CRITICAL(&reserveLock);
    free(block);
}

// `new` calls this when malloc fails. Without a handler it throws at once, and
// that throw needs memory there may not be.
static void outOfMemory() {
    giveBack();
    throw std::bad_alloc();
}

namespace MemoryReserve {

void begin() {
    refill();
    std::set_new_handler(outOfMemory);
}

void throwOutOfMemory() {
    giveBack();
    throw std::bad_alloc();
}

void refill() {
    if (reserve) return;
    void* block = malloc(BYTES);
    if (!block) {
        Serial.printf("[%s] No room for the %u byte reserve\n", TAG, (unsigned)BYTES);
        return;
    }
    portENTER_CRITICAL(&reserveLock);
    bool taken = reserve != nullptr;
    if (!taken) reserve = block;
    portEXIT_CRITICAL(&reserveLock);
    if (taken) free(block);
}

}
