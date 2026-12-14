#include "display/Renderer.h"
#include "comms/ImageStore.h"
#include "display/Bar.h"
#include "display/FontText.h"

static const char* TAG = "RENDER";

// Pixels kept clear of a round panel's edge, and the gap between repeats of a scrolling value
static const int16_t ROUND_MARGIN = 8;
static const char* SCROLL_GAP = "   ";

// The element's colour, or the colour its color_key reads (e.g. the loaded filament's).
// Monochrome panels keep the fixed colour: a black filament would switch the pixels off.
static uint32_t elementColor(const FrameElement& element, const PrinterState* state,
                             const DisplayDriver& display) {
    if (element.colorKey.length() == 0 || !state || !display.isColor()) return element.color;
    return state->color(element.colorKey, element.color);
}

static void renderTextElement(const FrameElement& element, DisplayDriver& display,
                              const PrinterState* state) {
    std::string glyphs = toFontText(element.value.c_str());
    const char* text = glyphs.c_str();
    size_t len = glyphs.length();

    // GFX 5x7 font: 6x8 cells, scaled by the element size
    int16_t textW = (int16_t)(len * 6 * element.size);
    int16_t textH = 8 * element.size;

    int16_t cx = element.x - textW / 2;
    int16_t cy = element.y - textH / 2;
    // Text wider than the panel wraps onto more lines: keep it in every band
    if (textW <= display.width() && !display.rowsVisible(cy, textH)) return;

    display.setTextColor(elementColor(element, state, display));
    display.setTextSize(element.size);
    display.setCursor(cx, cy);
    display.print(text);
}

int16_t visibleWidth(const DisplayDriver& display, int16_t top, int16_t h) {
    if (!display.isRound()) return display.width();

    float r = display.width() / 2.0f;
    float d = max(fabsf(top - r), fabsf(top + h - r));
    if (d >= r) return 0;
    return (int16_t)(2 * sqrtf(r * r - d * d)) - ROUND_MARGIN;
}

// A data value's text, and how many characters of it fit on its line (0 = all of it)
static std::string dataValueText(const FrameElement& element, const DisplayDriver& display,
                                 const PrinterState* state, size_t& fitChars) {
    std::string glyphs = toFontText(state->resolve(element.value, element.format).c_str());
    int16_t charW = 6 * element.size;
    int16_t textH = 8 * element.size;
    int16_t avail = visibleWidth(display, element.y - textH / 2, textH);
    size_t fits = avail > 0 ? avail / charW : 0;
    fitChars = (fits >= 1 && glyphs.length() > fits) ? fits : 0;
    return glyphs;
}

// A value too long for its line scrolls through it one character per step,
// looping with a gap, rather than running off the panel.
static void renderDataValueElement(const FrameElement& element, DisplayDriver& display,
                                    const PrinterState* state, uint32_t scrollStep) {
    if (!state) {
        Serial.printf("[%s] No PrinterState for DataValue '%s'\n",
                      TAG, element.value.c_str());
        return;
    }

    size_t fitChars = 0;
    std::string glyphs = dataValueText(element, display, state, fitChars);
    if (fitChars > 0) {
        std::string loop = glyphs + SCROLL_GAP;
        size_t start = scrollStep % loop.length();
        std::string window;
        for (size_t i = 0; i < fitChars; i++) window += loop[(start + i) % loop.length()];
        glyphs = window;
    }
    const char* text = glyphs.c_str();
    size_t len = glyphs.length();

    int16_t textW = (int16_t)(len * 6 * element.size);
    int16_t textH = 8 * element.size;

    int16_t cx = element.x - textW / 2;
    int16_t cy = element.y - textH / 2;
    // Text wider than the panel wraps onto more lines: keep it in every band
    if (textW <= display.width() && !display.rowsVisible(cy, textH)) return;

    display.setTextColor(elementColor(element, state, display));
    display.setTextSize(element.size);
    display.setCursor(cx, cy);
    display.print(text);
}

bool frameScrolls(const Frame& frame, const DisplayDriver& display, const PrinterState* state) {
    if (!state) return false;
    for (const auto& element : frame.elements) {
        if (element.type != FrameElement::DataValue) continue;
        size_t fitChars = 0;
        dataValueText(element, display, state, fitChars);
        if (fitChars > 0) return true;
    }
    return false;
}

// 4x4 ordered dither for images on monochrome panels; the server and the web
// editor use the same table (SpriteImage.cs, ui/src/lib/sprite.ts)
static const uint8_t BAYER[4][4] = {
    {0, 8, 2, 10},
    {12, 4, 14, 6},
    {3, 11, 1, 9},
    {15, 7, 13, 5},
};

// The size a sprite or image element is drawn at: the one it was given, or its
// own size times the element's whole-number scale
static void drawnSize(const FrameElement& element, const Sprite& sprite, int16_t& w, int16_t& h) {
    if (element.width > 0 && element.height > 0) {
        w = element.width;
        h = element.height;
    } else {
        w = sprite.width * element.size;
        h = sprite.height * element.size;
    }
}

// The source row or column a destination one shows when `source` pixels are
// stretched over `drawn`: the nearest, measured from pixel centres. A whole
// multiple repeats each pixel evenly. The web editor maps the same way.
static inline int16_t sourceOf(int16_t d, int16_t source, int16_t drawn) {
    return (int16_t)(((int32_t)(2 * d + 1) * source) / (2 * (int32_t)drawn));
}

// An image sprite: 16-bit colour pixels, skipping the see-through ones, scaled
// to the element's size. A monochrome panel gets it dithered. Nothing is drawn
// until the image has been fetched; the frame redraws when it arrives.
static void renderImageSprite(const FrameElement& element, const Sprite& sprite, DisplayDriver& display) {
    int16_t w;
    int16_t h;
    drawnSize(element, sprite, w, h);
    if (!display.rowsVisible(element.y, h)) return;

    const uint8_t* data = imageStore().acquire(element.value, sprite.imageVersion, sprite.imageBytes);
    if (!data) return;

    size_t pixelBytes = (size_t)sprite.width * sprite.height * 2;
    size_t stride = (sprite.width + 7) / 8;
    const uint8_t* mask = sprite.imageBytes > pixelBytes ? data + pixelBytes : nullptr;
    bool color = display.isColor();

    for (int16_t dy = 0; dy < h; dy++) {
        int16_t y = element.y + dy;
        if (y < 0 || y >= display.height() || !display.rowsVisible(y, 1)) continue;
        int16_t py = sourceOf(dy, sprite.height, h);
        for (int16_t dx = 0; dx < w; dx++) {
            int16_t x = element.x + dx;
            if (x < 0 || x >= display.width()) continue;
            int16_t px = sourceOf(dx, sprite.width, w);
            if (mask && !(mask[py * stride + px / 8] & (0x80 >> (px % 8)))) continue;

            const uint8_t* p = data + ((size_t)py * sprite.width + px) * 2;
            uint16_t pixel = p[0] | (p[1] << 8);
            uint32_t r = (((pixel >> 11) & 0x1F) * 527 + 23) >> 6;
            uint32_t g = (((pixel >> 5) & 0x3F) * 259 + 33) >> 6;
            uint32_t b = ((pixel & 0x1F) * 527 + 23) >> 6;
            if (color) {
                display.drawPixel(x, y, (r << 16) | (g << 8) | b);
            } else {
                // Dithered by where it lands, so the pattern stays fine however the image is scaled
                uint32_t luminance = (r * 77 + g * 150 + b * 29) >> 8;
                if (luminance > (uint32_t)BAYER[dy & 3][dx & 3] * 16 + 8) display.drawPixel(x, y, 0xFFFFFF);
            }
        }
    }
    imageStore().release();
}

// A 1-bit sprite stretched to the element's size, a row at a time as runs
static void renderScaledSprite(const FrameElement& element, const Sprite& sprite, DisplayDriver& display,
                               uint32_t color) {
    int16_t w = element.width;
    int16_t h = element.height;
    if (!display.rowsVisible(element.y, h)) return;
    size_t stride = (sprite.width + 7) / 8;
    const uint8_t* data = sprite.rawData();

    for (int16_t dy = 0; dy < h; dy++) {
        int16_t y = element.y + dy;
        if (y < 0 || y >= display.height() || !display.rowsVisible(y, 1)) continue;
        const uint8_t* row = data + sourceOf(dy, sprite.height, h) * stride;
        int16_t runStart = 0;
        int16_t runLength = 0;
        for (int16_t dx = 0; dx < w; dx++) {
            int16_t px = sourceOf(dx, sprite.width, w);
            if (row[px / 8] & (0x80 >> (px % 8))) {
                if (runLength == 0) runStart = dx;
                runLength++;
            } else if (runLength > 0) {
                display.fillRect(element.x + runStart, y, runLength, 1, color);
                runLength = 0;
            }
        }
        if (runLength > 0) display.fillRect(element.x + runStart, y, runLength, 1, color);
    }
}

static void renderSpriteElement(const FrameElement& element, DisplayDriver& display,
                                 const std::map<String, Sprite>* sprites,
                                 const PrinterState* state) {
    if (!sprites) {
        Serial.printf("[%s] No sprite map available for '%s'\n",
                      TAG, element.value.c_str());
        return;
    }

    auto it = sprites->find(element.value);
    if (it == sprites->end()) {
        Serial.printf("[%s] Sprite '%s' not found\n",
                      TAG, element.value.c_str());
        return;
    }

    const Sprite& sprite = it->second;
    if (sprite.image) {
        renderImageSprite(element, sprite, display);
        return;
    }
    // A sprite whose bitmap didn't decode has nothing to draw, and drawing it
    // anyway dereferenced a null pointer
    if (sprite.byteSize() == 0) return;
    uint32_t color = elementColor(element, state, display);
    size_t stride = (sprite.width + 7) / 8;
    bool oneBit = sprite.byteSize() == stride * sprite.height;
    if (oneBit && element.width > 0 && element.height > 0) {
        renderScaledSprite(element, sprite, display, color);
        return;
    }
    if (!display.rowsVisible(element.y, sprite.height * element.size)) return;
    if (element.size > 1 && oneBit) {
        // 1-bit rows, MSB = leftmost pixel; each lit pixel becomes a size x size block
        const uint8_t* data = sprite.rawData();
        int16_t s = element.size;
        for (int16_t py = 0; py < sprite.height; py++) {
            for (int16_t px = 0; px < sprite.width; px++) {
                if (data[py * stride + px / 8] & (0x80 >> (px % 8)))
                    display.fillRect(element.x + px * s, element.y + py * s, s, s, color);
            }
        }
        return;
    }
    display.drawBitmap(element.x, element.y,
                       sprite.rawData(), sprite.byteSize(),
                       sprite.width, sprite.height,
                       color);
}

void renderFrame(const Frame& frame, DisplayDriver& display,
                 const std::map<String, Sprite>* sprites,
                 const PrinterState* state,
                 uint32_t scrollStep) {
    display.clear(frame.bg_color);

    for (const auto& element : frame.elements) {
        switch (element.type) {
            case FrameElement::Text:
                renderTextElement(element, display, state);
                break;

            case FrameElement::Sprite:
                renderSpriteElement(element, display, sprites, state);
                break;

            case FrameElement::DataValue:
                renderDataValueElement(element, display, state, scrollStep);
                break;

            case FrameElement::Bar:
                renderBarElement(element, display, state, elementColor(element, state, display));
                break;
        }
    }
}
