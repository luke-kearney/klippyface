---
title: Data Model
type: reference
stable: true
---

# Data Model (SQLite)

## Entity Relationship Diagram

```
printers ←── nodes ──→ node_displays ──→ assignments
                │                            │
                └── node_presets ────── presets

groups ──→ sets ──→ frames ──→ frame_elements
                                   │
                                   └── (references sprites by ID)
```

## Schema

### Nodes

```sql
CREATE TABLE nodes (
    id                  TEXT PRIMARY KEY,
    mac_address         TEXT NOT NULL UNIQUE,
    friendly_name       TEXT NOT NULL DEFAULT '',
    description         TEXT NOT NULL DEFAULT '',
    status              TEXT NOT NULL DEFAULT 'Accepted', -- 'Pending' for unknown MACs that connected, until accepted
    last_seen           TEXT,                            -- set by WS heartbeat
    last_config_version INTEGER NOT NULL DEFAULT 0,      -- bumped on admin edits
    board               TEXT NOT NULL DEFAULT '',        -- firmware build env from hello, e.g. esp32s3-ws-lcd169
    firmware_version    TEXT NOT NULL DEFAULT '',        -- fw_version from hello
    sleep_after_seconds INTEGER NOT NULL DEFAULT 300,    -- screen sleep while the printer rests; 0 = never
    sleep_mode      TEXT NOT NULL DEFAULT 'off',         -- asleep: 'off' or 'dim'
    sleep_brightness INTEGER NOT NULL DEFAULT 5,         -- % a sleeping screen dims to in 'dim' mode
    brightness      INTEGER NOT NULL DEFAULT 100,        -- % for every screen on the node
    printer_id      TEXT REFERENCES printers(id) ON DELETE SET NULL, -- printer it shows; NULL = the default (oldest) printer
    created_at          TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at          TEXT NOT NULL DEFAULT (datetime('now'))
);
```

### Displays

```sql
CREATE TABLE node_displays (
    id              TEXT PRIMARY KEY,
    node_id         TEXT NOT NULL REFERENCES nodes(id) ON DELETE CASCADE,
    label           TEXT NOT NULL DEFAULT '',
    driver_type     TEXT NOT NULL,               -- "sh1106", "hx8347", "st7789", "gc9a01" (+ "ssd1306", "ili9341": no firmware driver yet)
    bus_type        TEXT NOT NULL DEFAULT 'i2c',
    bus_config      TEXT NOT NULL DEFAULT '{}',
    width           INTEGER NOT NULL DEFAULT 128,
    height          INTEGER NOT NULL DEFAULT 64,
    rotation        INTEGER NOT NULL DEFAULT 0,
    sort_order      INTEGER NOT NULL DEFAULT 0,
    brightness      INTEGER NOT NULL DEFAULT 100          -- % of the node's brightness
);
```

### Assignments

```sql
CREATE TABLE assignments (
    id              TEXT PRIMARY KEY,
    node_id         TEXT NOT NULL REFERENCES nodes(id) ON DELETE CASCADE,
    display_id      TEXT NOT NULL REFERENCES node_displays(id) ON DELETE CASCADE,
    default_group   TEXT NOT NULL DEFAULT 'idle',
    triggers_json   TEXT NOT NULL DEFAULT '{}',
    active_preset   TEXT REFERENCES presets(id),
    UNIQUE(node_id, display_id)
);
```

### Groups

```sql
CREATE TABLE groups (
    id          TEXT PRIMARY KEY,
    label       TEXT NOT NULL,
    description TEXT NOT NULL DEFAULT '',
    profile     TEXT NOT NULL DEFAULT '',          -- display profile the faces are drawn for (UI previews); '' = 128x64 OLED
    folder      TEXT NOT NULL DEFAULT '',          -- folder the Web UI files the group under; '' = unfiled. Never sent to nodes
    sort_order  INTEGER NOT NULL DEFAULT 0,
    created_at  TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at  TEXT NOT NULL DEFAULT (datetime('now')),  -- also bumped by edits to its sets/frames/elements
    pending_publish INTEGER NOT NULL DEFAULT 0          -- edited since nodes were last refreshed
);
```

### Sets

```sql
CREATE TABLE sets (
    id          TEXT PRIMARY KEY,
    group_id    TEXT NOT NULL REFERENCES groups(id) ON DELETE CASCADE,
    label       TEXT NOT NULL,
    description TEXT NOT NULL DEFAULT '',
    sort_order  INTEGER NOT NULL DEFAULT 0,
    loop_count  INTEGER NOT NULL DEFAULT 1,      -- 0 = loop forever
    frame_time  INTEGER NOT NULL DEFAULT 1000    -- default ms for new frames; firmware fallback when a frame has no duration_ms
);
```

### Frames

```sql
CREATE TABLE frames (
    id          TEXT PRIMARY KEY,
    set_id      TEXT NOT NULL REFERENCES sets(id) ON DELETE CASCADE,
    sort_order  INTEGER NOT NULL DEFAULT 0,
    duration_ms INTEGER NOT NULL DEFAULT 1000,
    bg_color    TEXT NOT NULL DEFAULT '#000000'
);
```

### Frame Elements

```sql
CREATE TABLE frame_elements (
    id          TEXT PRIMARY KEY,
    frame_id    TEXT NOT NULL REFERENCES frames(id) ON DELETE CASCADE,
    sort_order  INTEGER NOT NULL DEFAULT 0,
    type        TEXT NOT NULL CHECK(type IN ('text','sprite','datavalue','bar')),
    value       TEXT NOT NULL DEFAULT '',
    label       TEXT NOT NULL DEFAULT '',
    color       TEXT NOT NULL DEFAULT '#FFFFFF',
    color_key   TEXT NOT NULL DEFAULT '',          -- data key with a #RRGGBB value that colours it instead, e.g. spool.color
    x           INTEGER NOT NULL DEFAULT 0,
    y           INTEGER NOT NULL DEFAULT 0,
    size        INTEGER NOT NULL DEFAULT 1,          -- 1–8: font scale for text/datavalue, pixel scale for sprites
    width       INTEGER NOT NULL DEFAULT 0,          -- sprites and images: drawn at this size when both are set;
    height      INTEGER NOT NULL DEFAULT 0,          -- 0 = own size x size
    bar_config  TEXT NOT NULL DEFAULT '{}',          -- a bar's shape as JSON: shape, w/h or radius/thickness/start/end, segments, gap, bg
    format      TEXT NOT NULL DEFAULT ''             -- datavalue times: duration_long/_short/_upper/_clock, time_24h/_12h; '' = by key
);
```

### Sprites

```sql
CREATE TABLE sprites (
    id          TEXT PRIMARY KEY,
    label       TEXT NOT NULL,
    folder      TEXT NOT NULL DEFAULT '',          -- free-text; '' = unfiled
    description TEXT NOT NULL DEFAULT '',
    width       INTEGER NOT NULL,
    height      INTEGER NOT NULL,
    format      TEXT NOT NULL DEFAULT '',          -- '' = 1-bit sprite; 'rgb565' = image (16-bit colour, optional mask); fixed at creation
    data_base64 TEXT NOT NULL,
    created_at  TEXT NOT NULL DEFAULT (datetime('now'))
);
```

### Presets

```sql
CREATE TABLE presets (
    id              TEXT PRIMARY KEY,
    label           TEXT NOT NULL,
    conditions_json TEXT NOT NULL DEFAULT '{}',
    overrides_json  TEXT NOT NULL DEFAULT '{}',
    created_at      TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE TABLE node_presets (
    node_id     TEXT NOT NULL REFERENCES nodes(id) ON DELETE CASCADE,
    preset_id   TEXT NOT NULL REFERENCES presets(id) ON DELETE CASCADE,
    enabled     INTEGER NOT NULL DEFAULT 1,
    PRIMARY KEY (node_id, preset_id)
);
```

### Printers

One row per Moonraker instance the server connects to. The oldest (`CreatedAt`, then `Id`) is the default printer, followed by nodes with no `printer_id`. An empty `Host` means not set up yet. The `AddPrinters` migration turned the old single `MoonrakerSettings` row into a printer named "Printer".

```sql
CREATE TABLE Printers (
    Id          TEXT PRIMARY KEY,
    Name        TEXT NOT NULL,
    Host        TEXT NOT NULL,
    Port        INTEGER NOT NULL,           -- 7125 by default
    UseTls      INTEGER NOT NULL,           -- wss:// when 1
    ApiKey      TEXT NOT NULL,              -- sent as X-Api-Key; '' = none
    CreatedAt   TEXT NOT NULL,
    UpdatedAt   TEXT NOT NULL
);
```
