#ifndef KLIPPYFACE_RENDERER_H
#define KLIPPYFACE_RENDERER_H

#include <Arduino.h>
#include <stdint.h>
#include <map>
#include "engine/Config.h"
#include "display/DisplayDriver.h"
#include "display/Sprite.h"

// scrollStep picks the position of data values too long for their line; pass a
// counter that goes up by one per scroll step.
void renderFrame(const Frame& frame, DisplayDriver& display,
                 const std::map<String, Sprite>* sprites = nullptr,
                 const PrinterState* state = nullptr,
                 uint32_t scrollStep = 0);

// Width a line of text at rows [top, top + h) can use: the panel's width, or on
// a round panel the chord that fits inside the circle across all of those rows.
int16_t visibleWidth(const DisplayDriver& display, int16_t top, int16_t h);

// Whether the frame has a data value that is scrolling, so it needs redrawing every step
bool frameScrolls(const Frame& frame, const DisplayDriver& display, const PrinterState* state);

#endif
