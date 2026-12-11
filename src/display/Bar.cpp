#include "display/Bar.h"

// Everything here is whole-number maths, so the web editor's preview
// (ui/src/lib/bar.ts) can draw the same pixels. Keep the two in step.

static const uint8_t MAX_SEGMENTS = 60;

// sin(0..90 degrees) * 16384
static const int16_t SIN14[91] = {
        0,   286,   572,   857,  1143,  1428,  1713,  1997,  2280,  2563,
     2845,  3126,  3406,  3686,  3964,  4240,  4516,  4790,  5063,  5334,
     5604,  5872,  6138,  6402,  6664,  6924,  7182,  7438,  7692,  7943,
     8192,  8438,  8682,  8923,  9162,  9397,  9630,  9860, 10087, 10311,
    10531, 10749, 10963, 11174, 11381, 11585, 11786, 11982, 12176, 12365,
    12551, 12733, 12911, 13085, 13255, 13421, 13583, 13741, 13894, 14044,
    14189, 14330, 14466, 14598, 14726, 14849, 14968, 15082, 15191, 15296,
    15396, 15491, 15582, 15668, 15749, 15826, 15897, 15964, 16026, 16083,
    16135, 16182, 16225, 16262, 16294, 16322, 16344, 16362, 16374, 16382,
    16384
};

// The whole degree a pixel at (dx, dy) from the centre lies in, 0-359,
// clockwise from straight up
static int16_t angleOf(int32_t dx, int32_t dy) {
    int32_t east = dx;
    int32_t north = -dy;
    int32_t a;
    int32_t b;
    int16_t quadrant;
    if (east >= 0 && north > 0) {
        quadrant = 0;
        a = east;
        b = north;
    } else if (east > 0 && north <= 0) {
        quadrant = 90;
        a = -north;
        b = east;
    } else if (east <= 0 && north < 0) {
        quadrant = 180;
        a = -east;
        b = -north;
    } else if (east < 0 && north >= 0) {
        quadrant = 270;
        a = north;
        b = -east;
    } else {
        return 0;
    }

    // The largest k in 0-89 with tan(k) <= a / b
    int16_t lo = 0;
    int16_t hi = 89;
    while (lo < hi) {
        int16_t mid = (lo + hi + 1) / 2;
        if ((int32_t)SIN14[mid] * b <= (int32_t)SIN14[90 - mid] * a) lo = mid;
        else hi = mid - 1;
    }
    return quadrant + lo;
}

namespace {

// A bar's shape worked out once per draw. A pixel in the shape has a position
// along the bar: pixels from its start on a straight bar, degrees on an arc.
struct BarGeometry {
    bool    arc;
    int16_t left, top, width, height;   // bounding box
    int16_t cx, cy;                     // arc centre
    int32_t outer2, inner2;             // arc: squared radii a pixel lies between
    bool    ring;                       // arc with a hole in the middle
    int16_t start;                      // arc: degrees, clockwise from the top
    bool    horizontal;                 // straight: fills left to right, else bottom to top
    int16_t span;                       // length in pixels, or sweep in degrees
    int16_t total;                      // span plus the gap that would follow the last segment
    int16_t segments;
    int16_t gap;
    int16_t fill;                       // how far along the bar is filled

    BarGeometry(const FrameElement& element, uint16_t permille) {
        const BarSpec& bar = element.bar;
        arc = bar.shape == BarSpec::Arc;
        bool wraps = false;
        if (arc) {
            int16_t radius = constrain(bar.radius, 1, 400);
            int16_t thickness = constrain(bar.thickness, 1, radius);
            int16_t inner = radius - thickness;
            cx = element.x;
            cy = element.y;
            left = cx - radius;
            top = cy - radius;
            width = height = 2 * radius + 1;
            outer2 = (int32_t)radius * radius + radius;
            inner2 = (int32_t)inner * inner + inner;
            ring = inner > 0;
            start = ((bar.start % 360) + 360) % 360;
            span = (((bar.end - bar.start - 1) % 360) + 360) % 360 + 1;
            wraps = span == 360;
            horizontal = false;
        } else {
            width = constrain(bar.w, 1, 800);
            height = constrain(bar.h, 1, 800);
            left = element.x - width / 2;
            top = element.y - height / 2;
            horizontal = width >= height;
            span = horizontal ? width : height;
            cx = cy = 0;
            outer2 = inner2 = 0;
            ring = false;
            start = 0;
        }

        segments = constrain((int16_t)bar.segments, 1, min(span, (int16_t)MAX_SEGMENTS));
        if (segments == 1) {
            gap = 0;
        } else {
            int16_t widest = wraps ? span / segments - 1 : (span - segments) / (segments - 1);
            gap = constrain((int16_t)bar.gap, 0, widest);
        }
        total = wraps ? span : span + gap;
        fill = (int16_t)(((int32_t)permille * span + 500) / 1000);
    }

    // Position along the bar of the pixel at (px, py), or -1 when it's outside the shape
    int16_t along(int16_t px, int16_t py) const {
        int16_t t;
        if (arc) {
            int32_t dx = px - cx;
            int32_t dy = py - cy;
            int32_t d2 = dx * dx + dy * dy;
            if (d2 > outer2 || (ring && d2 <= inner2)) return -1;
            t = (angleOf(dx, dy) - start + 360) % 360;
            if (t >= span) return -1;
        } else {
            if (px < left || px >= left + width || py < top || py >= top + height) return -1;
            t = horizontal ? px - left : top + height - 1 - py;
        }
        if (segments > 1) {
            int32_t segment = (int32_t)t * segments / total;
            if (t >= (segment + 1) * total / segments - gap) return -1;
        }
        return t;
    }
};

}

uint16_t barPermille(const FrameElement& element, const PrinterState* state) {
    float value = 0;
    if (!state || !state->number(element.value, value) || isnan(value)) return 0;
    return (uint16_t)lroundf(constrain(value, 0.0f, 1.0f) * 1000);
}

void renderBarElement(const FrameElement& element, DisplayDriver& display,
                      const PrinterState* state, uint32_t fillColor) {
    BarGeometry bar(element, barPermille(element, state));
    if (!display.rowsVisible(bar.top, bar.height)) return;

    bool color = display.isColor();
    bool track = element.bar.track;

    for (int16_t py = max((int16_t)0, bar.top); py < bar.top + bar.height && py < display.height(); py++) {
        if (!display.rowsVisible(py, 1)) continue;

        // Same-coloured pixels next to each other go out as one run
        int16_t runStart = 0;
        int16_t runLength = 0;
        uint32_t runColor = 0;
        for (int16_t px = max((int16_t)0, bar.left); px < bar.left + bar.width && px < display.width(); px++) {
            bool lit = false;
            uint32_t pixel = 0;
            int16_t t = bar.along(px, py);
            if (t >= 0) {
                if (t < bar.fill) {
                    lit = true;
                    pixel = fillColor;
                } else if (track && color) {
                    lit = true;
                    pixel = element.bar.trackColor;
                } else if (track) {
                    lit = bar.along(px - 1, py) < 0 || bar.along(px + 1, py) < 0
                          || bar.along(px, py - 1) < 0 || bar.along(px, py + 1) < 0;
                    pixel = 0xFFFFFF;
                }
            }

            if (lit && runLength > 0 && pixel == runColor) {
                runLength++;
                continue;
            }
            if (runLength > 0) display.fillRect(runStart, py, runLength, 1, runColor);
            runStart = px;
            runLength = lit ? 1 : 0;
            runColor = pixel;
        }
        if (runLength > 0) display.fillRect(runStart, py, runLength, 1, runColor);
    }
}
