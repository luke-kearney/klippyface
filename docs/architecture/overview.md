---
title: System Architecture Overview
type: reference
stable: true
---

# Klippyface — System Architecture Overview

> Multi-node ESP32 display system driven by Moonraker/Klipper printer data.
> Firmware: PlatformIO + Arduino core + FreeRTOS (C++)
> Server: .NET 10 + SQLite (minimal API)
> Web UI: React + TypeScript + Vite

## System Diagram

```
┌───────────────────────────────────────────────────────────────────────┐
│                    Companion Server (.NET 10 + SQLite)                │
│                                                                       │
│  ┌──────────────────────┐   ┌──────────────────────────────────────┐  │
│  │     NODE REGISTRY    │   │         LIBRARY (shared assets)      │  │
│  │  printer_face        │   │  ┌──────┐  ┌─────┐  ┌──────────┐     │  │
│  │  desk_panel          │   │  │Groups│ →│ Sets│ →│ Frames   │     │  │
│  │  bedroom_display     │   │  └──────┘  └─────┘  └──────────┘     │  │
│  │  workshop_monitor    │   │  ┌───────────────────────────────┐   │  │
│  └──────────────────────┘   │  │          Sprites              │   │  │
│  ┌──────────────────────┐   │  └───────────────────────────────┘   │  │
│  │      PRESETS         │   └──────────────────────────────────────┘  │
│  │  night_mode          │                                             │
│  │  screensaver         │                                             │
│  └──────────────────────┘                                             │
└──────────────────────────────────┬────────────────────────────────────┘
                                   │ API
       ┌───────────────────────────┼─────────────────────────────┐
       │ per-node config fetch     │ per-node config fetch       │
       ▼                           ▼                             ▼
┌────────────────┐          ┌───────────────┐           ┌───────────────┐
│  Node:         │          │  Node:        │           │  Node:        │
│  printer_face  │          │  desk_panel   │           │  bedroom      │
│  ESP32 #1      │          │  ESP32 #2     │           │  ESP32 #3     │
│                │          │               │           │               │
│  ┌──────────┐  │          │  ┌──────────┐ │           │  ┌──────────┐ │
│  │ SH1106   │  │          │  │ ST7789   │ │           │  │ SH1106   │ │
│  │ 128×64   │  │          │  │ 240×240  │ │           │  │ 128×64   │ │
│  │ I2C 0x3C │  │          │  │ SPI      │ │           │  │ I2C 0x3C │ │
│  └──────────┘  │          │  └──────────┘ │           │  └──────────┘ │
│  ┌──────────┐  │          │               │           │               │
│  │ SH1106   │  │          │               │           │               │
│  │ 128×64   │  │          │               │           │               │
│  │ I2C 0x3D │  │          │               │           │               │
│  └──────────┘  │          │               │           │               │
└────────────────┘          └───────────────┘           └───────────────┘
```

## Data Flow

```
  1. ESP32 boots, reads NVS for saved config (WiFi, node identity)
  2. If NOT configured → start Captive Portal AP mode (phone setup)
  3. If configured → connect to WiFi
  4. ESP32 opens WebSocket to `/api/ws/node/{mac}` on companion server; sends `hello` with `config_version`
     An unknown MAC is added as a pending node (up to 10 waiting): it stays connected but gets no config, state or commands until accepted on the Nodes page, which sends `refresh_config`
  5. Server compares version — if stale, sends `refresh_config`; ESP32 fetches full config via `GET /api/config/node?mac=...` (on-demand, no polling); if up-to-date, sends `config_status { up_to_date: true }`
  6. Server registers node as online; ESP32 sends `heartbeat` every 30s
  7. DisplayManager on ESP32 creates DisplayDriver instances for each physical display
  8. DisplayManager creates AnimationEngine per display, each with its own trigger→group mapping
  9. The server holds one Moonraker WebSocket per printer (Printers page): each subscribes to print_stats, virtual_sdcard, display_status, toolhead, heater_bed and extruder*, and merges the change-only updates into that printer's state
 10. Each node follows one printer (picked on its page; otherwise the default, oldest printer). On each hello the server sends the node that printer's `moonraker_status` and a full `state` with only the keys its faces bind to (+ `klippyface.state`); after that, only changed keys
 11. The node fires `state:<klippyface.state>` triggers (idle, busy, heating, printing, paused, complete, cancelled, error — worked out by the server); DisplayManager fans them out to all AnimationEngines
 12. Each engine selects the right group/set/frame based on its triggers
 13. Renderer draws frames to each display's driver, resolving data values from the relayed state
 14. Klipper macros can send: RESPOND MSG="display:node=printer_face group=celebration set=win" → the server sends `display_cmd` to that node (to every node following that printer if `node=` is left out)
 15. Admin edits in the Web UI are saved immediately but published in batches (Sync now, 30 s after the last edit, or by the server after 60 s idle). A publish bumps `LastConfigVersion` and pushes `refresh_config` via WS (at most one per node per 5 s) → node fetches and re-applies in seconds
```

## Core Concepts

| Term | What it is | Example |
|------|-----------|---------|
| **Printer** | A Moonraker instance the server connects to. The oldest is the default. | `Voron` |
| **Node** | One ESP32 device. Identified by MAC. Has friendly name + description, and follows one printer. | `printer_face` |
| **Display** | A physical screen attached to a node. Has type, bus config, resolution. | `SH1106 @ 0x3C, 128×64` |
| **Assignment** | Links a display to content: which groups to show for which printer events. | `trigger:printing → group:printing_faces` |
| **Library** | Shared pool of all Groups, Sets, Frames, Sprites. Created once, used by many nodes. | |
| **Group** | A named collection of Sets. Represents a mood/state. | `"printing_faces"`, `"celebration"` |
| **Set** | A sequence of Frames with loop control. A group starts on its first set; a set that has played its loops hands over to the next, so a group can be an intro followed by the face that stays. | `"blink_cycle"`: [":)", blink sprite]×3 |
| **Frame** | A container of positioned elements (text, sprites, data bindings). Has duration and background color. | `{duration_ms:2000, bg_color:"#000000", elements:[{type:"sprite", value:"blink", x:0, y:0}]}` |
| **FrameElement** | A single positioned element within a frame. Has type (text/sprite/datavalue/bar), value, color, x/y position, and optional label. | `{type:"datavalue", value:"extruder.temperature", label:"Ext", x:18, y:0}` |
| **Preset** | Named overrides that modify node behavior (time-based or manual). | `night_mode`: dim brightness, swap to quiet groups |

## Project Structure

```
klippyface/
├── platformio.ini                    # Build config, lib deps, board
├── agents/                           # Agent bootstrap + coding conventions
│   ├── AGENTS.md                     # Bootstrap instructions for AI agents
│   └── CONVENTIONS.md                # Coding conventions (firmware, server, web UI)
├── docs/                             # Reference documentation
│   ├── architecture/                 # System architecture by domain
│   ├── reference/                    # API, GCODE macros
│   └── decisions/                    # Design decision log
├── src/                              # ESP32 firmware
│   ├── main.cpp                      # setup() + xTaskCreatePinnedToCore()
│   ├── display/                      # DisplayDriver, factory, drivers, renderer
│   ├── engine/                       # Animation engine, config structs, deserializer
│   ├── comms/                        # Server WS (config + relayed printer state), config fetcher
│   ├── wifi/                         # WiFi manager, captive portal, setup server
│   └── config/                       # NVS settings
├── server/                           # .NET 10 Companion Server
│   ├── Program.cs                    # Minimal API, DI, CORS, static files
│   ├── Data/                         # EF Core + SQLite
│   ├── Models/                       # Entity models
│   ├── Api/                          # Endpoint groups
│   └── Services/                     # Business logic
├── ui/                               # React + TypeScript Web UI (Vite)
│   ├── css/
│   ├── js/
│   │   ├── app.js, store.js, api.js, utils.js
│   │   └── components/               # 10 component files
│   └── public/
├── docker/
│   ├── Dockerfile
│   └── docker-compose.yml
└── scripts/
    └── xbm-convert.py
```
