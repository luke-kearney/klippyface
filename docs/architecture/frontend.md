---
title: Web UI Architecture
type: reference
stable: true
---

# Web UI Architecture

React + TypeScript single-page app built with Vite and served by the .NET server from `server/wwwroot`.

## Stack

- **Build tool:** Vite (outDir → `../server/wwwroot`, dev proxy `/api` → `:5000`)
- **Language:** TypeScript (strict), React 19
- **Styling:** Tailwind CSS v4 + shadcn/ui components (Radix primitives), dark theme
- **Branding:** Nozzle orange (`#F54900`, `#FF6900` in dark) on zinc, with ink (not white) text on primary. Printer-state colours as `state-*` tokens. Fonts are self-hosted via Fontsource: Geist (UI), Geist Mono (`font-mono`), Silkscreen (`font-pixel`). Logo mark and pixel wordmark in `components/Logo.tsx`; favicons in `ui/public/`
- **Server state:** TanStack Query (`src/hooks/queries.ts`)
- **Routing:** React Router, hash-based (`#/nodes`, …) — the server has no SPA fallback
- **Toasts:** sonner

## Directory Layout

```
ui/
├── index.html
├── vite.config.ts
├── components.json              # shadcn/ui config (`npx shadcn add <name>`)
└── src/
    ├── main.tsx                 # Providers: QueryClient, Router, Tooltip, Toaster
    ├── router.tsx               # Route table
    ├── index.css                # Tailwind + theme tokens, brand palette, fonts
    ├── lib/
    │   ├── api.ts               # Typed REST client; snake_case ↔ camelCase key conversion
    │   ├── boards.ts            # Helpers for the board presets served by GET /api/boards/presets
    │   ├── types.ts             # Mirrors server/Models
    │   ├── render.ts            # Software renderer mirroring firmware Renderer.cpp
    │   ├── bar.ts               # Bar elements, mirroring firmware Bar.cpp
    │   ├── timeFormat.ts        # Time formats for data values, mirroring firmware Config.cpp
    │   ├── utils.ts             # cn() class merging
    │   ├── font5x7.ts           # Adafruit GFX classic font (same glyphs as the device)
    │   └── sprite.ts            # 1bpp encode/decode (row stride ceil(w/8), MSB-left), image import, groupByFolder
    ├── hooks/
    │   ├── queries.ts           # Query hooks + useApiMutation (toast on error)
    │   └── useSetDocument.ts    # Optimistic, debounced-save model for the set editor + node sync (publish)
    ├── components/
    │   ├── ui/                  # shadcn/ui primitives (generated)
    │   ├── AppLayout.tsx        # Sidebar nav + device list
    │   ├── common.tsx           # PageHeader, EmptyState, ConfirmDelete, InlineDescription, badges…
    │   ├── Logo.tsx             # Logo mark and pixel wordmark
    │   ├── RenameIdDialog.tsx   # Change a sprite or group id
    │   ├── DisplayPreview.tsx   # FrameCanvas, SetPlayer, display profiles
    │   ├── DisplayDialog.tsx    # Display wiring editor (I²C / SPI / parallel pins), board presets
    │   ├── PixelEditor.tsx      # Sprite drawing canvas (pencil/eraser/fill/line/rect/text, placeable mirror lines, reference overlay)
    │   ├── SpriteThumb.tsx
    │   └── editor/              # Set editor: EditorCanvas, Toolbox, Inspector, Filmstrip
    └── pages/                   # One component per route
```

## Rendering previews

`lib/render.ts` reproduces what the panel draws so previews are pixel-accurate:

- Text and data values use the GFX 5×7 font at size 1 (6×8 cells) and are **centred** on x/y, as in `Renderer.cpp`. Text is converted to CP437 glyphs the same way as the firmware's `toFontText()` (`render.ts` mirrors its table), so `°` is one glyph and characters the font lacks show as `?`, just like on the device.
- Data values show sample readings (`DATA_KEYS`), matching `PrinterState::resolve` formats.
- Sprites are drawn top-left at x/y.
- SH1106/SSD1306 are treated as monochrome: any non-black colour lights the pixel.

## Set editor

`#/groups/:groupId/sets/:setId` is a canvas editor: drag elements to move them (snapping to the panel centre/edges and other elements' edges and centres; toggle with the magnet, hold Alt to bypass), drop sprites from the palette, arrow keys nudge (Shift = 8px), Delete removes, Ctrl+D duplicates, Ctrl+C copies the selected layer and Ctrl+V pastes it onto the frame being shown (kept in the browser, so it works across frames, sets, groups and tabs), Space plays, `[`/`]` step frames. The filmstrip reorders frames by drag. Elements have a size: font scale for text and data values (1–8×), pixel scale for sprites (1–4×). A sprite or image can also be any width and height: drag a handle on the canvas, which keeps its shape unless Shift is held, or type them in the inspector. A group's "Designed for" profile sets its preview size on the group pages and the editor's starting display profile. The left sidebar (`Toolbox`) lists the frame's layers front-most first, named for what they show: drag a row by its grip to change what is drawn over what. Its edge drags to resize it, and its sprite palette filters by name and folds by folder; the width and what is folded are kept in the browser. A bar is only grabbed where it's drawn, so what sits inside a ring stays reachable. Onion skin overlays the previous frame by default; its picker can switch to the next frame or pin any frame in the group (marked in the filmstrip).

Edits are applied locally first and saved in the background (`useSetDocument`, 350 ms debounce per entity). Saves don't reach nodes on their own: the header shows *Saved · displays sync in Ns*, and the group is published (nodes refresh) 30 s after the last save, on **Sync now** / Ctrl+S, or when leaving the editor (closing the tab publishes via `sendBeacon`; the server also publishes groups idle for 60 s). The group page shows a banner while a group has unsynced edits.

## Routes

| Hash | View |
|------|------|
| `#/nodes` | Node list (with each node's printer once there are several); accepting a pending node can pick its printer |
| `#/nodes/{id}` | Node details (including the printer it follows, shown once there are several), displays, assignments (with live preview) |
| `#/groups` | Groups with animated thumbnails, in folders (drag between them), with a search box and a filter by the display they're drawn for |
| `#/groups/{id}` | Sets in a group |
| `#/groups/{gid}/sets/{sid}` | Set editor |
| `#/sprites` | Sprite library: folder sections (drag cards between them), search. 1-bit sprites only |
| `#/images` | Image sprites: import a picture (scale, crop or fit, dither, PNG transparency kept), edit, replace, delete. `lib/image.ts` converts to the display's 16-bit colour, so the preview is what the panel draws |
| `#/sprites/{id}` | Pixel editor; folder, description and ID rename; mirror lines and a reference sprite overlay in the side panel |
| `#/presets` | Presets |
| `#/printers` | One section per printer (default first): name, Moonraker host/port/TLS/API key, status, subscribed objects, live values (opened on demand); add and delete printers. `#/printer` redirects here |

## Dev Workflow

```bash
# Terminal 1: .NET server
cd server && dotnet run

# Terminal 2: Vite dev server (HMR)
cd ui && npm run dev            # → http://localhost:5173

# Type-check / production build
cd ui && npm run typecheck
cd ui && npm run build          # → server/wwwroot, served by dotnet run
```
