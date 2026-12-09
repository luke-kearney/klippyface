#ifndef KLIPPYFACE_STATUS_SCREEN_H
#define KLIPPYFACE_STATUS_SCREEN_H

#include <stdint.h>

#include "display/DisplayDriver.h"
#include "display/NodeStatus.h"

// The built-in screen shown while there are no faces to show: what the node is
// doing (setup, WiFi, server, waiting to be accepted) and why it's stuck.
// Fits any panel, from a 128x64 OLED to the round 240x240. Draws one band; the
// caller loops the driver's bands as for renderFrame().
void renderStatus(DisplayDriver& display, const NodeStatus::Snapshot& status, uint32_t dotStep);

// Whether the stage shows the moving "working on it" dots, so needs redrawing as they step
bool statusAnimates(NodeStatus::Stage stage);

#endif
