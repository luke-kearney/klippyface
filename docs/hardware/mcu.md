# Supported MCUs / Dev Boards

| Board | Build env | Chip | Flash | PSRAM | Status | Details |
|-------|-----------|------|-------|-------|--------|---------|
| ESP32 DevKit V1 | `esp32dev` | ESP-WROOM-32 | 4 MB | None | ✅ Verified | [esp-wroom-32.md](mcu/esp-wroom-32.md) |
| Waveshare ESP32-S3-Touch-LCD-1.69 | `esp32s3-ws-lcd169` | ESP32-S3R8 | 16 MB | 8 MB octal | ✅ Verified (community, #21) | ST7789V2 240×280 (DC 4, CS 5, CLK 6, MOSI 7, RST 8, BL 15); native USB serial (`/dev/ttyACM*`); GPIO41 held high at boot to keep battery power on |
| Waveshare ESP32-S3-Touch-LCD-1.28 | `esp32s3-ws-touch-lcd128` | ESP32-S3R2 | 16 MB | 2 MB quad | ✅ Verified (#29) | GC9A01A 240×240 round (DC 8, CS 9, CLK 10, MOSI 11, RST 14, BL 2); CH343P USB-UART (`/dev/ttyACM*` or `/dev/ttyUSB*`, depending on the driver); CST816S touch on I2C (SDA 6, SCL 7), not used yet |
| Waveshare ESP32-S3-LCD-1.28 | `esp32s3-ws-lcd128` | ESP32-S3R2 | 16 MB | 2 MB quad | 🟨 Expected to work, not yet confirmed on hardware: same driver and chip as the Touch board, only RST and BL differ (#29) | GC9A01A 240×240 round (DC 8, CS 9, CLK 10, MOSI 11, RST 12, BL 40); CH343P USB-UART (`/dev/ttyACM*` or `/dev/ttyUSB*`, depending on the driver) |

PSRAM type and USB serial mode are fixed at build time, so each board has its own env. The two round 1.28" boards differ only in the panel's reset and backlight pins; they still get an env each, so a node reports which one it is and the server fills in the right pins. A black screen on a round board that is otherwise online usually means the other variant's pins: pick the other board preset in the display dialog. Per-board fallback pins and quirks live in `src/config/Board.h`. Their panels use the `st7789` and `gc9a01` drivers (#21, #29); see [display.md](display.md).
