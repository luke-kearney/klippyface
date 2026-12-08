#ifndef KLIPPYFACE_BOARD_H
#define KLIPPYFACE_BOARD_H

#include <stdint.h>

// Per-board constants, selected by the build env (platformio.ini). Pins here are
// only fallbacks: a display's bus config from the server always wins.

#if defined(KLIPPYFACE_BOARD_WS_LCD169)
// Waveshare ESP32-S3-Touch-LCD-1.69: LCD on SPI, touch/IMU/RTC on I2C
static const char* const BOARD_NAME = "esp32s3-ws-lcd169";
static const int8_t DEFAULT_I2C_SDA = 11;
static const int8_t DEFAULT_I2C_SCL = 10;
static const int8_t DEFAULT_SPI_MOSI = 7;
static const int8_t DEFAULT_SPI_MISO = -1;
static const int8_t DEFAULT_SPI_SCLK = 6;
// SYS_EN: must be held high or the board powers off on battery once PWR is released
static const int8_t POWER_HOLD_PIN = 41;
// Touch pins not confirmed for this board yet, so touch does nothing (#61)
static const int8_t TOUCH_INT_PIN = -1;
static const int8_t TOUCH_RST_PIN = -1;

#elif defined(KLIPPYFACE_BOARD_WS_LCD128)
// Waveshare ESP32-S3-LCD-1.28: LCD on SPI, IMU on I2C
static const char* const BOARD_NAME = "esp32s3-ws-lcd128";
static const int8_t DEFAULT_I2C_SDA = 6;
static const int8_t DEFAULT_I2C_SCL = 7;
static const int8_t DEFAULT_SPI_MOSI = 11;
static const int8_t DEFAULT_SPI_MISO = -1;
static const int8_t DEFAULT_SPI_SCLK = 10;
static const int8_t POWER_HOLD_PIN = -1;
static const int8_t TOUCH_INT_PIN = -1;
static const int8_t TOUCH_RST_PIN = -1;

#elif defined(KLIPPYFACE_BOARD_WS_TOUCH_LCD128)
// Waveshare ESP32-S3-Touch-LCD-1.28: LCD on SPI, touch/IMU on I2C. Same bus
// pins as the LCD-1.28; its panel reset and backlight differ (RST 14, BL 2
// against RST 12, BL 40), which is why it reports its own board name
static const char* const BOARD_NAME = "esp32s3-ws-touch-lcd128";
static const int8_t DEFAULT_I2C_SDA = 6;
static const int8_t DEFAULT_I2C_SCL = 7;
static const int8_t DEFAULT_SPI_MOSI = 11;
static const int8_t DEFAULT_SPI_MISO = -1;
static const int8_t DEFAULT_SPI_SCLK = 10;
static const int8_t POWER_HOLD_PIN = -1;
// CST816S touch chip: INT pulses low on a touch. Only used to wake the screens
static const int8_t TOUCH_INT_PIN = 5;
static const int8_t TOUCH_RST_PIN = 13;

#elif defined(KLIPPYFACE_BOARD_ESP32C3)
// Generic ESP32-C3 board (SuperMini, DevKitM-1...): SPI on the C3's default
// FSPI pins, I2C on 8/9 is avoided because GPIO9 is the BOOT button
static const char* const BOARD_NAME = "esp32c3";
static const int8_t DEFAULT_I2C_SDA = 5;
static const int8_t DEFAULT_I2C_SCL = 6;
static const int8_t DEFAULT_SPI_MOSI = 7;
static const int8_t DEFAULT_SPI_MISO = 2;
static const int8_t DEFAULT_SPI_SCLK = 4;
static const int8_t POWER_HOLD_PIN = -1;
static const int8_t TOUCH_INT_PIN = -1;
static const int8_t TOUCH_RST_PIN = -1;

#else
// Classic ESP32 dev board (VSPI and the Arduino default I2C pins)
static const char* const BOARD_NAME = "esp32dev";
static const int8_t DEFAULT_I2C_SDA = 21;
static const int8_t DEFAULT_I2C_SCL = 22;
static const int8_t DEFAULT_SPI_MOSI = 23;
static const int8_t DEFAULT_SPI_MISO = 19;
static const int8_t DEFAULT_SPI_SCLK = 18;
static const int8_t POWER_HOLD_PIN = -1;
static const int8_t TOUCH_INT_PIN = -1;
static const int8_t TOUCH_RST_PIN = -1;
#endif

// BOOT button (factory reset on 3 s hold): GPIO9 on the ESP32-C3, GPIO0 elsewhere
#if CONFIG_IDF_TARGET_ESP32C3
static const int8_t BOOT_BUTTON_PIN = 9;
#else
static const int8_t BOOT_BUTTON_PIN = 0;
#endif

#endif
