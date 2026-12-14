---
title: API Reference
type: reference
stable: true
---

# API Reference

## Config Endpoints

| Method | Route | Description |
|--------|-------|-------------|
| GET | `/api/config/node?mac={mac}&contract={n}` | **Main endpoint ESP32 calls.** Returns per-node config JSON. `contract` is the newest config the firmware reads (1 when left out, as firmware before 0.12.0 does): element types added since are left out, because firmware draws a type it doesn't know as text. 2 adds `bar`; from 3 an image sprite is a reference to fetch, below that it is sent as a dithered 1-bit sprite; 4 adds a data value's `format` and the `klippyface.print.remaining*` / `klippyface.print.finish*` keys, whose data values are left out below that (older firmware would show a bare number) |
| GET | `/api/config/library` | Returns full library (for web UI preview/edit) |

## Printer Endpoints

The server's Moonraker connections, one per printer (Web UI **Printers** page). Each node follows one printer (`printer_id` on the node); a node without one follows the **default printer**, the oldest one.

| Method | Route | Description |
|--------|-------|-------------|
| GET | `/api/printers` | Every printer, default first: `[{ id, name, host, port, use_tls, has_api_key, is_default, nodes, status: { state, detail?, connected, objects[] } }]`. `state` is `NotConfigured`, `Connecting`, `KlippyNotReady`, `Ready`, `KlippyShutdown` or `Disconnected`. `nodes` counts the nodes that picked it (not those following the default) |
| POST | `/api/printers` | Add a printer: `{ name, host, port, use_tls, api_key? }`, and connect to it. `400` for a missing name, a URL instead of a host, or a bad port |
| PUT | `/api/printers/{id}` | Save `{ name, host, port, use_tls, api_key? }` and reconnect. `api_key` omitted keeps the saved key, `""` clears it |
| DELETE | `/api/printers/{id}` | Disconnect and delete it. Nodes that picked it follow the default printer from then on; every connected node is sent its printer's status and state again |
| GET | `/api/printers/data-keys` | Data keys the editor offers: `[{ key, label, group }]`. The common keys, plus, from any printer, `klippyface.tool` and `extruderN.*` per tool when it has more than one extruder and the filament keys when it has Spoolman. Each key once; faces are shared, so every printer's keys are listed. Faces can bind any key |
| GET | `/api/printers/{id}/state` | Every value the server has for that printer, flattened to data keys (`{ "extruder.temperature": 210.5, ... }`) |

## Node Endpoints

| Method | Route | Description |
|--------|-------|-------------|
| GET | `/api/nodes` | List all nodes. `status` is `accepted` or `pending`; `chip_temperature` is the °C from the node's last heartbeat; `chip_temperature_supported` is `false` when the node says its chip has no usable sensor, `null` when unknown (live only: both `null` while offline). `firmware_update_available` is true when the node's firmware is an older release than the server (a dev build counts as the release it was built from; unknown firmware is never flagged) |
| POST | `/api/nodes` | Register a node by MAC: `{ mac_address, friendly_name, description }`. The MAC is normalised to `AA:BB:CC:DD:EE:FF` (`400` if it isn't one). If that MAC is already pending, it's accepted instead (`200`); `409` if it's already accepted |
| POST | `/api/nodes/{id}/accept` | Accept a pending node: `{ friendly_name?, preset_id?, printer_id? }`. `preset_id` adds a display from that board preset, `""` adds none, leaving it out adds the preset for the node's board when it has exactly one. `printer_id` picks the printer it follows (left out or `""`: the default; `400` if unknown). Sends the node `refresh_config` straight away. `409` if already accepted |
| DELETE | `/api/nodes/pending` | Remove every pending node: `{ removed }`. Boards still on reconnect and come back as pending |
| GET | `/api/nodes/{id}` | Get node + displays + assignments |
| PUT | `/api/nodes/{id}` | Update node: `{ friendly_name, description, sleep_after_seconds?, sleep_mode?, sleep_brightness?, brightness?, printer_id? }`. `sleep_after_seconds` is 0 (never) to 86400; `sleep_mode` is `"off"` (screens off while asleep) or `"dim"` (dimmed to `sleep_brightness`, 1 to 100 %); `brightness` is 0 to 100 % and dims every screen on the node. `printer_id` is the printer the node follows, `""` for the default (`400` if unknown); a change sends the node that printer's `moonraker_status` and a full `state`, with no config push. Leaving any of them out keeps it, changing a sleep or brightness setting pushes a new config |
| DELETE | `/api/nodes/{id}` | Delete node + displays + assignments and close its WebSocket. Also how a pending node is rejected; a board still on reconnects and comes back as pending |
| GET | `/api/ws/node/{mac}` | **WebSocket** — persistent channel for online tracking, heartbeat, config push and relayed printer state |
| GET | `/api/nodes/{id}/displays` | List displays on node |
| POST | `/api/nodes/{id}/displays` | Add display to node (gets a default assignment mapping each printer state to the starter group sized for it; a sized pack is imported on demand) |
| POST | `/api/nodes/{id}/displays/{did}/starter-faces` | Point the display at the starter faces sized for it (importing them if needed): replaces default group and triggers, keeps the active preset, refreshes the node |
| PUT | `/api/nodes/{id}/displays/{did}` | Update display config. Leaves `brightness` alone |
| PUT | `/api/nodes/{id}/displays/{did}/brightness` | Set the display's own brightness: `{ brightness }`, 0 to 100 %, as a share of the node's (node 50, display 50 → 25 on screen). Ignored while it is the node's only display, which follows the node's brightness. Pushes a new config |
| DELETE | `/api/nodes/{id}/displays/{did}` | Remove display |
| GET | `/api/nodes/{id}/displays/{did}/assignment` | Get a display's assignment |
| PUT | `/api/nodes/{id}/displays/{did}/assignment` | Set assignment (triggers + default group) |

## Version Endpoint

| Method | Route | Description |
|--------|-------|-------------|
| GET | `/api/version` | `{ version, release, update_check, latest?, latest_url?, update_available }`. `version` is this server's, with a dev build's suffix (`0.9.0+1a2b3c4`); `release` is its `X.Y.Z`. `latest` is the newest published release the server has seen on GitHub and `update_available` is true when it is later than `release`; both stay empty until GitHub has answered, and always when `update_check` is false |

The server asks GitHub's API for the project's latest release 20 s after starting and then once a day (hourly after a failure). Pre-releases, such as the rolling `dev` build, don't count. Nothing about the installation is sent beyond what any web request carries (its address, and a `klippyface-server/<version>` user agent). Turn it off with `Klippyface:UpdateCheck:Enabled` = `false` (`Klippyface__UpdateCheck__Enabled=false` as an environment variable); the Web UI then shows the server's version without an update badge.

## Board Endpoints

| Method | Route | Description |
|--------|-------|-------------|
| GET | `/api/boards/presets` | Known board + display combinations: `[{ id, label, board, driver_type, bus_type, width, height, rotation, bus_config }]`. `board` matches a node's reported `board`; `bus_config` is JSON, as on a display |

## Library Endpoints

Writes to groups, sets, frames and elements are saved immediately but **do not** reach nodes: they set the group's `pending_publish` flag. Nodes showing the group are refreshed by `POST /api/groups/{id}/publish` (the Web UI's Sync, or its 30 s idle auto-sync), or by the server once the group has had no edits for 60 s. Saving or deleting a sprite marks every group that draws it. Group rename/delete and node display/assignment changes still refresh nodes immediately. `refresh_config` messages to one node are coalesced to at most one per 5 s.

| Method | Route | Description |
|--------|-------|-------------|
| GET | `/api/groups` | List all groups |
| POST | `/api/groups` | Create group |
| GET | `/api/groups/{id}` | Get group with sets |
| PUT | `/api/groups/{id}` | Update group |
| POST | `/api/groups/{id}/rename` | Change the group id (`{ id }`). Repoints sets, assignment `default_group`/triggers and preset `groupSwaps`, then bumps affected nodes. GCODE macros are not touched. `400` bad id, `409` taken |
| POST | `/api/groups/{id}/publish` | Push pending edits: clear `pending_publish`, bump and refresh nodes showing the group. Returns `{ nodes }` |
| DELETE | `/api/groups/{id}` | Delete group + cascade |
| GET | `/api/groups/{gid}/sets` | List sets in group |
| POST | `/api/groups/{gid}/sets` | Create set |
| PUT | `/api/sets/{sid}` | Update set |
| POST | `/api/sets/{sid}/duplicate` | Copy the set with all its frames and elements, straight after it in the same group, named "… copy" (numbered when that is taken). Returns the new set |
| DELETE | `/api/sets/{sid}` | Delete set + frames |
| GET | `/api/sets/{sid}/frames` | List frames |
| POST | `/api/sets/{sid}/frames` | Create frame (with optional elements) |
| PUT | `/api/frames/{fid}` | Update frame (duration_ms, bg_color) |
| DELETE | `/api/frames/{fid}` | Delete frame |
| PUT | `/api/sets/{sid}/frames/reorder` | Reorder frames (send array of IDs) |
| GET | `/api/frames/{fid}/elements` | List frame elements |
| POST | `/api/frames/{fid}/elements` | Create frame element |
| PUT | `/api/elements/{eid}` | Update frame element |
| DELETE | `/api/elements/{eid}` | Delete frame element |
| PUT | `/api/frames/{fid}/elements/reorder` | Reorder elements |
| POST | `/api/starter-pack` | Import the built-in starter faces: the base 128×64 groups plus the sized pack for every display in the system; skips sprite/group ids that already exist. Returns `{ sprites_added, groups_added }` |

## Sprite Endpoints

| Method | Route | Description |
|--------|-------|-------------|
| GET | `/api/sprites` | List all sprites |
| POST | `/api/sprites` | Create (JSON: `id`, `label`, `folder`, `description`, `width`, `height`, `data_base64`). Image import and 1-bit thresholding happen in the Web UI |
| GET | `/api/sprites/{id}/raw` | An image sprite's bytes, as nodes fetch them when a face draws it: width × height RGB565 pixels, little-endian, then a mask when some pixels are see-through (one bit a pixel, rows padded to whole bytes, leftmost pixel in the top bit, 1 = drawn). 404 for a 1-bit sprite. `?v=` is ignored; nodes add the version to get past caches |
| GET | `/api/sprites/{id}` | Get sprite with base64 data |
| PUT | `/api/sprites/{id}` | Update sprite (label, folder, description, size, pixels). Marks groups that draw it pending |
| POST | `/api/sprites/{id}/rename` | Change the sprite id (`{ id }`). Repoints `sprite` frame elements. Returns `{ sprite, elements_updated }`. `400` bad id, `409` taken |
| DELETE | `/api/sprites/{id}` | Delete sprite |

## Preset Endpoints

| Method | Route | Description |
|--------|-------|-------------|
| GET | `/api/presets` | List presets |
| POST | `/api/presets` | Create preset |
| GET | `/api/presets/{id}` | Get preset |
| PUT | `/api/presets/{id}` | Update preset |
| DELETE | `/api/presets/{id}` | Delete preset |

---

## JSON Contract (Per-Node Config Fetch)
The companion server serializes per-node config. The ESP32 fetches this at boot. `config_version` is the node's `LastConfigVersion`, bumped on every admin edit:
The companion server serializes per-node config. The ESP32 fetches this at boot:

```
GET /api/config/node?mac=AA:BB:CC:DD:EE:01
```

```json
{
  "config_version": 1,
  "node": {
    "id": "printer_face",
    "friendly_name": "Printer Face",
    "sleep_after_s": 300,
    "sleep_mode": "off",
    "sleep_brightness": 5,
    "displays": [
      {
        "id": "face_oled",
        "label": "Front Face",
        "driver_type": "sh1106",
        "bus": { "type": "i2c", "address": "0x3C", "sda": 21, "scl": 22 },
        "width": 128, "height": 64, "rotation": 0, "brightness": 100
      },
      {
        "id": "info_oled",
        "label": "Info Panel",
        "driver_type": "sh1106",
        "bus": { "type": "i2c", "address": "0x3D", "sda": 21, "scl": 22 },
        "width": 128, "height": 64, "rotation": 0, "brightness": 50
      }
    ],
    "assignments": [
      {
        "display_id": "face_oled",
        "default_group": "idle_faces",
        "triggers": {
          "state:idle":        "idle_faces",
          "state:heating":     "printing_faces",
          "state:printing":    "printing_faces",
          "state:paused":      "paused_faces",
          "state:complete":    "celebration_faces",
          "state:error":       "error_faces"
        }
      }
    ]
  },
  "library": {
    "groups": {
      "idle_faces": {
        "label": "Idle Faces",
        "sets": [
          {
            "id": "sleepy", "label": "Sleepy",
            "loop_count": 0, "loop_forever": true, "frame_time": 0,
            "frames": [
              {
                "duration_ms": 3000, "bg_color": "#000000",
                "elements": [
                  { "type": "text", "value": "zzz", "x": 64, "y": 32, "color": "#FFFFFF", "size": 1 },
                  { "type": "sprite", "value": "icon_spool", "x": 4, "y": 4, "color": "#FFFFFF", "color_key": "spool.color", "size": 1 }
                ]
              }
            ]
          }
        ]
      }
    },
    "sprites": {
      "blink": { "width": 16, "height": 16, "data": "base64..." },
      "face_happy": { "width": 64, "height": 64, "data": "base64..." }
    }
  }
}
```

## Discovery (mDNS)

The server advertises itself over mDNS/DNS-SD so nodes can find it without a typed-in address (#46). It starts once Kestrel is listening and sends goodbye packets on shutdown.

| Field | Value |
|-------|-------|
| Service type | `_klippyface._tcp.local` |
| Instance name | `Klippyface-<host>` (e.g. `Klippyface-nuc`), or `Klippyface:Discovery:InstanceName`; cut to 63 bytes |
| Port (SRV) | The port Kestrel listens on. Plain HTTP is preferred when both HTTP and HTTPS are bound |
| Addresses (A) | IPv4 only, from interfaces that are up, excluding loopback, tunnels and container/VM/VPN interfaces (`docker*`, `br-*`, `veth*`, `virbr*`, `tailscale*`, `wg*`, …) |
| TXT `ver` | Server version, `X.Y.Z` |
| TXT `tls` | `1` if the advertised port is HTTPS, else `0` |
| TXT `path` | `/api/ws/node` — the node WebSocket, with `/{mac}` appended |

The library also adds `txtvers=1`. Config (`appsettings.json`):

```json
"Klippyface": {
  "Discovery": {
    "Enabled": true,
    "InstanceName": "",
    "Interfaces": []
  }
}
```

`Interfaces` lists interface names to advertise on, replacing the automatic filter. Nothing is advertised when the server only listens on loopback, or no interface qualifies; both are logged as warnings. Check from Linux with `avahi-browse -rt _klippyface._tcp`.

Nodes look the service up when the setup portal's server address was left blank, and again whenever the server has been unreachable for 30 s (switching only if the answer differs). They use the SRV port, the first IPv4 address and TXT `tls`; `path` is informational for now, as the firmware builds the path itself.

Limits: mDNS stays on one network segment (no VLANs, guest WiFi or routed subnets), and in Docker it needs `network_mode: host` and an `InstanceName` (the default host is the container ID). Nodes with a typed-in address don't need it.

## WebSocket Protocol (`/api/ws/node/{mac}`)

The ESP32 maintains a persistent WebSocket to the companion server for online tracking,
instant config push and printer state (nodes don't connect to Moonraker). Messages are JSON
with a `type` field:

### Node → Server

| Type | Payload | Timing |
|------|---------|--------|
| `hello` | `{ node_id, friendly_name, config_version, fw_version, board }` | On connect/reconnect. `board` is the firmware build env (e.g. `esp32dev`, `esp32s3-ws-lcd169`); the server stores it and `fw_version` on the node |
| `heartbeat` | `{ heap_free, heap_total, psram_free?, psram_total?, config_error?, uptime_s, rssi, display_count, chip_temp_c? }` | Every 30s, and at once when `config_error` changes. `config_error` is only there while the node's last config couldn't be loaded (`"fetch: HTTP 500"`, `"too large: 134000 bytes"`, `"parse: InvalidInput"`); the node is then still on its previous config, and `GET /api/nodes` shows it as `config_error`. The memory figures are bytes: the heap is the chip's own RAM, PSRAM the extra RAM some boards have (left out on boards without it). They show on the node's page as `memory` in `GET /api/nodes/{id}` while it is online. `chip_temp_c` is the chip's internal sensor in °C, one decimal; `null` on the classic ESP32, whose sensor is missing on most chips; left out while a supported chip has no reading |

### Server → Node

| Type | Payload | Trigger |
|------|---------|---------|
| `config_status` | `{ up_to_date: bool }` | Response to hello |
| `node_status` | `{ status: "pending" }` | Response to hello from a node that hasn't been accepted, so its status screen can say what it's waiting for. Nothing else is sent until it's accepted |
| `server_shutdown` | `{}` | The server is stopping on purpose (SIGTERM, Ctrl+C, `docker stop`). Sent to every node, then the socket is closed. Nodes turn their screens off instead of reporting a lost server. A crash or power cut sends nothing |
| `refresh_config` | `{}` | Admin-edited config (display/group/assignment changes) |
| `refresh_library` | `{}` | Admin-edited library (future) |
| `moonraker_status` | `{ connected: bool }` | After every hello, whenever the connection to the node's printer changes, and when the node moves to another printer. `false` while Moonraker is unreachable, Klipper isn't ready, or there are no printers |
| `state` | `{ full: bool, values: { "<data key>": value } }` | After every hello and when the node moves to another printer (`full: true`, replaces everything), then changes only. Values are raw Moonraker values (numbers, strings, `null` = key gone) from the printer the node follows. Only the keys the node's faces bind to, plus `klippyface.state` and `klippyface.active` |
| `display_cmd` | `{ group, set?, loop? }` | A Klipper `RESPOND MSG="display:…"` line addressed to this node by `node=` (from any printer), or, without `node=`, to every node following the printer it came from |

### Connection Lifecycle

1. ESP connects → sends `hello` with `config_version`. A path that isn't a MAC is closed with `Invalid MAC address`. An unknown MAC is added as a pending node: the socket stays open but the server answers its hello with `node_status` only, until it's accepted (then `refresh_config`). With 10 nodes already pending, a new MAC is closed with `Too many pending nodes`
2. Server compares against DB `LastConfigVersion` — if stale, sends `refresh_config`
3. Server sends `moonraker_status` and a full `state` for the keys the node's faces bind to, from the printer it follows
4. ESP fetches config via HTTP `GET /api/config/node?mac=...`, applies, re-announces with updated version (and gets a fresh `state` for the new faces)
5. Printer changes arrive as `state` (`full: false`); `klippyface.state` changes fire `state:<value>` triggers
6. ESP sends `heartbeat` every 30s; server persists `LastSeen` and tracks `IsOnline`
7. On disconnect → auto-reconnect with 5s interval, repeat from step 1. While the server is stopping it refuses new node sockets with `503`, so a node that was just sent `server_shutdown` doesn't reconnect to a server on its way out
8. No config redraw if version is unchanged from prior session

## FrameElement Types

| Type | `value` behavior |
|------|-----------------|
| `text` | Draws static text string. Color from `color` field. |
| `sprite` | Draws a named sprite from `sprites` dict at `(x, y)`. |
| `datavalue` | Resolves a data binding key from the relayed printer state, formats the value, and draws it centred on `(x, y)`. A value too long for its line scrolls through it, one character every 300 ms; on a round panel the line is the chord that fits inside the circle at that height. |
| `bar` | Shows a data key's value, 0–1 (print progress), as a filled bar centred on `(x, y)`, in `color`. Its shape is the element's `bar` object, below. Only sent to firmware asking for contract 2 or later |

A `bar` element's `bar` object (kept on the server as the element's `bar_config`, a JSON string):

| Field | Meaning | Default |
|-------|---------|---------|
| `shape` | `"line"` for a straight bar, `"arc"` for part of a ring | `"line"` |
| `w`, `h` | Straight: width and height in pixels. It fills along its longer side: left to right, or bottom to top when taller than wide | 60, 8 |
| `radius`, `thickness` | Arc: outer radius, and how far in the ring goes | 30, 6 |
| `start`, `end` | Arc: degrees clockwise from the top. It fills from `start`; 0 to 360 is a full ring, 225 to 135 a gauge open at the bottom | 0, 360 |
| `segments`, `gap` | Split into this many segments (up to 60), with a gap between them in pixels, or degrees on an arc | 1, 0 |
| `bg` | `#RRGGBB` colour of the unfilled part (the track). Left out: only the filled part is drawn. On a monochrome panel the track is a one-pixel outline instead | none |

The value is rounded to thousandths and the fill to whole pixels, or whole degrees on an arc. A key that is missing or isn't a number draws an empty bar.

A sprite is 1-bit (`format` left out or `""`), drawn in its element's colour, or an **image** (`format` `"rgb565"`): a coloured picture with on/off transparency, at most 480 pixels a side. A sprite's format is set when it is created and never changes. In a node's config an image has no `data`: `{ "width": 96, "height": 96, "format": "rgb565", "bytes": 19584, "version": 2320726201 }`. The node fetches `bytes` bytes from `/api/sprites/{id}/raw` the first time a face draws it and keeps them until it needs the room; `version` follows the pixels, so a changed picture is fetched again. On a monochrome panel an image is dithered to black and white. An image ignores its element's `color` and `color_key`.

A `sprite` element can have `w` and `h`: the size in pixels its sprite or image is drawn at, in place of its own size times `size`. Each screen pixel shows the nearest source pixel, so a whole multiple repeats pixels evenly and anything else is rougher the further it is from the sprite's own size. Left out when not set; firmware before 0.12.0 ignores them and draws at the sprite's own size.

A `datavalue` can have `format`: how a value that is a time is written. For a duration (seconds): `duration_long` (`"11 hours, 32 minutes"`), `duration_short` (`"11h 32m"`), `duration_upper` (`"11H 32M"`) or `duration_clock` (`"11:32"`, hours counting on past a day). For a time of day (minutes past midnight, 1440 and up a later day): `time_24h` (`"14:35"`) or `time_12h` (`"2:35 PM"`); a later day adds `" +1"`. Days and hours, or hours and minutes, are shown, never all three, and a zero part is left out unless it is all there is (`"0 minutes"`). Left out when not set: a key starting `klippyface.print.remaining` or ending `_duration` then reads `duration_short`, one starting `klippyface.print.finish` reads `time_24h`. Only sent to firmware asking for contract 4 or later.

Any element can also have `color_key`: a data key whose value is a `#RRGGBB` colour (e.g. `spool.color`). On a colour panel the element is drawn in that colour, and redrawn when it changes; `color` is used while the key has no colour, on monochrome panels, and by firmware without colour keys. The key is sent to the node like a bound data key. Left out of the config when unset.

### Data Binding Keys

A key is `<Klipper object>.<field>` (nested fields joined with `.`), for any object the server subscribes to: `print_stats`, `virtual_sdcard`, `display_status`, `toolhead`, `idle_timeout`, `webhooks`, `heater_bed`, `extruder*`. The node formats by the key's ending: `.temperature`/`.target` → `°C`, ending in `progress` (0–1) → `%`, a time (see the element's `format` above) as a duration or a time of day, otherwise the number or text as is. A key ending `.temps` isn't sent: the node joins that heater's `.temperature` and `.target` itself, and the server sends it those two. A key the printer doesn't have shows `--`.

| Key | Source | Example output |
|-----|--------|----------------|
| `print_stats.progress` | Print progress. Klipper's `print_stats` has no progress field; the server fills this from `display_status.progress` (M73), falling back to `virtual_sdcard.progress` | `"73.0%"` |
| `klippyface.nozzle.temperature` | The active tool's nozzle temp (follows `toolhead.extruder`; the only nozzle on a single-extruder printer). Used by the starter faces | `"210°C"` |
| `klippyface.nozzle.target` | The active tool's nozzle target | `"220°C"` |
| `klippyface.tool` | The active tool: `T0` for `extruder`, `T1` for `extruder1`… Gone while a toolchanger holds no tool | `"T1"` |
| `extruder.temperature`, `extruderN.temperature` | A specific tool's nozzle temp (`extruder` = T0, `extruder1` = T1…) | `"210°C"` |
| `extruder.target`, `extruderN.target` | A specific tool's nozzle target | `"220°C"` |
| `heater_bed.temperature` | Bed temp | `"60°C"` |
| `heater_bed.target` | Bed target | `"65°C"` |
| `klippyface.nozzle.temps`, `extruder.temps`, `extruderN.temps`, `heater_bed.temps` | Node-side: that heater's temperature and target in one. The target is left out while the heater is off (target 0), and reads `--` when the server hasn't sent one. Firmware before 0.11.0 shows `--` | `"210/220°C"`, `"25°C"`, `"210/--°C"` |
| `klippyface.state` | The printer state the server works out (see [Printer States](#printer-states)); drives `state:*` triggers | `"heating"` |
| `klippyface.active` | `true` while the state is printing, paused, heating, busy or error; nodes don't sleep their screens then | `true` |
| `spool.name` | The active Spoolman spool's filament name (falls back to its material). Filament keys come from Moonraker's `[spoolman]` integration and are gone when no spool is active | `"Galaxy Black"` |
| `spool.material` | Its material | `"PLA"` |
| `spool.vendor` | Its vendor | `"Prusament"` |
| `spool.color` | Its colour as `#RRGGBB` (the first colour of a multi-colour filament) | `"#1B1B1B"` |
| `spool.remaining_weight` | Grams left, rounded; keys ending `_weight` are shown with `g`. Refreshed every 60 s | `"743g"` |
| `spool.id` | The Spoolman spool id | `"1"` |
| `spool.diameter`, `spool.density` | The filament's diameter (mm) and density (g/cm³) from Spoolman, used for `klippyface.print.used_weight` | `"1.8"`, `"1.2"` |
| `klippyface.print.used_length` | Filament the current (or last) print has used, in metres, from `print_stats.filament_used`; keys ending `_length` are shown with `m` | `"1.52m"` |
| `klippyface.print.used_weight` | The same in grams, worked out from the active spool's diameter and density. Gone without an active spool that has both | `"5g"` |
| `klippyface.print.remaining` | Time left in the print, in seconds, rounded up to the minute: the slicer's estimate early on, handing over to progress as the print goes (weighted by progress); either alone when only one is known. Gone when nothing is printing or paused | `"22m"` |
| `klippyface.print.remaining_slicer` | Time left by the slicer's estimate (Moonraker's file metadata, `estimated_time`) less the time printed so far; 0 once the print runs over it. Gone when the file has no estimate | `"20m"` |
| `klippyface.print.remaining_progress` | Time left by progress so far: time printed ÷ `print_stats.progress`, less time printed. Gone in the first 1% | `"24m"` |
| `klippyface.print.finish`, `…finish_slicer`, `…finish_progress` | When the print will be done by each estimate: minutes past the server's local midnight today, 1440 and up for a later day. The server works it out because nodes don't know the time of day | `"18:14"`, `"6:14 PM +1"` |
| `print_stats.print_duration` | Klipper's time printing so far, in seconds (pauses not counted); keys ending `_duration` are shown as a duration | `"1h 5m"` |
| `print_file.filename`, `print_file.estimated_time` | The printing file's slicer metadata, read from Moonraker (`server.files.metadata`) when `print_stats.filename` changes | `"benchy.gcode"`, `"2743"` |
| `spool.toolN.name`, `.material`, `.vendor`, `.color`, `.remaining_weight`, `.id` | The spool in tool N, from the `spool_id` variable of its `T<N>` macro (Moonraker's multi-tool Spoolman setup: `variable_spool_id`, set with `SET_GCODE_VARIABLE`, and `SET_ACTIVE_SPOOL` in the macro). Only for tools whose macro has a spool | `"Ocean Blue"` |
| `print_stats.state` | Klipper's raw print state: `standby`, `printing`, `paused`, `complete`, `cancelled`, `error` | `"printing"` |
| `moonraker.connected` | Node-side: server and Moonraker both reachable, Klipper ready | `"Online"` / `"Offline"` |
| `node.chip.temperature` | Node-side: the showing node's own chip temperature, read every 30 s. It measures the chip, which runs well above room temperature, and is only rough (several °C): a board health reading, not ambient. `--` on the classic ESP32 | `"45°C"` |

### Printer States

Klipper's `print_stats.state` has no idle (it says `standby`), no heating, and keeps `complete` until the next print. The server works out `klippyface.state` from `print_stats`, `idle_timeout`, `webhooks` and the heaters, and nodes fire `state:<value>` from it:

| State | When (first match wins) |
|-------|------------------------|
| `error` | Klipper shut down (`webhooks.state` is `shutdown`/`error`), or the print failed (`print_stats.state` = `error`) |
| `heating` | A print has started but nothing has been extruded yet (`printing`, `filament_used` = 0) |
| `printing` | Printing |
| `paused` | Paused |
| `heating` | No print running, but the bed or an extruder is more than 2°C below its target: a preheat, or an `M190`/`M109` wait |
| `complete` / `cancelled` | The last print's result, until it's dismissed: Klipper's idle timeout fires (`idle_timeout.state` = `Idle`), the motors are turned off after the print ended (`toolhead.homed_axes` goes empty), or the file is cleared. Once dismissed it stays dismissed until the next print, through later homing or moves |
| `busy` | No print, but Klipper is running G-code: homing, macros, manual moves (`idle_timeout.state` = `Printing`) |
| `idle` | Anything else |

A state with no group mapped on a display shows the display's default group. A Klipper shutdown keeps nodes connected (`moonraker_status` stays `true`) so they show `error` rather than `moonraker:disconnected`; a Klipper restart clears it.
