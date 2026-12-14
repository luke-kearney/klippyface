// Mirrors server/Models/*.cs. The server speaks snake_case JSON; api.ts converts keys
// to camelCase on the way in and back on the way out. Fields ending in `Json` hold
// JSON strings and are never key-converted.

export interface Node {
  id: string
  macAddress: string
  friendlyName: string
  description: string
  /** Unknown boards that connect are added as 'pending' and get nothing until accepted. */
  status: NodeStatus
  createdAt: string
  updatedAt: string
  lastSeen: string | null
  lastConfigVersion: number
  /** Firmware build env from the node's last hello, e.g. 'esp32s3-ws-lcd169'; '' if unknown. */
  board: string
  firmwareVersion: string
  /** The firmware is an older release than the server (a dev build counts as its release). */
  firmwareUpdateAvailable: boolean
  /** Seconds without a trigger or command before the screens sleep while the printer rests; 0 = never. */
  sleepAfterSeconds: number
  /** What sleeping screens do: turn off, or dim to `sleepBrightness`. */
  sleepMode: 'off' | 'dim'
  /** Brightness a sleeping screen dims to, 1-100 %. */
  sleepBrightness: number
  /** Brightness of every screen on the node, 0-100 %; each display's own brightness scales within it. */
  brightness: number
  /** The printer the node shows; absent (or null) follows the default printer. */
  printerId?: string | null
  isOnline: boolean
  /** Chip temperature in °C from the last heartbeat; null while offline or on boards without a usable sensor. */
  chipTemperature: number | null
  /** False when the node reports its chip has no usable temperature sensor (classic ESP32); null when unknown. */
  chipTemperatureSupported: boolean | null
  /** Why the node couldn't load its last config ("parse: InvalidInput", "too large: 134000 bytes"); absent when it loaded. */
  configError?: string | null
  /** Size of the config this node is sent, in bytes. Only on a single node (GET /api/nodes/{id}). */
  configBytes?: number | null
  /** About the largest config its board can load, in bytes. Only on a single node. */
  configLimitBytes?: number | null
  /** What is wrong with that size for its board, if anything. Only on a single node. */
  configWarning?: { level: 'error' | 'warning'; message: string } | null
  /** Free memory from the node's last heartbeat, in bytes; absent while offline. PSRAM is the extra RAM some boards have. */
  memory?: { heapFree: number; heapTotal?: number | null; psramFree?: number | null; psramTotal?: number | null } | null
  displays?: NodeDisplay[]
  assignments?: Assignment[]
}

export type NodeStatus = 'accepted' | 'pending'

/** GET /api/version: what this server runs, and the newest release it knows of. */
export interface ServerVersion {
  /** With a dev build's suffix, e.g. '0.9.0+1a2b3c4'. */
  version: string
  release?: string
  /** False when the server is set not to ask GitHub. */
  updateCheck: boolean
  latest?: string
  latestUrl?: string
  updateAvailable: boolean
}

/** A data key the editor offers, from any of the printers (GET /api/printers/data-keys). */
export interface DataKey {
  key: string
  label: string
  /** Heading it's listed under, e.g. 'Nozzle', 'Tools'. */
  group: string
}

/** A known board + display combination, served by the server. */
export interface BoardPreset {
  id: string
  label: string
  /** Firmware build env this preset is for, matching `Node.board`. */
  board: string
  driverType: DriverType | string
  busType: BusType | string
  width: number
  height: number
  rotation: number
  /** JSON, as on `NodeDisplay`. */
  busConfig: string
}

export type DriverType = 'sh1106' | 'ssd1306' | 'st7789' | 'gc9a01' | 'ili9341' | 'hx8347'
export type BusType = 'i2c' | 'spi' | 'parallel8'

export interface NodeDisplay {
  id: string
  nodeId: string
  label: string
  driverType: DriverType | string
  busType: BusType | string
  busConfig: string
  width: number
  height: number
  rotation: number
  sortOrder: number
  /** 0-100 %, as a share of the node's brightness. Ignored while it's the node's only display. */
  brightness: number
}

export interface Assignment {
  id: string
  nodeId: string
  displayId: string
  defaultGroup: string
  triggersJson: string
  activePreset: string | null
}

export interface Group {
  id: string
  label: string
  description: string
  /** Display profile the faces are drawn for (DISPLAY_PROFILES id); '' = default OLED. */
  profile: string
  /** Folder the group is filed under in the Web UI; '' = unfiled. */
  folder: string
  sortOrder: number
  createdAt: string
  updatedAt: string
  /** Edited since nodes were last refreshed; the server publishes it after 60 s idle. */
  pendingPublish: boolean
  sets?: Set[]
}

export interface Set {
  id: string
  groupId: string
  label: string
  description: string
  sortOrder: number
  loopCount: number
  frameTime: number
  frames?: Frame[]
}

export interface Frame {
  id: string
  setId: string
  sortOrder: number
  durationMs: number
  bgColor: string
  elements?: FrameElement[]
}

export type ElementType = 'text' | 'sprite' | 'datavalue' | 'bar'

export interface FrameElement {
  id: string
  frameId: string
  sortOrder: number
  type: ElementType
  value: string
  label: string
  color: string
  /** Data key whose '#RRGGBB' value colours the element instead, e.g. 'spool.color'; '' = always `color`. */
  colorKey?: string
  x: number
  y: number
  /** Font scale for text/data values, pixel scale for sprites (1–8). */
  size: number
  /** Sprites and images: drawn at this size when both are set; 0 or absent = own size × `size`. */
  width?: number
  height?: number
  /** A bar's shape as JSON (see `BarConfig` in lib/bar.ts); '{}' for other elements. */
  barConfig?: string
  /** How a data value that is a time is written (lib/timeFormat.ts); '' or absent = the default for its key. */
  format?: string
}

export interface Sprite {
  id: string
  label: string
  /** Free-text folder name; '' means unfiled. */
  folder: string
  description: string
  width: number
  height: number
  /** '' for a 1-bit sprite; 'rgb565' for an image (lib/image.ts). Set when created, never changed. */
  format?: string
  dataBase64: string
  createdAt: string
}

export interface Preset {
  id: string
  label: string
  conditionsJson: string
  overridesJson: string
  createdAt: string
}
