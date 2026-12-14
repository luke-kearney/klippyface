---
title: Firmware Architecture
type: reference
stable: true
---

# ESP32 Firmware Architecture

## FreeRTOS Task Layout

```
main.cpp: setup()
  ├── I2C/SPI init
  ├── NVS config load
  └── xTaskCreatePinnedToCore() × N

┌────────────────────────────────────────────────────────────────┐
│ CORE 0 (protocol / background)     CORE 1 (display / timing)   │
│                                    │                            │
│  wifiTask         (pri 8)          │  displayTask    (pri 10)   │
│  serverClientTask (pri 6)          │    ticks all engines       │
│  captivePortalTask(pri 5, idle)    │    renders all displays    │
│                                    │    and the status screen   │
│                                    │    ~30fps                  │
└────────────────────────────────────────────────────────────────┘
```

### Inter-Task Communication (FreeRTOS Queues)

```
serverClientTask ──→ [configQueue]  ──→ displayTask  (on-demand via WS refresh)
serverClientTask ──→ [cmdQueue]     ──→ displayTask  (triggers, display commands)
serverClientTask ──→ PrinterState (mutex) ←── displayTask renderer
serverClientTask ──→ NodeStatus (spinlock) ←── displayTask status screen
captivePortalTask ──→ (saves to NVS, reboots)
```

`configQueue` carries a heap `char*` of config JSON; `cmdQueue` carries a fixed-size `CmdMessage`. Printer values are a key → value map in `PrinterState`, guarded by a mutex because the server task writes it on core 0 while the renderer reads it on core 1.

## Render Optimization

`DisplayManager::tickAll()` skips redundant redraws by tracking the last rendered frame pointer per slot:

```
tick(now_ms) → const Frame*  (from AnimationEngine)
  └── if frame != slot.lastRenderedFrame:
        renderFrame(frame, driver, sprites, state)
        driver->show()
        slot.lastRenderedFrame = frame
```

This prevents flicker on static content (boot screen, idle frames) while still rendering immediately when the engine advances to a new frame.

### Priority Guidelines

| Priority | Task |
|----------|------|
| 10 | `displayTask` (highest — display timing is critical) |
| 8 | `wifiTask` (keep connection alive) |
| 6 | `serverClientTask` (server WS: printer state, commands, config fetch on demand) |
| 5 | `captivePortalTask` (idle, only active on first boot) |

## Display Driver Abstraction

All rendering code talks to a pure virtual interface. Swapping displays = changing one concrete class.

```cpp
// display/DisplayDriver.h
class DisplayDriver {
public:
    virtual ~DisplayDriver() = default;
    virtual bool init() = 0;
    virtual void powerSave(bool enable) = 0;
    virtual int16_t width() const = 0;
    virtual int16_t height() const = 0;
    virtual bool isColor() const = 0;
    virtual uint8_t bitDepth() const = 0;
    virtual void clear(uint32_t color = 0) = 0;
    virtual void drawPixel(int16_t x, int16_t y, uint32_t color) = 0;
    virtual void drawBitmap(int16_t x, int16_t y,
                            const uint8_t* data, size_t dataSize,
                            int16_t w, int16_t h,
                            uint32_t color) = 0;
    virtual void fillRect(int16_t x, int16_t y, int16_t w, int16_t h, uint32_t color) = 0;
    virtual void setCursor(int16_t x, int16_t y) = 0;
    virtual void setTextSize(uint8_t size) = 0;
    virtual void setTextColor(uint32_t color) = 0;
    virtual void print(const char* text) = 0;
    virtual void show() = 0;
};
```

**Color convention:** `uint32_t` is always RGB888 (8-8-8). Monochrome drivers map any non-zero → white (1), zero → black (0). Color drivers use the full value.

**Colour keys:** an element with a `colorKey` (config `color_key`, e.g. `spool.color`) is drawn in the colour that key's value reads (`PrinterState::color`), falling back to its `color` while there's none. On monochrome panels (`isColor()` false) the fixed colour is always used. `DisplayManager::dataValues` includes colour keys, so a colour change redraws the frame.

**`drawBitmap` auto-detect:** The `dataSize` parameter allows color drivers to distinguish between RGB565 sprites (`dataSize == w*h*2`) and 1-bit mask sprites (any other size). The renderer passes `sprite.byteSize()` from the source data.

### Driver Registry (Factory)

```cpp
DisplayDriver* createDriver(const char* type, const JsonObject& busConfig,
                            int16_t width, int16_t height, uint8_t rotation);
```

Adding a new display type = one class implementing `DisplayDriver` + one line in the factory.

**Bus config passthrough:** Drivers that need pin-level bus config (parallel, SPI) receive the raw `bus_config` JSON from the server database. The `DisplaySlotConfig::rawBusJson` field carries the full JSON blob, and `DisplayManager::applyConfig()` passes it directly to the factory, preserving all pins. If every display's driver type, size, rotation and bus config are unchanged from the running config, `applyConfig()` keeps the drivers and only swaps sprites and animation engines (no bus/panel re-init or flicker), keeping each display on the group it was showing. I2C drivers fall back to the struct-based `DisplayBusConfig` fields.

### Drivers

| Driver type | Class | Display | Bus | Color | Framebuffer |
|-------------|-------|---------|-----|-------|-------------|
| `sh1106` | `Sh1106Driver` | SH1106 128×64 | I2C | 1-bit mono | 1 KB (internal) |
| `hx8347` | `GfxDriver` | HX8347D 320×240 | 8-bit parallel | 16-bit RGB565 | Full canvas with PSRAM, else 10 bands of ~15 KB |
| `st7789` | `GfxDriver` | ST7789 / ST7789V2, any size (e.g. 240×240, 240×280) | SPI | 16-bit RGB565 | Full canvas w×h×2 (PSRAM if present), else bands |
| `gc9a01` | `GfxDriver` | GC9A01 240×240 round | SPI | 16-bit RGB565 | Full canvas 115 KB (PSRAM if present), else bands |

`ssd1306` and `ili9341` appear in the Web UI but have no firmware driver yet.

**`GfxDriver` (Arduino_GFX) notes:**
- Uses `moononournation/GFX Library for Arduino@1.3.5`: `Arduino_ESP32PAR8` + `Arduino_HX8347D`, or `Arduino_ESP32SPI` + `Arduino_ST7789` / `Arduino_GC9A01`. The driver owns and frees the bus, panel and canvas (the library frees none of them)
- Frames are drawn off-screen and pushed whole, so the panel never shows a cleared or half-drawn frame (drawing straight to the panel blanked it on every frame change). With PSRAM, or 48 KB of RAM to spare, that's one full-frame `Arduino_Canvas` flushed in `show()`. Otherwise the frame is rendered in equal horizontal **bands** of ~16 KB through one band-sized canvas: `DisplayManager` calls `beginBand(i)`, `renderFrame()` and `show()` once per band (`DisplayDriver::bandCount()`), drawing calls are offset to the band, and `Renderer` skips elements outside it (`rowsVisible()`). HX8347D on a classic ESP32: 10 bands of 240×32 (15 KB), ~51 ms per frame, dominated by the bus push. Direct drawing remains only as a fallback if even a band can't be allocated
- Bus config: SPI needs `sclk`, `mosi`, `dc`; `cs`, `rst`, `miso`, `bl` optional. `ips` (default on for SPI panels, off for HX8347D), `col_offset` / `row_offset` (e.g. `row_offset: 20` for 240×280 ST7789V2; `col_offset2` / `row_offset2` for the flipped rotations, default the same), `freq` (SPI Hz)
- Brightness: each display's `brightness` in the config is a percentage the server has already worked out (node × display). With a `bl` pin the backlight is dimmed by PWM (LEDC, 5 kHz, one channel per panel); without one the panel can't dim. `Sh1106Driver` maps it to the OLED's contrast, whose visible range is narrow. A change is applied without re-initialising the panel
- Width/height for SPI panels are the panel's native size at rotation 0; HX8347D uses the controller's native 240×320 and `rotation` picks the orientation
- `DisplayManager` skips its shared `SPI.begin()` for these panels: Arduino_GFX sets up its own SPI host and pins
- Color conversion: `rgb888to565()` static helper (`0xRRGGBB` → `uint16_t RGB565`)
- Backlight: optional `bl` pin, switched on at init and toggled by `powerSave()`

## Animation Engine

Per-display state machine. Each `AnimationEngine` owns:
- A trigger→group mapping
- A current group pointer
- A current set + frame index
- Tick timing state

```
tick(now_ms) → const Frame*
  ├── Advances frame once its duration elapses: frame duration_ms,
  │   else set frame_time (fallback for frames with none), else 1000ms
  ├── Handles loop_count (0=forever, 1=play-once, N=play-N)
  ├── A set that has played its loops hands over to the next set in the group (startNextSet);
  │   the last set rests on its final frame, and a set that loops forever never moves on
  └── Returns current frame (or null between loops)
```

## Renderer

Stateless free function: `renderFrame(Frame, DisplayDriver, PrinterState)`

1. Clear canvas to `Frame::bg_color`
2. For each `FrameElement`:
   - `text` → draw static string centred on (x, y) at GFX text size `size`
   - `sprite` → blit named bitmap with its top-left at (x, y); `size` > 1 draws each 1-bit pixel as a `size`×`size` block. With `w` and `h` set, the sprite or image is stretched to that size instead: each screen pixel takes its nearest source pixel (`sourceOf()`), 1-bit sprites as runs of `fillRect`
   - `datavalue` → resolve the data key via `PrinterState::resolve()` (`.temperature`/`.target` → `210°C`, `.temps` → that heater's temperature and target as `210/220°C`, `…progress` 0–1 → `42.0%`, a time in the element's `format` → `11h 32m` / `14:35` (`formatDuration`, `formatTimeOfDay`, mirrored in `ui/src/lib/timeFormat.ts`), unknown → `--`), draw it centred on (x, y) at text size `size`
   - `bar` → `renderBarElement()` (`Bar.cpp`): the key's 0–1 value as a filled straight bar or arc centred on (x, y), with an optional track (an outline on monochrome panels) and segments. Whole-number maths throughout (a sine table, no `atan2`), so the editor's `lib/bar.ts` draws the same pixels; drawn a row at a time as runs of `fillRect`, skipping rows outside the current band. The frame redraws when the bar's value changes by a thousandth

Text goes through `toFontText()` (`FontText.cpp`) first: the 5×7 font has one glyph per byte in the CP437 layout (`cp437(true)` on the SH1106 so Adafruit GFX matches Arduino_GFX), so UTF-8 is converted to glyphs — ASCII as is, characters the font has (`°`, `±`, `µ`, `²`, arrows, common accented letters) to their glyph, anything else to `?`.

## Sprite Format

### Monochrome (1-bit, for OLEDs)

- Raw bytes, MSB-first, row-major
- Each row = `ceil(width / 8)` bytes
- Pixel (x,y) is at row `y`, byte `floor(x/8)`, bit `7 - (x % 8)`
- Encoded as base64 in JSON
- 64×64 sprite = 512 bytes → ~700 chars base64
- 16×16 sprite = 32 bytes → ~44 chars base64

### Color (16-bit, for future TFTs)

- Raw bytes, RGB565 format, row-major
- Each pixel = 2 bytes (5R + 6G + 5B)
- Encoded as base64 in JSON
- 240×240 sprite = 115 KB

### Web UI Conversion

The pixel editor in the web UI draws on a `<canvas>` (in native color), converts to native bit depth on save, and previews as the target display would render it.

## Memory Budget (Single Display, 128×64)

| Component | Flash | RAM |
|-----------|-------|-----|
| WiFi stack + FreeRTOS | ~200 KB | ~30 KB |
| Arduino core | ~50 KB | ~10 KB |
| ArduinoJson | ~20 KB | ~4 KB (heap) |
| WebSocket client | ~30 KB | ~6 KB |
| Adafruit_SH110X + GFX | ~15 KB | ~2 KB |
| Display engine (structs) | ~20 KB | ~4 KB (PROGMEM) |
| AnimationEngine + Renderer | ~15 KB | ~1 KB |
| Config JSON (parsed) | - | ~8 KB (heap) |
| Sprites (10 × 32×32) | ~5 KB (PROGMEM) | ~2 KB (decoded) |
| OLED framebuffer | - | 1 KB |
| **Total (approx)** | **~355 KB** | **~68 KB** |

ESP32 has 4 MB flash and ~320 KB usable RAM.

## Improv Wi-Fi (ImprovSerial)

`src/wifi/ImprovSerial.h/.cpp` speaks [Improv Wi-Fi over serial](https://www.improv-wifi.com/serial/) so the browser flasher (ESP Web Tools, `flasher/`) can set WiFi over USB straight after installing. `improvTask` (core 0, priority 2, started in `setup()` before the provisioning check) runs on every boot, provisioned or not, and polls `Serial` every 20 ms. Bytes that aren't an Improv packet are dropped, so ordinary logging carries on around it; outgoing packets are written in a single `Serial.write` (plus a newline) so another task's log line can't land inside one.

- **Current state:** `ready` (0x02), or `provisioned` (0x04) with an empty result once provisioned and on WiFi
- **Device info:** `Klippyface`, the firmware version, `ESP32` / `ESP32-S3`, and the display name (or `Klippyface-<last 6 MAC hex>`)
- **Scan:** up to 20 networks (deduplicated, no hidden ones) as `[ssid, rssi, YES|NO]`, then an empty result. If the setup portal is mid-scan it waits for that scan instead
- **WiFi settings:** `provisioning`, then a test connect (15 s). Success saves the credentials, marks the node provisioned, replies `provisioned` and reboots after 1.5 s into the normal boot path. The server address isn't touched: blank on a fresh board, so it discovers the server. Failure replies error 0x03 (unable to connect) and goes back to `ready`, reconnecting to the old WiFi if there was one, or just keeping the setup access point up

## Setup Portal

A node with no saved settings starts the `Klippyface-Setup` access point (open) and serves the setup page (`setup_html.h`) at `http://192.168.4.1`; DNS answers every name with that address and unknown paths redirect to `/`, so phones open it as a captive portal. The page asks for the WiFi network, the Klippyface server's address and port (optional: blank means find it over mDNS), and an optional display name, then saves to NVS and reboots. Holding BOOT for 3 s clears the settings; an unused portal reboots after 30 minutes.

The portal runs in AP+STA mode from the start, because scanning needs station mode and switching it on mid-scan dropped phones off the access point. A scan starts with the portal; `GET /scan` returns the last results (`{ scanning, networks: [{ ssid, rssi, secure }] }`, one entry per name, strongest first) and `/scan?refresh=1` starts a new one. The page polls while `scanning` is true.

## Status Screen

Until the server's config arrives a node has no faces, so the firmware draws its own screen saying what it's doing and, when it's stuck, why.

**Built-in panel.** `Board.h` gives each Waveshare build its panel (`BOARD_DISPLAY_DRIVER`, size and bus pins, the same values as the board's preset in `server/Data/BoardPresets.cs`). `DisplayManager::buildBootDisplay()` creates a driver from it at boot, before WiFi, in setup mode too: `displayTask` now starts before the provisioning check. `esp32dev` has no built-in panel and stays dark until its config. The first config replaces the boot driver with the configured one (one blink); a config with no displays keeps it. The panel's configured rotation is saved to NVS (`boot_rot`) so the next boot's status screen is the right way round.

**What it says.** `NodeStatus` (`src/display/NodeStatus.h`) holds a stage and two short detail strings behind a spinlock. `publishStatus()` in `serverClientTask` works the stage out on every pass; the setup path and Improv set it directly. `renderStatus()` (`StatusScreen.cpp`) draws a title, up to three centred lines, three "working" dots and a footer with the firmware version and the last six MAC digits. Lines that don't fit (the chord of a round panel at that row) drop to the small font, then are cut. It scales from 128×64 to 240×280.

| Stage | Shown | When |
|-------|-------|------|
| `Setup` | Join WiFi `Klippyface-Setup`, then 192.168.4.1 | Not provisioned |
| `WifiConnecting` | Network name, and why the last try failed | WiFi down |
| `FindingServer` | Looking for the server; IP and signal | No saved address, mDNS has no answer yet |
| `ServerConnecting` / `ServerOffline` | Server address; IP and signal | Socket down; `ServerOffline` after 10 s |
| `ServerStopped` | Server stopped (screens off) | After `server_shutdown`, until the server is heard from again |
| `Pending` | Accept me on the Nodes page; MAC | Server sent `node_status: pending` |
| `LoadingConfig` | Loading faces | Connected, no config yet. After 15 s adds a hint to check the Nodes page (a server older than 0.10.0 doesn't send `node_status`) |
| `NoDisplays` | Add a display on the Nodes page | Config has no usable display |
| `Online` | (faces) | Config applied and connected |

WiFi failure text comes from the disconnect reason code (`WifiManager::failureText()`): network not found, wrong password, router didn't reply, router refused, signal lost, or "No IP from router" when it joined but got no address for 8 s. The code is also in the serial log: `[WIFI] Disconnected (reason 201: Network not found)`.

**When it shows.** Always while there is no config. With a config, once the node has been offline (any stage but `Online`) for 30 s, so a server restart doesn't flash it. A display with a group mapped to `wifi:disconnected` or `server:disconnected` shows that face instead when that is what's wrong. `ServerStopped` skips the wait and turns every display off at once.

**Timers.** The status screen dims to 10 % after 5 minutes and turns off after 15, on its own timers rather than the node's sleep settings (there may be no config to read them from). A touch or a short press of BOOT brings it back at full brightness and restarts them; getting back online wakes the screens and shows faces. If the screens were already asleep when the status screen took over, it starts dimmed or off to match. The `wifi:` and `server:disconnected` triggers no longer wake sleeping screens.

`DisplayManager::applyPower()` is the one place that writes backlight and panel power: per display, from the status timers if it shows the status screen, else from the sleep settings.

## Connection State Machine

Priority-based state monitoring in `serverClientTask` (`main.cpp`):

```
WiFi off                      → WIFI_OFFLINE       → send "wifi:disconnected"
WiFi on, server down          → SERVER_OFFLINE     → send "server:disconnected"
server up, Moonraker down     → MOONRAKER_OFFLINE  → send "moonraker:disconnected"
everything up                 → ONLINE             → (normal flow, no trigger)
```

"Moonraker down" is what the server reports in `moonraker_status`: Moonraker unreachable or Klipper not ready.

## Companion Server WebSocket (ServerClient)

The `ServerClient` class (in `src/comms/ServerClient.h/.cpp`) maintains a persistent WebSocket
to the companion server, replacing the old 5-minute HTTP polling:

- **Connect:** `ws://{host}:{port}/api/ws/node/{mac}`
- **On connect:** sends `hello` with identity and `config_version`
- **Heartbeat:** every 30s, carries `heap_free`, `heap_total`, `psram_free` and `psram_total` (PSRAM boards only), `config_error` while the last config couldn't be loaded (`ConfigHealth`, set where a fetch or parse fails and cleared when a config applies; a change sends a heartbeat at once), `uptime_s`, `rssi`, `display_count`, and `chip_temp_c`: °C on the ESP32-S3, `null` ("not supported") on the classic ESP32, whose `temperatureRead()` returns a fixed value on most chips. The first read is logged: `[SRVCLIENT] Chip temperature: …`
- **Chip temperature:** `ServerClient` reads it every 30 s, online or not, and hands it to `PrinterState`, which shows it as the `node.chip.temperature` key. Like `moonraker.connected` it's held apart from the relayed values, so a full `state` doesn't clear it, and it only bumps the redraw version when the whole degree changes
- **Pending and shutdown:** `node_status { status: "pending" }` and `server_shutdown` set flags the status screen reads (`isPending()`, `serverStopped()`); any later message from the server clears the shutdown flag
- **Commands:** handles `refresh_config` (fetches config on-demand), `config_status` (version check). Both only set a pending flag; `tick()` runs one fetch for any number of requests, outside the WS callback. The fetched JSON is queued for `displayTask` as a heap `char*` (newest wins: an older queued config is evicted and freed) and parsed in place (ArduinoJson zero-copy).
- **Printer state:** `state` messages go into `PrinterState` (`full: true` replaces everything). A change of `klippyface.state` (the state the server works out: idle, busy, heating, printing, paused, complete, cancelled, error) fires `state:<value>`; a full snapshot fires it again, because the node re-announces after applying a config and its new engines need the current state.
- **Unmapped states:** a `state:*` trigger with no group on a display switches it to its default group (`AnimationEngine::onTrigger`), so e.g. the printing face doesn't stay up after a cancel.
- **Moonraker status:** `moonraker_status { connected }` feeds the connection monitor and the `moonraker.connected` data key.
- **Display commands:** `display_cmd { group, set?, loop? }` → `DisplayManager::directCommand()`. The server parses `RESPOND` lines and picks the node; the firmware no longer reads console output.
- **Reconnect:** auto-reconnect at 5s interval (WebSockets library manages this)
- **Config fetch:** uses the host/port/TLS the socket is on, not the saved address, so it follows a discovered server

## Server Discovery (ServerDiscovery)

**Running out while loading a config.** A config that doesn't fit leaves the node on the one it has (`ConfigHealth` reports why). `ConfigDeserializer` throws `std::bad_alloc` when it runs short and the display task catches it around both the parse and `applyConfig()`. Two things make that reliable: every `String` in the deserializer is copied through `copyText()`, since an Arduino `String` that can't allocate is silently left with a null buffer; and `MemoryReserve` keeps 2 KB back, given up by a `new_handler` just before the throw. The Arduino core has no emergency pool for exceptions (`CONFIG_CXX_EXCEPTIONS_EMG_POOL_SIZE=0`), so with the heap truly empty the throw itself failed and the node aborted. The reserve is taken again before and after each load.

`src/comms/ImageStore.h/.cpp` holds image sprites. They aren't in the config: the renderer asks for one with `acquire()` when a face draws it, and gets nothing the first time. `imageTask` (core 0, priority 4) fetches it from `/api/sprites/<id>/raw` into memory, PSRAM when the board has it, and bumps a generation counter that makes the display task redraw. Images may take half the spare PSRAM up to 1 MB, or 40 KB on a board without any; when a new one doesn't fit, the one drawn longest ago goes, never one drawn in the last 3 s. A failed fetch is retried after 15 s while a face still wants it. On a board without PSRAM, images share the chip's own RAM with config reloads, and on a classic ESP32 a 28 KB image held through a reload made a 23 KB config fail to load nearly every time. So before each config fetch `makeWayForConfig()` drops every image and holds off new fetches until the display task has applied the config (or failed to), with a 20 s timeout in case it never does; faces then fetch their images again. An image is also not kept if it would leave less than 64 KB free for WiFi, TLS and the rest. On a board with PSRAM none of this applies. The store is locked from `acquire()` to `release()`, so an image can't be dropped mid-draw. `Renderer.cpp` draws pixel by pixel through the driver, skipping see-through pixels and honouring the element's size; a monochrome panel gets a 4×4 ordered dither of the brightness, the same table the server and the web editor use.

`src/comms/ServerDiscovery.h/.cpp` finds the server over mDNS (`_klippyface._tcp`, see the API reference's Discovery section) with the core's `ESPmDNS`; the node announces itself as `klippyface-<last 6 MAC hex>.local`. A lookup blocks for up to ~3 s and takes the first answer with an IPv4 address, reading `tls` from TXT. `serverClientTask` uses it in two places:

- **No saved address** (left blank in the setup portal): look every 5 s until a server answers, then connect.
- **Server unreachable for 30 s:** look again at most every 30 s and `ServerClient::retarget()` to the answer if it differs, which covers a server whose IP changed. A saved address that works is never overridden.

The discovered address is never saved; it's looked up again on each boot.

No connection groups exist by default: map the `wifi:`/`server:`/`moonraker:disconnected` triggers to a group on a display to show one. The screens sleep after the node's `sleep_after_s` (from its config; default 300, 0 = never) without a trigger or command, but never while `klippyface.active` is true (printing, paused, heating, busy, error) and the server and Moonraker are reachable; the countdown starts when the printer goes to rest. `sleep_mode` decides what sleeping means: `off` powers the panels and backlights off; `dim` drops each display to `sleep_brightness` (never above its normal brightness), keeps drawing, and fires the node-side trigger `screen:sleep`, so a display with a group mapped to it shows that (the starter packs map their sleepy face) and the others keep their face. Waking restores the brightness and shows the current printer state's face.

A trigger, a command, the printer becoming active, a short press of BOOT, or a touch wakes the screens; the last two also restart the countdown while awake. Touch wake only watches the touch chip's interrupt pin (`TOUCH_INT_PIN` in `Board.h`, with `TOUCH_RST_PIN` pulsed at boot) from `gpioMonitorTask`; nothing is read over I2C, so it needs no bus. Set for the Touch 1.28 (CST816S, INT 5, RST 13); the 1.69's pins aren't confirmed, so it is off there (#61).
