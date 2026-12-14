#ifndef KLIPPYFACE_MEMORY_RESERVE_H
#define KLIPPYFACE_MEMORY_RESERVE_H

#include <stddef.h>

// A little memory kept back so running out can always be reported. Raising
// std::bad_alloc allocates the exception, and the Arduino core sets aside no
// emergency pool for it (CONFIG_CXX_EXCEPTIONS_EMG_POOL_SIZE=0): with the heap
// truly empty the throw itself fails and the node aborts, so the catch around a
// config load never runs. begin() takes the reserve and installs a new_handler
// that gives it back before throwing; refill() takes it again afterwards.
namespace MemoryReserve {
    static const size_t BYTES = 2048;

    // Call once at boot, before anything can run out
    void begin();
    // Gives the reserve back and throws std::bad_alloc: for code that finds
    // out for itself it is short, as `new` does through the handler
    [[noreturn]] void throwOutOfMemory();
    // Takes the reserve again if it was given back. Call once a load is over.
    void refill();
}

#endif
