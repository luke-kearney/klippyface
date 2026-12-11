#ifndef KLIPPYFACE_BAR_H
#define KLIPPYFACE_BAR_H

#include <Arduino.h>
#include <stdint.h>

#include "display/DisplayDriver.h"
#include "engine/Config.h"

// How full a bar is, 0-1000: its data key's value (0-1, like print progress)
// in thousandths. 0 when the key is missing or isn't a number.
uint16_t barPermille(const FrameElement& element, const PrinterState* state);

// Draws a bar element: the filled part in fillColor, and the rest of its shape
// in the track colour when it has one. A monochrome panel can't tell the two
// apart, so there the track is drawn as a one-pixel outline.
void renderBarElement(const FrameElement& element, DisplayDriver& display,
                      const PrinterState* state, uint32_t fillColor);

#endif
