import type { BoardPreset } from './types'

// Board presets come from the server (GET /api/boards/presets).

/** The preset to start from for a node, when its board has exactly one (same rule as the server). */
export function defaultPresetFor(presets: BoardPreset[] | undefined, board: string | undefined): BoardPreset | undefined {
  const matches = (presets ?? []).filter((p) => p.board === board)
  return matches.length === 1 ? matches[0] : undefined
}

/** The preset's pins and options, as the display dialog edits them. */
export function presetBusConfig(p: BoardPreset): Record<string, number | string | boolean> {
  try {
    return JSON.parse(p.busConfig)
  } catch {
    return {}
  }
}

/** How a board is drawn: its own screen for the Waveshare boards, a bare board for the rest. */
export type BoardShape = 'round' | 'tall' | 'devkit' | 'mini'

export interface BoardInfo {
  name: string
  /** The Espressif chip on it. */
  chip: string
  shape: BoardShape
}

/** What the node pages show for a firmware build env (the node's `board`). */
const BOARDS: Record<string, BoardInfo> = {
  'esp32s3-ws-lcd169': { name: 'Waveshare ESP32-S3-Touch-LCD-1.69', chip: 'ESP32-S3', shape: 'tall' },
  'esp32s3-ws-touch-lcd128': { name: 'Waveshare ESP32-S3-Touch-LCD-1.28', chip: 'ESP32-S3', shape: 'round' },
  'esp32s3-ws-lcd128': { name: 'Waveshare ESP32-S3-LCD-1.28', chip: 'ESP32-S3', shape: 'round' },
  esp32dev: { name: 'ESP32 DevKit', chip: 'ESP32', shape: 'devkit' },
  esp32c3: { name: 'ESP32-C3 board', chip: 'ESP32-C3', shape: 'mini' },
}

export function boardInfo(board: string | undefined): BoardInfo {
  return BOARDS[board ?? ''] ?? { name: board ? board : 'Unknown board', chip: 'ESP32', shape: 'devkit' }
}
