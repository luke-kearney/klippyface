#ifndef KLIPPYFACE_DISPLAY_DRIVER_H
#define KLIPPYFACE_DISPLAY_DRIVER_H

#include <Arduino.h>
#include <stdint.h>

class DisplayDriver {
public:
    virtual ~DisplayDriver() = default;

    // -- Lifecycle --------------------------------------------------------
    virtual bool init() = 0;
    virtual void powerSave(bool enable) = 0;
    // 0-100 %. Drivers that can't dim (no backlight pin) keep the default.
    virtual void setBrightness(uint8_t percent) { (void)percent; }

    // -- Info -------------------------------------------------------------
    virtual int16_t  width() const = 0;
    virtual int16_t  height() const = 0;
    virtual bool     isColor() const = 0;
    // A circular panel: only the inscribed circle of width() x height() is visible
    virtual bool     isRound() const { return false; }
    virtual uint8_t  bitDepth() const = 0;

    // -- Drawing ----------------------------------------------------------
    virtual void clear(uint32_t color = 0) = 0;
    virtual void drawPixel(int16_t x, int16_t y, uint32_t color) = 0;
    virtual void drawBitmap(int16_t x, int16_t y,
                            const uint8_t* data, size_t dataSize,
                            int16_t w, int16_t h,
                            uint32_t color) = 0;
    virtual void fillRect(int16_t x, int16_t y,
                          int16_t w, int16_t h,
                          uint32_t color) = 0;

    // -- Text -------------------------------------------------------------
    virtual void setCursor(int16_t x, int16_t y) = 0;
    virtual void setTextSize(uint8_t size) = 0;
    virtual void setTextColor(uint32_t color) = 0;
    virtual void print(const char* text) = 0;

    // -- Frame buffer -----------------------------------------------------
    virtual void show() = 0;

    // -- Banded rendering -------------------------------------------------
    // Drivers without room for a full frame buffer render a frame as
    // horizontal bands: the caller draws the whole frame once per band
    // (beginBand(i), draw, show()) and only the band's rows are kept. Drawing
    // uses panel coordinates throughout. Single-pass drivers keep the defaults.
    virtual uint8_t bandCount() const { return 1; }
    virtual void beginBand(uint8_t index) { (void)index; }
    // Whether rows [y, y + h) fall in the current band, so callers can skip
    // work that would be clipped anyway.
    virtual bool rowsVisible(int16_t y, int16_t h) const { (void)y; (void)h; return true; }
};

#endif
