---
title: Design Decision Log
type: log
append-only: true
---

# Design Decision Log

This is the consolidated, append-only record of significant design decisions. Entries are chronological. Each entry follows the ADR (Architecture Decision Record) format: Context, Decision, Rationale, Consequences.

---

## 2026-05-09: Sh1106Driver — heap-allocated Adafruit_SH1106G

**Context:** Adafruit_SH1106G does not have a default constructor (requires width/height in ctor). The driver instance must be created in `init()`, not the outer constructor.

**Decision:** Store `Adafruit_SH1106G*` as a pointer, `new` it in `init()`, `delete` in destructor. The Sh1106Driver constructor is lightweight (stores config only).

**Color mapping:** `uint32_t color → uint8_t`: any non-zero → 1 (white), zero → 0 (black). Simple and matches the DisplayDriver contract (RGB888 → 1-bit).

---

## 2026-05-09: WifiManager — EventGroup + static event handler

**Context:** WiFi events arrive via static callback. Need to route to a class instance.

**Options:**
- Singleton pattern with `getInstance()` — more boilerplate
- Global `gInstance` pointer — simple, works because there's only one WifiManager

**Chosen:** Global `gInstance` pointer.

**Rationale:** There will never be multiple WifiManager instances (one WiFi radio). The global pointer is trivially correct and avoids singleton ceremony. EventGroup lets other tasks block until WiFi is ready without busy-waiting.

---

## 2026-05-09: Settings — standalone class with static methods

**Context:** NVS access is needed by WiFi, MoonrakerClient, and ConfigFetcher before any objects are constructed (in `setup()`). A singleton/static approach avoids ordering issues.

**Chosen:** Static methods on a class (no instance).

**Rationale:** NVS is effectively global state anyway. Static methods map directly to the underlying NVS key-value API. No reason to add instance indirection.

---

## 2026-05-11: Queue-based cross-core command dispatch

**Context:** `onStateChange()` is called from `moonrakerTask` (Core 0), but `AnimationEngine` state is read/written from `displayTask` (Core 1). Sharing mutable data without synchronization violates FreeRTOS conventions.

**Chosen:** Queue-based dispatch — `onStateChange()` enqueues a `CmdMessage`, `tickAll()` drains it on Core 1.

**Rationale:** Zero contention on the hot path (tickAll), no locks needed. Follows established FreeRTOS queue pattern. CmdMessage uses fixed-size char arrays to avoid heap allocation across core boundary.

---

## 2026-05-11: WebSocket library — links2004/WebSockets

**Context:** Need a WebSocket client for Moonraker communication.

**Decision:** Use `links2004/WebSockets@^2.4.2` (resolved to 2.7.3). Provides `WebSocketsClient` with built-in reconnect, WS/WSS support.

**Gotcha:** `WebSocketsClient` does NOT have a `sendPong()` method. PING frames are handled automatically by the library's internal `loop()` — we don't need to manually respond.

---

## 2026-05-11: gInstance pattern for WebSocket callback

**Context:** `WebSocketsClient::onEvent()` takes a static function pointer, same as `WiFi.onEvent()`.

**Chosen:** Same pattern as WifiManager — static `_instance` pointer + static `onWSEvent()` wrapper.

**Rationale:** Consistent with existing code pattern. Avoids singleton boilerplate.

---

## 2026-05-11: ArduinoJson 7 — JsonVariantConst instead of JsonObject

**Context:** Initial code used `const JsonObject& params0 = doc["params"][0];` but ArduinoJson 7 doesn't allow implicit conversion from `JsonVariantConst` to `JsonObject`.

**Decision:** Use `JsonVariantConst` for all intermediate access in ArduinoJson 7.

**Lesson:** In ArduinoJson 7, `JsonVariantConst` supports `.isNull()`, `.as<>()`, and bracket-access chaining for sub-properties. Don't use `JsonObject`/`JsonArray` for intermediate results.

---

## 2026-05-11: Frame data model — element composition (Tangent 2A)

**Context:** Original `Frame` was a single atomic renderable (one type, one value, one position). This couldn't express dashboards with multiple positioned elements on one canvas.

**Old model:** `Frame{type, value, duration_ms, color, bg_color, x_offset, y_offset}` — one type per frame

**New model:** `Frame{duration_ms, bg_color, elements: [FrameElement{type, value, label, color, x, y}]}` — N elements per frame

**FrameElement types:** `Text`, `Sprite`, `DataValue` (live Moonraker binding via `PrinterState::resolve()`)

**Rationale:** The canvas model is more flexible, matches Web UI frame builder, and requires only mechanical conversion of existing content.

---

## 2026-05-11: Cross-core PrinterState — direct struct store (no mutex)

**Context:** `PrinterState` is written by `moonrakerTask` (Core 0) and read by `displayTask` (Core 1).

**Chosen:** Direct struct store — individual float writes are atomic on Xtensa LX6.

**Rationale:** The risk of reading mixed old/new values across fields is visually imperceptible at display timescales. No locks, no queue pressure, minimal code.

---

## 2026-05-11: Continuous Moonraker event forwarding

**Context:** Previously `StateEvent` was only sent on printer state *transitions*. Progress/temp data was never forwarded during a print.

**Decision:** Always send `StateEvent` on every `notify_status_update`, regardless of state change. `trigger` field is empty for data-only updates.

**Rationale:** Queue depth 5 + drain at 30fps >> send rate at ~5fps. Queue drops are silent and non-destructive.

---

## 2026-05-11: Mock mode — #ifdef inside MoonrakerClient.cpp

**Context:** Need to test the full pipeline without a real Moonraker instance.

**Chosen:** `#ifdef MOONRAKER_MOCK` inside `MoonrakerClient.cpp` rather than a separate mock class.

**Rationale:** The mock only replaces `begin()`, `tick()`, and `disconnect()`. All the rest is the same. Single `#ifndef`/`#else`/`#endif` block avoids an interface abstraction layer.

---

## 2026-05-11: Connection status handling + screen sleep (Tangent 2B)

**Context:** When Moonraker disconnected, the display stayed frozen with no user feedback. No screen saver or power saving.

**Decision:** Three dedicated groups (`wifi_offline`, `moonraker_offline`, `screen_sleep`) with priority-based state machine in `main.cpp`. Screen powers off after 30s idle, wakes on any activity.

**Key detail:** `MoonrakerClient::tick()` guarded behind `WiFi.isConnected()` — calling `_ws.loop()` on a dead TCP/IP stack causes a `tcpip_send_msg_wait_sem` assert.

---

## 2026-05-12: Vite as build tool (was: vanilla JS)

**Context:** Initial plan was pure vanilla JS with no build step. Development iteration was slow without HMR.

**Decision:** Use Vite 6.x with vanilla JS runtime. Minimal config (~20 lines). Production builds automatically bundled + minified.

---

## 2026-05-12: Hash-based routing

**Context:** Need client-side routing for 8 views.

**Chosen:** Hash-based (`#nodes`, `#nodes/{id}`, etc.).

**Rationale:** No server-side configuration needed. Works with any static file server. Simpler than History API (which would require a fallback-to-index.html handler on the .NET server).

---

## 2026-05-12: Custom pub/sub store vs. framework

**Chosen:** Build a minimal (~40 line) pub/sub state store.

**Rationale:** Fits the scope — this is a CRUD config tool, not a complex app. Preact/Svelte are overkill. Redux/Zustand is way too heavy. No framework lock-in.

---

## 2026-05-12: Source in `ui/`, build output to `server/wwwroot/`

**Decision:** Vite source lives in `ui/` at project root; build outputs to `server/wwwroot/`.

**Rationale:** Clean separation. .NET server already has `UseDefaultFiles()` + `UseStaticFiles()` pointed at `wwwroot/`. No changes needed to `Program.cs`.

---

## 2026-05-12: Full app.js built upfront

**Decision:** Rather than a minimal router now and full app controller later, build the complete app.js with store + router + dirty-form tracking from the start (<200 lines).

**Rationale:** Avoids refactoring. Dirty-form tracking is immediately useful. The pattern won't change when adding remaining components.

---

## 2026-05-12: Captive portal — built-in WebServer (not AsyncWebServer)

**Context:** Original plan specified AsyncWebServer.

**Decision:** Use built-in ESP32 `WebServer` + `DNSServer`.

**Rationale:** Zero additional PlatformIO deps. Serves one user at a time; synchronous handling is sufficient. Avoids AsyncTCP compatibility issues.

---

## 2026-05-12: Captive portal — open AP, no password

**Rationale:** AP only exists during first-boot setup (a few minutes). Password creates friction. ESP32 has no display to show a dynamically-generated password. AP disappears after config.

---

## 2026-05-12: Captive portal — save without testing WiFi

**Rationale:** Testing would require switching from AP to STA and back, which is complex and error-prone. If credentials are wrong, the user can GPIO0-reset and reconfigure.

---

## 2026-05-12: Captive portal — 30-min idle timeout

**Rationale:** Prevents abandoned devices from sitting in AP mode indefinitely. Timer resets on any HTTP request. Reboot re-enters setup mode.

---

## 2026-05-12: Factory reset — long-press GPIO0 (revised from boot-time check)

**Context:** Original approach checked GPIO0 at boot. GPIO0 is a strapping pin — held LOW at power-on enters download mode; firmware never executes.

**Revised decision:** Long-press detection (3s hold after boot). Short press (<3s) continues normal boot. Uses dedicated FreeRTOS task (`gpioMonitorTask`, pri 1) that runs continuously in both provisioned and unprovisioned modes.

---

## 2026-05-12: Provisioned NVS flag — explicit commit before reboot

**Decision:** `Settings::setProvisioned(true)` + `commit()` before `ESP.restart()`.

**Rationale:** Uncommitted NVS writes are lost on restart. `Settings::clear()` erases all keys including `provisioned`, so factory reset correctly reverts to setup mode.

---

## 2026-05-12: Moonraker Origin header — send without trailing \r\n

**Context:** Moonraker's `cors_domains` config rejects WebSocket upgrades without a matching `Origin` header. Adding `Origin` caused Moonraker to enter CORS enforcement and reject. Sending no Origin worked with `cors_domains *` but not with specific domains.

**Final fix:** Send `Origin: http://<host>:<port>` via `WebSocketsClient::setExtraHeaders()`. Do NOT append `\r\n` — the library handles line endings internally. Double line-ending corrupts the HTTP upgrade request.

---

## 2026-05-12: HX8347D TFT driver — Arduino_GFX + 8-bit parallel

**Context:** Need TFT display support for 2.8" 320×240 color shields with the Himax HX8347D controller.

**Decision:** Use `moononournation/GFX Library for Arduino@1.3.5` (Arduino_GFX library). Driver class `Hx8347Driver : DisplayDriver` creates an `Arduino_ESP32PAR8` parallel bus and `Arduino_HX8347D` display instance.

**Rationale:** Library provides both parallel and SPI bus support with a single API. Actively maintained. HX8347D class is hardware-verified with real parallel-bus hardware.

**DrawBitmap auto-detect:** `dataSize == w*h*2` → `draw16bitRGBBitmap()` (RGB565), else 1-bit mask via `drawBitmap(fg, 0)`. The `dataSize` parameter was added to the `DisplayDriver::drawBitmap` interface, with the renderer passing `sprite.byteSize()`.

---

## 2026-05-12: Raw bus config JSON passthrough from server

**Context:** `DisplayManager::applyConfig()` reconstructed a bus JSON object from the limited `DisplayBusConfig` struct fields (`type`, `cs`, `dc`, `rst`), dropping all parallel bus pins (d0–d7, wr, rd, bl, ips) needed by the HX8347D driver.

**Decision:** Add `String rawBusJson` to `DisplaySlotConfig`. The config deserializer serializes the full `bus` JSON object from the server. `applyConfig()` uses `deserializeJson()` on `rawBusJson` when present, falling back to struct reconstruction for I2C-only displays.

**Consequences:**
- Parallel pin config flows through untouched from DB → server → ESP → factory → driver
- Server `node_displays.bus_config` column stores all pins as JSON and is passed verbatim
- No schema migration needed — existing I2C displays use the fallback path

---

## 2026-05-12: No boot display — wait for server config

**Context:** The boot display created a hardcoded SH1106 (later HX8347T) during `begin()`, showing "Klippyface / Waiting for config..." until the server config arrived.

**Decision:** `buildBootDisplay()` is now a no-op. No display hardware is touched until `applyConfig()` creates displays from the server config.

**Rationale:** Eliminates boot flicker, avoids hardcoded driver/pin assumptions in boot path, and allows the server to fully define the display topology. The `_slots` vector is empty at boot; `tickAll()` skips rendering cleanly.

---

## 2026-05-12: Frame-based render skip to prevent flicker

**Context:** `AnimationEngine::tick()` returned the current frame on every call (~30fps), causing `renderFrame()` to `clear()` and redraw the entire display every 33ms. On TFTs, the clear + redraw cycle was visible as flicker.

**Decision:** `DisplayManager::tickAll()` tracks `slot.lastRenderedFrame` pointer and only calls `renderFrame()` when the engine returns a different frame pointer.

**Rationale:** Static content renders once. Animated content renders on frame transitions (governed by `duration_ms`). Zero additional overhead for data-bound values (those will use a separate force-render mechanism in future).

---

## 2026-10-05: Web UI rewritten in React + TypeScript

**Context:** The vanilla JS UI (~3.9k lines of hand-built DOM) had no shared components, so forms, lists and dialogs each behaved differently, and the editors were hard to extend. The set preview drew text top-left (firmware centres it) and the sprite editor packed bits without row padding (firmware expects `ceil(w/8)` byte rows).

**Decision:** Rewrite `ui/` in React 19 + TypeScript, Tailwind v4 and shadcn/ui, with TanStack Query for server state and a hash router (the server has no SPA fallback). Previews use a software renderer (`ui/src/lib/render.ts`) that mirrors `Renderer.cpp` and the Adafruit GFX 5×7 font.

**Rationale:** Shared, accessible components; typed API contract; the canvas editors (drag-to-place elements, pixel editor) need component state that vanilla DOM made awkward.

**Consequences:** Larger bundle (~700 KB, fine on a LAN). Set editor saves edits optimistically and debounced; every save bumps affected nodes' config so devices update live. Sprites decode legacy unpadded data and re-encode padded on save.

---

## 2026-10-05: Per-frame duration takes precedence over set frame_time

**Context:** `AnimationEngine::currentFrameDuration()` used the set's `frame_time` whenever it was non-zero, overriding every frame's `duration_ms`. The server defaults `frame_time` to 1000, so most sets played every frame for exactly 1s regardless of the durations set in the editor (a 5s frame showed for 1s).

**Decision:** Frame `duration_ms` wins. `frame_time` is only a fallback for frames without a duration (missing/0 in config), then 1000ms. The Web UI treats `frame_time` as the default duration for new frames and previews use the same rule.

**Consequences:** Requires a firmware reflash to take effect. Sets whose frames all match `frame_time` play the same as before.

---

## 2026-10-05: Brand identity in the Web UI

**Context:** The UI used shadcn defaults with an orange primary, system fonts, a placeholder Lucide icon as the logo and no favicon. A branding set was designed (mark, pixel wordmark, palette, type, favicons).

**Decision:** Adopt the brand palette (Nozzle orange on zinc) with ink text on primary, since white on `#F54900` fails AA contrast. Add `state-*` colour tokens for printer states that differ in lightness as well as hue. Self-host Geist, Geist Mono and Silkscreen via Fontsource rather than Google Fonts, because the server often runs on a LAN without reliable internet. Favicons are the hand-placed 16/32 px pixel marks as PNGs, not a scaled vector.

**Consequences:** Primary buttons now have dark text. Fonts add ~50 KB (latin subsets) to the bundle, loaded on demand.

---

## 2026-10-05: Starter pack replaces EF seed data

**Context:** `AppDbContext` seeded a demo node (placeholder MAC, two displays) and four sprites with empty bitmaps via `HasData`. Fresh installs started with a fake node and blank faces. Changing `HasData` makes EF generate `DeleteData`/`UpdateData` migrations that overwrite seeded rows in existing databases, which users may have edited.

**Decision:** Remove the seed from the model, snapshot and the `InitialCreate`/`AddNodeOnlineTracking` migrations (affects fresh databases only; existing ones have already applied them and keep their data). Ship faces as an embedded `starter-pack.json`, imported on first run when the library is empty, or on demand via `POST /api/starter-pack` / the Groups page button. Import only adds ids that don't exist. New displays get a default assignment mapping each printer state to its starter group. Expressions stay server-side as editable library content; the firmware only gets a built-in boot splash (#26).

**Consequences:** Existing databases keep the old demo rows until deleted by hand. The `°` in temperature values still renders as two glyphs (firmware prints UTF-8 byte by byte).

---

## 2026-10-06: Library edits publish to nodes in batches

**Context:** Every library write bumped the config version of affected nodes and sent `refresh_config`. A few seconds of editing meant dozens of full config downloads and driver re-inits on the ESP32, and nodes wedged until power-cycled (#25).

**Decision:** Split persisting from publishing. Group/set/frame/element writes (and sprite saves, for groups that draw the sprite) only set `groups.pending_publish`. `POST /api/groups/{id}/publish` bumps and refreshes nodes showing the group; the Web UI calls it from a Sync button and 30 s after the last edit, and `PendingPublishSweeper` publishes any group idle for 60 s so edits still land if the tab closes. Structural changes (group rename/delete, displays, assignments) still refresh immediately. `NodeStatusService` serialises sends per socket and coalesces `refresh_config` to one per node per 5 s. Version bumps are saved before the message is sent.

**Consequences:** Nodes lag edits by up to ~60 s unless synced. A node that fetches for another reason (boot, reconnect) gets the latest saved content, published or not.

---

## 2026-10-06: One firmware build per board for ESP32-S3

**Context:** #20 adds ESP32-S3 support for two Waveshare boards: ESP32-S3-Touch-LCD-1.69 (S3R8, 8 MB octal PSRAM, native USB) and ESP32-S3-LCD-1.28 (S3R2, 2 MB quad PSRAM, CH343P USB-UART). PSRAM type and USB serial mode are fixed at build time, and colour panels want a PSRAM frame buffer, so one generic S3 image can't serve both.

**Decision:** One PlatformIO env per board (`esp32s3-ws-lcd169`, `esp32s3-ws-lcd128`) on a shared `esp32s3_base` (16 MB flash, `default_16MB.csv`), with board pins and quirks in `src/config/Board.h`. Release binaries are named `klippyface-firmware-<version>-<env>[-full].bin`, including the classic `esp32dev`. CI builds every env; production releases publish every board, the rolling `dev` pre-release only `esp32dev`.

**Consequences:** The classic firmware's release file names gain an `-esp32dev` suffix. Adding a board means a new env, a `Board.h` block and a `FIRMWARE_TARGETS` entry in `release.yml`.

---

## 2026-10-06: One Arduino_GFX driver for colour TFTs

**Context:** The two Waveshare S3 boards need ST7789 (#21) and GC9A01 (#29) drivers. The existing `Hx8347Driver` already wrapped Arduino_GFX, which supports both panels on SPI. Drawing straight to an SPI panel shows clear-then-draw flicker.

**Decision:** Replace `Hx8347Driver` with one `GfxDriver` for `hx8347`, `st7789` and `gc9a01`, picking the bus (`Arduino_ESP32PAR8` / `Arduino_ESP32SPI`) and panel class from the driver type. SPI panels render into an `Arduino_Canvas` flushed in `show()`, in PSRAM when present, otherwise in internal RAM only if 48 KB stays free, else direct. Panel quirks (IPS, row/column offsets, SPI frequency) come from the bus config. The Web UI gains a `gc9a01` type, SPI offset/IPS fields, and a round preview mask.

**Consequences:** Adding another Arduino_GFX panel is a new `Panel` value plus one constructor line. The HX8347D path is unchanged apart from clearing the screen and switching on the backlight at init; re-verified on hardware after the change.

---

## 2026-10-06: Element size and generated starter packs per display

**Context:** The starter faces were drawn for a 128×64 OLED and text was always GFX size 1, so on 240–320px colour panels faces sat small in a corner and text was unreadable (#32).

**Decision:** Frame elements get a `size` (1–8): GFX text size for text/data values, pixel scale for 1-bit sprites, rendered identically by the firmware and the Web UI. `scripts/starter_pack.py` generates a copy of each base group per display profile (`tft320x240`, `tft240x320`, `tft240x280`, `round240`) using scaled faces in state colours and large centred labels, written into `starter-pack.json` with a `profiles` trigger map. Groups record the `profile` they're drawn for, used for previews. The server picks a profile from a display's driver and size (orientation-strict) and imports that pack on demand when a display is added or "Use starter faces" is clicked.

**Consequences:** No duplicated sprite art: the same sprites serve every size. The base groups stay the hand-edited source of truth; sized packs are regenerated, not edited. Libraries only get sized groups for displays they have.

---

## 2026-10-06: Fake Moonraker replaces the firmware mock build

**Context:** Testing without a printer relied on `esp32dev-mock`, which faked a fixed idle → printing → complete loop inside the firmware and skipped the real WebSocket and JSON parsing entirely. It couldn't show multi-extruder data, partial status updates, Klipper restarts or dropped connections (#35). Moonraker is also moving behind the server (#34), where an in-firmware mock is no help.

**Decision:** Add `tools/FakeMoonraker`, a standalone .NET app that speaks Moonraker's JSON-RPC over `/websocket`, following Klipper's `QueryStatusHelper` (change-only updates every 250 ms, unknown objects as `{}`/`null` rather than errors). Printers are JSON profiles, scripted runs are C# scenarios, and `/_sim/*` endpoints drive it by hand or from tests. Remove `esp32dev-mock` and the `MOONRAKER_MOCK` code (supersedes "Mock mode — #ifdef inside MoonrakerClient.cpp").

**Consequences:** Real nodes, and later the server, test against the real protocol path. Testing without a printer needs a PC on the LAN running the fake, rather than just flashing a mock build.

---

## 2026-10-06: The server relays Moonraker to nodes

**Context:** Every node opened its own WebSocket to Moonraker beside the one it already held to the server, and parsed Moonraker's JSON itself. That meant per-node Moonraker settings in the setup portal, a firmware release for every new data key, and per-node handling of Moonraker's change-only updates — which the firmware got wrong (missing fields read as 0, the subscribe reply's initial state ignored, and `print_stats.progress`, a field Klipper doesn't have, as the progress source) (#34).

**Decision:** The server holds the one Moonraker connection (settings in the database, Printer page in the Web UI), merges updates into a store keyed by data key, and sends each node only the keys its faces bind to plus `print_stats.state`, over the node WebSocket: a full `state` on every hello, then changes. Values are sent raw, and the node formats them by key ending, so number-based renderers (#3, #4) stay possible. `RESPOND MSG="display:…"` is parsed on the server and routed by `node=`. Nodes lose `MoonrakerClient`, `GcodeHandler` and their Moonraker settings, and gain a `server:disconnected` trigger. `print_stats.progress` stays as a key the server derives from `display_status.progress` / `virtual_sdcard.progress`, so existing faces keep working.

**Consequences:** No live printer data on a node while the server is down (it already needed the server to boot). New data keys need no firmware change. Nodes provisioned before this fall back to their saved Moonraker host as the server address, which matches the usual setup of the server running on the printer's host.

---

## 2026-10-06: Printer states for faces come from the server

**Context:** Nodes fired `state:<print_stats.state>`, but Klipper's print state has no idle (`standby`), lumps heating into `printing`, keeps `complete`/`cancelled` until the next print, and doesn't report a Klipper shutdown at all (that's `webhooks.state`), which nodes showed as Moonraker offline (#36).

**Decision:** The server derives `klippyface.state` from `print_stats`, `idle_timeout` and `webhooks` — error, heating (printing with nothing extruded), printing, paused, complete/cancelled until `idle_timeout` reaches `Idle`, busy (G-code running outside a print), idle — and nodes fire `state:*` from it only; raw `print_stats.state` triggers are dropped (the value stays available as a data key). A Klipper shutdown keeps the connection "up" (`KlippyShutdown`) so nodes show `error`. A `state:*` trigger with no group on a display falls back to its default group. The starter pack maps heating to the printing faces.

**Consequences:** The starter faces' `state:idle` fires for the first time, and the complete face clears with Klipper's idle timeout. Anyone wanting raw Klipper states as triggers would need them added back as a separate family.

---

## 2026-10-15: Preheating outside a print shows heating

**Context:** Watching a real printer showed that a preheat before a print (bed and nozzle targets set with no print running) left the face on idle, or on complete after an earlier print, because `print_stats` and `idle_timeout` don't change while a heater is warming up — `M140`/`M104` don't wait.

**Decision:** Outside a print, `klippyface.state` is `heating` while `heater_bed` or any `extruder*` has a target set and is more than 2°C below it. It's checked after printing/paused and before complete/cancelled and busy, so it also covers a preheat for the next print and `M190`/`M109` waits. A heater holding at its target, or one with a lowered target, doesn't count.

**Consequences:** The heating face also shows for a preheat, not only at the start of a print. A heater that can't reach its target keeps the face on heating.

---

## 2026-10-15: A finished print's result stays dismissed

**Context:** On the real printer, turning the motors off (`M84`) after a print left the face on complete, because only `idle_timeout` reaching `Idle` cleared it and `M84` restarts that countdown. And because Klipper keeps `print_stats.state` = `complete` until the next print, any G-code after the timeout (homing, jogging) brought the complete face back.

**Decision:** `PrinterStateStore` remembers when the current complete/cancelled result is dismissed — `idle_timeout` goes `Idle`, or `toolhead.homed_axes` goes empty in a later update than the result (motors turned off; an `M84` in the end G-code arrives with the result and doesn't count). It stays dismissed until `print_stats.state` changes. Fluidd/Mainsail's "clear file" (`SDCARD_RESET_FILE`) already resets `print_stats` to `standby`.

**Consequences:** The dismissal lives in server memory: a server restart while the result is shown brings it back until the next dismissal. A cancel macro that turns the motors off in a separate step after `CANCEL_PRINT_BASE` would dismiss cancelled straight away — not yet checked on a real printer.

---

## 2026-10-15: Screen sleep follows the printer, with a per-node timeout

**Context:** Nodes slept after 5 minutes without a trigger or command (#38). A printer state is only sent as a trigger when it changes, so a long print went dark about 5 minutes in, and the timeout couldn't be changed.

**Decision:** The server sends `klippyface.active` (printing, paused, heating, busy or error) with every node's state, and each node has a `sleep_after_seconds` (default 300, 0 = never) set in the Web UI and sent in its config as `sleep_after_s`. Nodes don't sleep while the printer is active and reachable; the timeout counts from it going to rest. Which states are active is fixed on the server rather than configurable. Waking re-applies the current state's face, and the unused `screen_sleep` group switch is gone.

**Consequences:** A printer left in error (e.g. shut down) keeps its displays on until Klipper restarts. Firmware older than this ignores both the field and the key and keeps its fixed 5 minutes.

---

## 2026-10-16: Unknown nodes register themselves as pending; board presets move to the server

**Context:** A new board only connected once its MAC had been typed in on the Nodes page; the server closed the socket of any unknown MAC (#43). The MAC had to be read off the serial console or setup portal. Board presets lived only in the Web UI, so the server couldn't give a new node a display.

**Decision:** An unknown MAC that connects is added as a `Pending` node. Its socket stays open (so it shows online) but it gets no config, `refresh_config`, printer state or display commands until it's accepted from the Nodes page, which sends `refresh_config` straight away. Reject is a plain delete: a board that's still on reconnects and is pending again, rather than being remembered as blocked. At most 10 nodes can be pending; further new MACs are refused (warning logged at most once a minute) until some are accepted or cleared with **Clear pending**, and paths that aren't a MAC are refused outright, since the endpoint has no authentication. Board presets are defined on the server (`BoardPresets.cs`, `GET /api/boards/presets`), and accepting a node can add a display from one; a board with exactly one preset (the Waveshare S3 boards) gets it by default.

**Consequences:** Anything on the LAN can add up to 10 pending rows. Existing nodes migrate as `Accepted`. Deleting an accepted node now closes its socket, so if it's still on it comes back as pending instead of staying connected to a deleted record. No firmware change: a pending node just never hears back after its hello.

---

## 2026-10-16: Active-tool nozzle keys; the editor's data keys come from the server

**Context:** Faces could only show `extruder.*`, and the editor offered a fixed list with no other tools (#22). On a toolchanger or IDEX the useful number is the tool in use.

**Decision:** The server derives `klippyface.nozzle.temperature`/`.target` and `klippyface.tool` from `toolhead.extruder`, beside its other `klippyface.*` keys; the firmware formats them by key ending, so it needs no change. The editor's key list comes from `GET /api/moonraker/data-keys`, which adds `extruderN.*` per tool only when Moonraker reports more than one extruder. The starter faces use the nozzle key.

**Consequences:** Existing libraries keep `extruder.temperature` (still valid; the starter pack only imports into an empty library). Multi-tool behaviour is tested against the fake Moonraker's `quad` profile, not on hardware.

---

## 2026-10-16: Loaded filament from Spoolman, through Moonraker

**Context:** #23 asked for the loaded filament on the faces, with the data source undecided.

**Decision:** Use Moonraker's `[spoolman]` integration over the existing Moonraker connection: the active spool id from `server.spoolman.get_spool_id`, details through `server.spoolman.proxy`. The server exposes them as `spool.*` keys (name, material, vendor, colour, remaining weight, id), re-read when the active spool changes and every 60 s. No separate Spoolman URL to configure.

**Consequences:** Only Spoolman is supported for now; other filament trackers would need their own source. Remaining weight lags printing by up to a minute plus Moonraker's own reporting interval.

Per-tool spools follow Moonraker's documented multi-tool setup: a `spool_id` variable on each `T<n>` macro, read as `spool.tool<n>.*`. Other setups (Happy Hare, AFC) aren't read; that and the whole multi-tool path are tested against the fake Moonraker only, not hardware.

---

## 2026-10-16: Elements can take their colour from a data key

**Context:** The filament colour (#23) is a value, but elements had only a fixed `color`, and data values draw as text.

**Decision:** Any element can have a `color_key` (e.g. `spool.color`) whose `#RRGGBB` value colours it, with `color` as the fallback. Sprites are 1-bit masks drawn in their element's colour, so a spool sprite in the filament colour needs nothing else; the starter pack gains an `icon_spool` sprite. Monochrome panels ignore the key. The key is a separate field rather than a special `color` value, so older firmware just sees the fixed colour.

**Consequences:** Needs new firmware to show; older firmware draws the fallback colour. A colour key is sent to the node like a bound data key.

---

## 2026-11-16: The server advertises itself over mDNS

**Context:** A node only finds the server through an address typed into the setup portal. A wrong address, an `https://` address, or a server that later gets a new IP from DHCP leaves the node with a black screen and nothing on it to say why (discussion #14, #46). Together with pending nodes, discovery means a new node needs only WiFi details.

**Decision:** The server advertises `_klippyface._tcp` over mDNS/DNS-SD with the `Makaretu.Dns.Multicast.New` library, using the port and TLS setting Kestrel actually listens on and TXT records `ver`, `tls` and `path` (see the API reference). The instance is `Klippyface-<host>` unless configured. Only IPv4 addresses on physical interfaces are advertised, so Docker bridges and VPNs on the same machine don't send nodes to an unreachable address. A UDP broadcast beacon was the alternative: no dependency, but not a standard, no `.local` name, and a broadcast per interface on multi-homed hosts. The library's last release is from 2024; it's small and isolated behind `DiscoveryAdvertiser`, so it can be swapped for a beacon or a hand-written responder if it stops working.

**Consequences:** Works next to Avahi and systemd-resolved on the same host (checked on CachyOS with both running). Doesn't cross VLANs or routed subnets, and needs host networking in Docker, so the manual address stays. Advertised addresses are read once at startup; a server whose own IP changes needs a restart to advertise the new one. Nodes look the server up when no address is saved and after 30 s offline (checked on an `esp32dev`: a stale saved IP switched to the advertised one and fetched its config from it). With more than one server on the network, a node with no saved address takes the first answer, and an offline node can move to another server; typing an address in and keeping that server up avoids both.

---

## 2026-11-16: Docker image and a configurable data directory

**Context:** The docs described a `docker/Dockerfile` that didn't exist, and the one they showed never built the Web UI and mounted a volume the database wasn't written to (#45). Releases also had to be started from inside their folder, or they served no Web UI and wrote the database wherever they were started.

**Decision:** `ServerPaths` picks the content root (working dir if it has `wwwroot`, else the app's folder) and puts `klippyface.db` there unless `KLIPPYFACE_DATA_DIR` or `ConnectionStrings:Klippyface` says otherwise. `docker/Dockerfile` builds the UI and an architecture-neutral publish onto `aspnet:10.0`, non-root, data in `/data`. The compose file defaults to host networking, because mDNS discovery (#46) can't work from a bridge network; a commented ports-only variant turns discovery off. Publishing images to GHCR from CI is split out (#47).

**Consequences:** A release started from outside its folder now uses the database next to the app instead of one in the working directory; anyone who relied on that has to move the file or set `KLIPPYFACE_DATA_DIR`. Checked on amd64 here: UI served, database survives `down`/`up`, the dev kit discovers the container and joins as pending. arm64 isn't verified on hardware. The image is about 400 MB, mostly the .NET base image.

---

## 2026-11-16: Browser flasher on GitHub Pages, with Improv Wi-Fi

**Context:** Flashing meant downloading the right `-full.bin`, opening a third-party flasher and typing in offset `0x0`, then joining the setup hotspot on a phone (#24). A flasher served by the Klippyface server itself (`:5000`) was considered, but Web Serial only works on a secure page (https or `localhost`), and the server is plain http on a LAN address, so it would only work when the board is plugged into the server's own machine.

**Decision:** `flasher/index.html` uses ESP Web Tools and is published to GitHub Pages (https) by `pages.yml` after each successful master release. Release assets can't be fetched cross-site, so the workflow copies the latest release's `-full.bin` images into the site and writes one manifest per board: both Waveshare boards are ESP32-S3, so the chip alone can't pick the image, and the page makes the board an explicit choice. The firmware speaks Improv Wi-Fi over serial (#53) on every boot, so the flasher sets WiFi right after installing and the hotspot step is skipped; the server address stays blank, so discovery finds the server.

**Consequences:** New displays go flash → WiFi in the same page → accept. Chrome/Edge on a desktop only; Firefox, Safari and phones keep the manual `-full.bin` + hotspot route. Pages only updates with a production release, so the flasher always serves the latest release, never dev builds. Improv checked on an `esp32dev` (CP2102); the S3 boards' native USB serial isn't verified on hardware.

---

## Future Ideas (Post-v1.0)

- **Home Assistant integration** — MQTT discovery, trigger display from HA automations
- **Audio alerts** — piezo buzzer for print-complete
- **RGB status LED** — Neopixel integration
- **OTA firmware updates** — via companion server
- **Bluetooth proxy** — ESP32 as BLE sensor for Home Assistant
- **QR code frame type** — render QR codes with printer info
- **WebSocket command channel** — companion server can push commands to nodes
- **Node grouping** — assign the same content to multiple nodes at once
- **Config versioning** — history of config changes, rollback support
- **FQDN Moonraker host support** — extend captive portal to accept hostnames (not just IPs)

## 2026-11-25: Nodes report their chip temperature; faces read it on the node

**Context:** A user asked for each display's internal temperature (discussion #14, #58). Getting it into Klipper or Moonraker is split out (#59, #60).

**Decision:** The firmware reads `temperatureRead()` every 30 s and sends it as `chip_temp_c` in the heartbeat; the server keeps the latest value on the live connection only, not in the database, and the node API shows it as `chip_temperature`. Faces bind `node.chip.temperature`, which the node fills in itself, like `moonraker.connected`, instead of the server relaying a per-node value through the shared printer state. The classic ESP32 sends `chip_temp_c: null` ("not supported", shown as such on the Nodes page) rather than a reading: its sensor is missing on most chips and `temperatureRead()` then returns a fixed 53.3 °C. A missing field means unknown (older firmware), so the two aren't confused.

**Consequences:** No migration, and the value disappears when the node goes offline. On a face, the key shows the node's own chip, so one face shared by several nodes shows each node's value. The reading is the chip, not the air, and is rough; the docs and UI label it as chip temperature. Checked by server tests and firmware builds for all three boards only; neither the `--` on an `esp32dev` nor an S3 reading is verified on hardware yet.

---

## 2026-12-08: The Touch 1.28 board gets its own firmware build

**Context:** The first round board tested on hardware (#29) was the Waveshare ESP32-S3-Touch-LCD-1.28, not the ESP32-S3-LCD-1.28 the `esp32s3-ws-lcd128` build and preset were written for. Chip, PSRAM and USB-UART are the same, but the panel's reset and backlight are on GPIO 14 and 2 instead of 12 and 40, so the screen stayed black until the pins were edited by hand. A second server preset alone would have fixed that, since the server's pins override the firmware's. It would not let the firmware draw before the server has answered (WiFi setup, waiting to be accepted, the boot splash in #26), which needs the panel pins in the firmware. Detecting the variant at boot by probing for the CST816S touch chip on I2C was considered: the chip doesn't answer while asleep, and there is no non-touch board here to check the negative case.

**Decision:** A fourth env, `esp32s3-ws-touch-lcd128`, with its own `Board.h` block and board name, built and released like the others and offered in the flasher. The server has a preset per board name, so accepting a node still fills in the right display. Both round presets stay selectable for any node in the Web UI, which keeps a Touch board on the 0.8.0 `esp32s3-ws-lcd128` firmware usable.

**Consequences:** One more binary per release and CI build, and the user has to pick the right round board in the flasher; the wrong one gives a black screen, fixed by picking the other preset or reflashing. `Board.h` still holds bus fallbacks only: the built-in default display (driver, pins, size) each Waveshare build needs for pre-config screens comes with #26. The Touch board's display is verified on hardware, first with these pins on the 0.8.0 `esp32s3-ws-lcd128` build and then on the new build; the touch panel and the non-touch board's pins are not.

---

## 2026-12-08: Brightness is node × display, worked out by the server

**Context:** Screens could only be fully on or off. A node can drive more than one display, so brightness is wanted for the node as a whole and for each display within it.

**Decision:** `nodes.brightness` and `node_displays.brightness`, both 0-100 %. The server multiplies them and sends one `brightness` per display in the node config (node 50, display 50 → 25), so the firmware only applies a number. A node's only display follows the node's value alone, and the Web UI disables that display's slider. The display's value has its own endpoint so saving the display dialog can't reset it. Firmware dims a `bl` pin by PWM and the SH1106 by contrast; a panel without a backlight pin (the HX8347D shield) can't dim.

**Consequences:** Brightness is not part of what decides a driver rebuild, so a change doesn't blink the screen. It travels as a config push, limited to one per node per 5 s, so the sliders save on release rather than while dragging. Older firmware ignores the field. Presets' `dimBrightness` (#2) is still not applied; when it is, it should be a third factor in the same product.

---

## 2026-12-08: Dim sleep and wake by touch or button

**Context:** Sleeping screens could only turn fully off, and only the printer or a macro could wake them. Two boards have a touch panel the firmware never used.

**Decision:** `nodes.sleep_mode` (`off` or `dim`) and `nodes.sleep_brightness`. A dimmed screen keeps rendering and the node fires its own trigger, `screen:sleep`, so a sleepy face is an ordinary trigger mapping rather than a special case; the starter packs map theirs. Touch wake watches only the touch chip's interrupt pin, set per board in `Board.h`: no I2C driver, no coordinates, and no clash with a display wired to other I2C pins. A short press of BOOT wakes too, on every board; the 3 s hold stays a factory reset.

**Consequences:** Touch is a wake signal only; gestures or buttons on screen would need a real touch driver. If a board's touch chip only raises its interrupt for gestures, taps won't wake it until the chip is configured over I2C. Existing displays don't get the `screen:sleep` mapping until it is picked on the node page or the starter faces are re-applied. Touch wake is set up for the Touch 1.28 only.

---

## 2026-12-08: Long data values scroll; filament used in metres and grams

**Context:** A spool name ("High Speed Artic White") is wider than a 240 px panel at a readable size, and ran off the edge or wrapped. Klipper reports filament used only in millimetres.

**Decision:** A `datavalue` wider than its line scrolls a window of whole characters through it, stepping every 300 ms, with no clipping needed from the driver. On a round panel the line is the chord inside the circle at the text's rows, less a margin. Only data values scroll: their length isn't known when the face is drawn, while fixed text is the author's to size, and keeps wrapping as before. The server adds `klippyface.print.used_length` (metres) and `klippyface.print.used_weight` (grams, from the active spool's diameter and density, which become `spool.diameter` / `spool.density`).

**Consequences:** A frame with a scrolling value is redrawn about three times a second. The Web UI preview uses short sample values and doesn't scroll. Used weight follows the active spool, so on a multi-tool print it weighs everything as that spool's filament.

---

## 2026-12-08: Generic ESP32-C3 boards get a build

**Context:** ESP32-C3 SuperMini boards are small and cheap, and drive the same SH1106 and GC9A01 displays, but no build targeted the C3. It is a single-core RISC-V chip, so `displayTask`, pinned to core 1, was never created; its BOOT button is GPIO9, not GPIO0; and the GFX library has no 8-bit parallel bus for it.

**Decision:** One `esp32c3` env (`esp32-c3-devkitm-1`, 160 MHz, dio flash, USB CDC serial) for every generic C3 board instead of one per board: they have no built-in display, so there are no panel pins to put in `Board.h`. Its fallbacks are I2C on 5/6, avoiding the C3's usual 8/9 (BOOT and, on the SuperMini, the LED), and SPI on the C3's FSPI pins (MOSI 7, SCLK 4, MISO 2). `displayTask` is pinned to the last core, which is still core 1 on the other chips. The parallel bus is compiled only for ESP32/S2/S3 and logs an error elsewhere. CI and releases build it; dev builds don't. The server gets two presets for the board name, `esp32c3-sh1106` and `esp32c3-gc9a01`, with the pins the SuperMini was tested with.

**Consequences:** One more binary per release. With two presets the server can't pick one, so accepting a C3 asks which display it has, as for the classic ESP32. There is no flasher entry yet, so a C3 is flashed with the `-full.bin`. Verified on a SuperMini with an SH1106 OLED and a GC9A01 round module (one without a backlight pin, so the GPIO0 dimming is untested); Improv over the C3's native USB serial is not.

---

## 2026-12-09: Built-in status screen, and the server says goodbye

**Context:** A node drew nothing until the server's config arrived, so a board that couldn't join WiFi or find the server was a black screen, and the only way to tell why was a serial log. A user's third board would not stay on WiFi and there was nothing to go on (#26).

**Decision:** Each Waveshare build carries its panel in `Board.h` and draws a built-in status screen from boot: setup, WiFi (with the reason for the last failure, from the disconnect code), looking for the server, waiting to be accepted, loading. The server tells a pending node it is pending (`node_status`), and tells every node when it is stopping on purpose (`server_shutdown`). With a config loaded, the status screen takes over after 30 s offline unless the display has a face mapped for that state; after `server_shutdown` the screens just turn off. The status screen dims at 5 minutes and turns off at 15, on fixed timers, on every board; touch or BOOT brings it back. Only the panel's rotation is kept in NVS; caching the whole display config is left for later.

**Consequences:** The first config rebuilds the panel driver, so there is one blink between the status screen and the first face. `esp32dev` still shows nothing before its config, because its display is wired by the user. A node that reboots while the server is down has forgotten the goodbye and shows "no server" until its timers turn it off. A lost WiFi or server no longer wakes sleeping screens. New firmware on an older server can't tell pending from slow, and says "Loading faces" with a hint. A hard-killed server looks like a crash, which is what it is.

---

## 2026-12-09: Several printers, one per node

**Context:** The server held one Moonraker connection, so a second printer meant a second Klippyface server (#66). Amends "The server relays Moonraker to nodes" (2026-10-06).

**Decision:** The single `MoonrakerSettings` row becomes a `Printers` table, and `PrinterManager` runs a `MoonrakerService` with its own `PrinterStateStore` per printer. Each node follows one printer (`Node.PrinterId`), picked on its page or when accepting it. All of a node's displays follow it, since the firmware keeps one printer state, one sleep timer and one `moonraker.connected` flag per node. A node with no printer, or whose printer was deleted, follows the default: the oldest printer. That way an upgraded install (whose saved connection becomes "Printer") and a single-printer setup need no extra step. Moving a node sends it the new printer's `moonraker_status` and a full `state`, which the firmware already treats as a fresh start, so there's no firmware change and no config push. `RESPOND MSG="display:…"` without `node=` goes to the nodes of the printer that printed it; `node=` reaches the named node whatever its printer. The editor's data keys are every printer's keys, since faces are shared.

**Consequences:** One display per printer on a node with two screens isn't possible; it would need per-display state in the firmware. Deleting the default printer makes the next-oldest the default, which moves every node without a pick. Macros that relied on `display:` without `node=` reaching nodes watching other printers must name the node now.

---

## 2026-12-09: The flasher installs the firmware in parts, so an update keeps settings

**Context:** The flasher wrote each board's merged `-full.bin` at `0x0`. That image is flat, so it also covered the settings (NVS, `0x9000`–`0xe000`) with blank bytes: every flasher update reset WiFi, the display's name and the server address, even with "erase" declined (#55). Publishing the bootloader, partition table and `boot_app0` as extra release assets was considered, at fifteen more files per release.

**Decision:** `scripts/build_flasher_site.sh` cuts the `-full.bin` it already downloads into bootloader, partition table, `boot_app0` and app, and each manifest lists them at their own offsets (bootloader at `0x1000` on the classic ESP32, `0x0` on the S3 and C3), leaving the settings area out. The release workflow and its assets are unchanged. The script refuses an image whose bootloader, partition table or app isn't where it expects, or that has data in the settings area. The page tells ESP Web Tools that firmware reporting itself as "Klippyface" over Improv, on the chip the picked board uses, is the same firmware as the manifest's "Klippyface (board)", so a board that already runs it is offered Update, which never erases, in place of Install. With the wrong chip picked the dialog offers Install, and ESP Web Tools refuses the chip before erasing anything; the two round 1.28" boards share a chip and can't be told apart this way. The ESP32-C3 build gets a flasher entry at the same time (#68).

**Consequences:** Updating from the browser keeps a board's settings; erase on a first install still gives a clean board. `boot_app0` is still written on every install, which points the board back at the first app slot: that has to stay once OTA updates use the second slot (#69). The layout is assumed to be the same in every partition table in use; a table that moves NVS or the app needs the script changed, and the checks fail the build until then. The parts were checked byte for byte against the 0.10.0 release images for all five boards. Update detection needs firmware with Improv (0.8.0 or later); older boards get Install and keep their settings by leaving erase unticked. An update was verified on a Touch 1.28 (0.9.0 build to 0.10.0) and on a classic ESP32 DevKit, whose bootloader offset differs (0.8.0 build to 0.10.0): both were offered Update and came back on WiFi with their names. Not verified on hardware: a first install with erase, and the C3 through the flasher at all.

---

## 2026-12-11: Temperature and target in one value is a data key, not an element option

**Context:** Showing a heater's actual and target temperature meant two data values side by side, which drift apart as the digits change (#4). The issue left the shape open: an option on the data value, or a new element type.

**Decision:** A key ending `.temps` (`klippyface.nozzle.temps`, `extruder.temps`, `extruderN.temps`, `heater_bed.temps`) is resolved by the firmware from that heater's `.temperature` and `.target`: `210/220°C`. The target is left out while the heater is off (target 0), so an idle printer reads `25°C`, and reads `--` when it's missing. The server never has a value for the key; `DataKeyCatalog` offers it in the editor and `NodeStateRelay` sends the two keys behind it. The format already follows the key's ending (`.temperature`, `_weight`, `progress`), and the node already has keys it fills in itself (`moonraker.connected`, `node.chip.temperature`), so this needs no new element field, no database migration and nothing in the inspector.

**Consequences:** The `.temps` ending is part of the contract from here on. Firmware before 0.11.0 shows `--` for these keys and is otherwise unaffected. The text gets shorter when the heater turns off, so the value's width still changes then; it stays centred on its X/Y. There is no per-element choice of separator or of always showing the target: that would be the element option this avoids.

---

## 2026-12-11: Bars are one element, straight or arc, with their own rasteriser

**Context:** Progress could only be shown as text (#3). The issue asked for a straight bar; a ring around a round panel, a gauge and segmented bars were wanted too. Elements so far have only a position and a size.

**Decision:** One `bar` element with a shape: `line` (width, height) or `arc` (radius, thickness, start and end angle clockwise from the top), plus optional segments with a gap and an optional track colour for the unfilled part. Its value is a data key read as 0–1. The shape is one JSON object: `FrameElement.BarConfig` on the server (one column, like a display's `BusConfig`), the element's `bar` in the node config. Both shapes are drawn by our own code (`src/display/Bar.cpp`, mirrored in `ui/src/lib/bar.ts`): Adafruit GFX has no arcs and Arduino_GFX's use floats, and the preview has to match the panel. It works in whole numbers only: the value in thousandths, angles in whole degrees from a 91-entry sine table, a pixel's angle found by comparing cross products. A monochrome panel can't show two colours, so there the track is a one-pixel outline. Firmware draws an element type it doesn't know as text, so the firmware now sends the config contract it reads (`&contract=2`) and the server leaves bars out below that.

**Consequences:** A new element type, a migration (`AddElementBarConfig`) and a new request parameter. An arc fills in whole degrees: 360 steps on a full ring, fewer on a short arc. Only 0–1 values fit; a temperature against its target needs a maximum, left for later. A display on firmware before 0.12.0 doesn't get bars at all, so a face that is only a bar shows blank there. New bar options go in the JSON object without another migration; firmware that doesn't know one ignores it. Future element types raise the contract number the same way.

---

## 2026-12-11: Image sprites are fetched when a face needs them

**Context:** Sprites were 1-bit, coloured by their element, so a face couldn't show a picture (#72). A full-screen 240×240 picture in the panel's 16-bit colour is 115 KB; every sprite travels in the config, which is parsed as one JSON document, and a node keeps every sprite its faces use.

**Decision:** A second kind of sprite, an image (`Sprite.Format` `rgb565`): 16-bit colour, any size up to 480 a side, with on/off transparency as a 1-bit mask after the pixels. Images are imported in the browser, which scales, crops and converts them, so the server stores what the node will hold. A node's config only refers to an image, with its size and a version that follows its pixels (config contract 3). The firmware's `ImageStore` fetches the bytes the first time a face draws the image, on a task of its own, and keeps them until another image needs the room. Firmware before contract 3 gets the image dithered to a 1-bit sprite in its config; a monochrome panel dithers it when drawing. A sprite's format is fixed when it is created. A palette format, for hand-drawn colour art, was considered first and set aside: the request was photos.

**Consequences:** Memory follows the faces on screen, not the library, and the config stays small. A face shows without its image for a moment the first time, and not at all while the server can't be reached and the image isn't already held: faces for a lost server or WiFi shouldn't rely on one. Images don't survive a reboot; caching them in flash is left for later. A board without PSRAM is limited to about 40 KB of images, a picture of roughly 140×140. The pixel editor stays 1-bit: an image can be replaced, not edited. Drawing goes pixel by pixel through the driver, which is fine into a frame buffer and slow straight to a panel; a faster path can come if it's needed.

---

## 2026-12-14: Time left and done-at are server keys, one per estimate; the format is on the element

**Context:** Faces should show how long a print has left, written as the face needs ("11 hours, 32 minutes", "11h 32m", "11:32"), and when it will be done. Remaining time can be worked out three ways (the slicer's estimate, progress so far, or a blend), each wrong in its own way, and the choice should be made in the editor.

**Decision:** The server works out time left (seconds, rounded up to the minute) and done-at (minutes past its local midnight) in `PrinterStateStore`, as six derived keys: `klippyface.print.remaining`, `…_slicer`, `…_progress`, and the same for `klippyface.print.finish`. Choosing a method is choosing a key, like choosing a heater; the server sends a node only the keys its faces use. The blend weights the slicer's estimate by what is left to print and the progress estimate by what is done. Done-at comes from the server because nodes don't know the time of day. How a time is written is a new element field, `format`, set in the inspector and applied by the firmware (`formatDuration`, `formatTimeOfDay`) and the preview (`lib/timeFormat.ts`) the same way; with none set, the key decides. Config contract 4; older firmware isn't sent these data values, since it would show seconds as a bare number.

**Consequences:** A migration (`AddElementFormat`) and one more element field, which later formats (dates, other units) can use. Six keys in the editor's Time group rather than a method option on the element. Nodes hear of a time once a minute, so a time on screen can be up to a minute behind. Done-at follows the server's time zone. Elapsed time (`print_stats.print_duration`) takes the same formats. The slicer's estimate is read once per file, from Moonraker's metadata; a file Moonraker has none for has no slicer estimate, and the blend uses progress alone.

---

## 2026-12-14: Dev pre-releases carry the Waveshare boards' firmware, not the DevKit's

**Context:** The rolling `dev` pre-release carried only the classic `esp32dev` firmware. The DevKit is a developer's board, flashed from a local build; the people testing dev builds without building firmware themselves (multi-tool and Spoolman on a Waveshare 1.69) had nothing to flash.

**Decision:** Dev pre-releases build `esp32s3-ws-lcd169`, `esp32s3-ws-lcd128` and `esp32s3-ws-touch-lcd128` (`"dev": true` in `FIRMWARE_TARGETS` in `release.yml`), and no longer `esp32dev`. The C3 stays out. Production releases still carry every board, and CI still compiles every board on every pull request and push.

**Consequences:** Three firmware jobs per push to `develop` instead of one; they run side by side, and Actions on a public repository cost nothing. A dev build for the DevKit has to be built locally.

---
