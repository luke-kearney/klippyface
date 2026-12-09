<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/banner-dark.png">
    <img src="docs/assets/banner-light.png" alt="Klippyface - give your 3D printer a face" width="100%">
  </picture>
</p>

Klippyface gives your Klipper 3D printer a face. Small ESP32 displays show animated expressions that follow what the printer is doing (idle, heating, printing, paused, done), with live temperatures, progress and loaded filament. Everything is drawn and configured in a web UI, and displays pick up changes as you make them.

> ⚠️ **Work in progress.** Klippyface is young and still changing, so expect rough edges. Issues, ideas and hardware reports are welcome.

**New here? Follow [Getting Started](docs/getting-started.md):** server, printer, flashing a display and accepting it, in five steps with no compiling.

## A look at the web UI

| | |
|---|---|
| [![A node's page: displays, brightness, sleep and which face each printer state shows](docs/assets/screenshots/node.jpg)](docs/assets/screenshots/node.jpg) | [![The face editor: place sprites, text and live printer values on a frame](docs/assets/screenshots/editor.jpg)](docs/assets/screenshots/editor.jpg) |
| **Displays:** choose the face for each printer state, set brightness, rotation and sleep | **Face editor:** place sprites, text and live printer values, frame by frame |
| [![The library of faces, with the starter faces for every printer state](docs/assets/screenshots/groups.jpg)](docs/assets/screenshots/groups.jpg) | [![The pixel editor for sprites](docs/assets/screenshots/sprite-editor.jpg)](docs/assets/screenshots/sprite-editor.jpg) |
| **Library:** starter faces for every printer state, ready to use or change | **Sprite editor:** draw your own pixel art, or import an image |

## What it does

- **Faces that follow the printer.** Each display shows a different animation for idle, heating, printing, paused, complete, cancelled, busy and error. Starter faces are included for every supported screen size
- **Live printer data** on any face: nozzle and bed temperatures, progress, print state, and more from Moonraker
- **Filament from Spoolman:** the loaded spool's name, material, vendor and weight left, with elements tinted in the filament's colour, and how much the current print has used
- **Draw your own:** a pixel sprite editor and a frame-by-frame face editor, with previews that match the device
- **Several displays:** any number of boards, and more than one screen per board, each with its own faces
- **Brightness, rotation and sleep** per display: screens dim or switch off when the printer rests, and wake on activity, a button press or a touch
- **Klipper macros:** `DISPLAY_FACE GROUP=celebration` switches a face from G-code ([macro reference](docs/reference/gcode-macros.md))
- **No compiling:** flash from the browser with the [Klippyface Flasher](https://luke-kearney.github.io/klippyface/); displays find the server on their own

## Supported hardware

| Board | Screen | Status |
|-------|--------|--------|
| Waveshare ESP32-S3-Touch-LCD-1.28 | Round 240×240 colour | ✅ Verified |
| Waveshare ESP32-S3-Touch-LCD-1.69 | 240×280 colour | ✅ Verified by a user |
| Classic ESP32 DevKit + SH1106 | 128×64 OLED (I²C) | ✅ Verified |
| Classic ESP32 DevKit + HX8347D shield | 320×240 colour (parallel) | ✅ Verified |
| Waveshare ESP32-S3-LCD-1.28 (no touch) | Round 240×240 colour | 🟨 Expected to work, not yet confirmed |

Pinouts, wiring and known quirks are in [`docs/hardware/`](docs/hardware/). Tested something that isn't listed? Open an issue or PR with your wiring.

## Installing a Release

For the full walkthrough, including flashing and setting up displays, see [Getting Started](docs/getting-started.md). The short version for the server:

Download the server and firmware for your device from [GitHub Releases](https://github.com/luke-kearney/klippyface/releases). The server builds are self-contained: no .NET install needed. The server listens on port 5000, and nodes on your network connect to it there.

The server can be started from any folder; it keeps its database (`klippyface.db`) next to its own files unless `KLIPPYFACE_DATA_DIR` is set. Nodes find it on their own over mDNS when their server address is left blank in the setup page.

### Docker (Linux x64 / arm64)

Download `docker-compose.yml` from the release into an empty folder, then in that folder:

```bash
docker compose up -d
# → http://<this machine>:5000
docker compose pull && docker compose up -d   # upgrade later
```

It uses host networking so nodes can discover the server. On Docker Desktop (Mac/Windows) see the comments in the file: discovery doesn't work there, so nodes need the server address typed in.

### Linux (x64 / arm64)

```bash
tar -xzf klippyface-server-<version>-linux-x64.tar.gz
cd klippyface-server-<version>-linux-x64
./Klippyface.Server
# → http://localhost:5000
```

### Windows (x64)

1. Unzip `klippyface-server-<version>-win-x64.zip` and open the `klippyface-server-<version>-win-x64` folder
2. Run `Klippyface.Server.exe` (double-clicking it from the folder starts it in the right place). The executable is unsigned, so SmartScreen may warn: choose **More info → Run anyway**
3. When Windows Firewall asks, allow access on **private networks**. Nodes can't connect until it's allowed
4. Open http://localhost:5000

Closing the console window stops the server.

## How it works

```
┌────────────────┐   WebSocket   ┌──────────────────────┐   WebSocket    ┌──────────────────┐
│   Moonraker    │ ←────────────→│  Companion server    │ ←─────────────→│  ESP32 display   │
│  (Klipper API) │               │  (.NET 10 + SQLite)  │  state, config │  (one or more)   │
└────────────────┘               └──────────┬───────────┘                └──────────────────┘
                                      ┌─────┴──────┐
                                      │   Web UI   │
                                      └────────────┘
```

The companion server holds the one connection to Moonraker and keeps the library of faces. Each display connects to the server, receives its faces, and is then sent only the printer values those faces show. Displays never talk to Moonraker, so they need nothing but WiFi and the server, which they find over mDNS.

## Status

Working today: everything under [What it does](#what-it-does). Still partial or untested:

- **Multi-tool printers:** tool and per-tool filament values exist but have only run against a simulated printer ([#22](https://github.com/luke-kearney/klippyface/issues/22), [#23](https://github.com/luke-kearney/klippyface/issues/23))
- **Presets** (night mode, schedules) can be edited but aren't applied to displays yet ([#2](https://github.com/luke-kearney/klippyface/issues/2))
- **A display forgets its faces when it restarts:** it shows its status screen until the server answers, and a DevKit's screen stays dark until then ([#26](https://github.com/luke-kearney/klippyface/issues/26))
- **Progress bars and richer temperature elements** are planned ([#3](https://github.com/luke-kearney/klippyface/issues/3), [#4](https://github.com/luke-kearney/klippyface/issues/4))

Each [release](https://github.com/luke-kearney/klippyface/releases)'s notes say what was and wasn't tested on hardware. Upcoming work is in [GitHub Issues](https://github.com/luke-kearney/klippyface/issues).

## Documentation

| | |
|---|---|
| [Getting Started](docs/getting-started.md) | Install, flash and accept a display; troubleshooting |
| [Hardware](docs/hardware/) | Supported boards and screens, pinouts, wiring |
| [API and data keys](docs/reference/api.md) | REST API, the values a face can show, printer states |
| [G-code macros](docs/reference/gcode-macros.md) | Controlling displays from Klipper |
| [Architecture](docs/architecture/overview.md) | How the firmware, server and web UI fit together |
| [Design decisions](docs/decisions/index.md) | Why things are the way they are |

## Development

Firmware is PlatformIO (Arduino + FreeRTOS), the server is .NET 10 with SQLite, and the web UI is React + TypeScript + Vite.

```bash
cd server && dotnet run                # server + built web UI → http://localhost:5000
cd ui && npm install && npm run dev    # web UI with hot reload → http://localhost:5173
pio run -e esp32dev -t upload          # build and flash firmware (see platformio.ini for board envs)
```

No printer to hand? The repo includes a [fake Moonraker](tools/FakeMoonraker/README.md). Build steps, conventions and the review checklist are in [`CONTRIBUTING.md`](CONTRIBUTING.md).

## Supporting the project

Klippyface is built in spare time. If it's useful to you, you can support it through [GitHub Sponsors](https://github.com/sponsors/luke-kearney). Testing on hardware I don't have (multi-toolhead printers, the non-touch round 1.28" board) and reporting back in [Discussions](https://github.com/luke-kearney/klippyface/discussions) helps just as much.

## License

MIT — see [LICENSE](LICENSE)
