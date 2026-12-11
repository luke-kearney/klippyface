// Bar elements, drawn as the firmware draws them (src/display/Bar.cpp): the
// same whole-number maths, so the preview matches the panel pixel for pixel.
// Keep the two in step.

export type BarShape = 'line' | 'arc'

/** A bar's shape, kept on the element as JSON (`barConfig`) and sent to nodes as its "bar". */
export interface BarConfig {
  shape: BarShape
  /** Straight: fills along its longer side. */
  w: number
  h: number
  /** Arc: outer radius, and how far in the ring goes. */
  radius: number
  thickness: number
  /** Arc: degrees clockwise from the top; filled from `start`. */
  start: number
  end: number
  /** 1 = one solid bar. */
  segments: number
  /** Between segments: pixels, or degrees on an arc. */
  gap: number
  /** Colour of the unfilled part; '' draws none. An outline on monochrome panels. */
  bg: string
}

export const BAR_DEFAULTS: BarConfig = {
  shape: 'line',
  w: 60,
  h: 8,
  radius: 30,
  thickness: 6,
  start: 0,
  end: 360,
  segments: 1,
  gap: 0,
  bg: '',
}

const int = (v: unknown, fallback: number) => (typeof v === 'number' && Number.isFinite(v) ? Math.trunc(v) : fallback)

export function parseBar(json?: string): BarConfig {
  let raw: Record<string, unknown> = {}
  try {
    const parsed: unknown = JSON.parse(json || '{}')
    if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) raw = parsed as Record<string, unknown>
  } catch {
    // An unreadable shape falls back to the defaults, as on the firmware
  }
  const d = BAR_DEFAULTS
  return {
    shape: raw.shape === 'arc' ? 'arc' : 'line',
    w: int(raw.w, d.w),
    h: int(raw.h, d.h),
    radius: int(raw.radius, d.radius),
    thickness: int(raw.thickness, d.thickness),
    start: int(raw.start, d.start),
    end: int(raw.end, d.end),
    segments: int(raw.segments, d.segments),
    gap: int(raw.gap, d.gap),
    bg: typeof raw.bg === 'string' ? raw.bg : d.bg,
  }
}

export const stringifyBar = (bar: BarConfig) => JSON.stringify(bar)

const MAX_SEGMENTS = 60

// sin(0..90 degrees) * 16384
// prettier-ignore
const SIN14 = [
      0,   286,   572,   857,  1143,  1428,  1713,  1997,  2280,  2563,
   2845,  3126,  3406,  3686,  3964,  4240,  4516,  4790,  5063,  5334,
   5604,  5872,  6138,  6402,  6664,  6924,  7182,  7438,  7692,  7943,
   8192,  8438,  8682,  8923,  9162,  9397,  9630,  9860, 10087, 10311,
  10531, 10749, 10963, 11174, 11381, 11585, 11786, 11982, 12176, 12365,
  12551, 12733, 12911, 13085, 13255, 13421, 13583, 13741, 13894, 14044,
  14189, 14330, 14466, 14598, 14726, 14849, 14968, 15082, 15191, 15296,
  15396, 15491, 15582, 15668, 15749, 15826, 15897, 15964, 16026, 16083,
  16135, 16182, 16225, 16262, 16294, 16322, 16344, 16362, 16374, 16382,
  16384,
]

const clamp = (v: number, lo: number, hi: number) => Math.min(hi, Math.max(lo, v))

/** The whole degree a pixel at (dx, dy) from the centre lies in, 0–359, clockwise from straight up. */
function angleOf(dx: number, dy: number): number {
  const east = dx
  const north = -dy
  let a: number
  let b: number
  let quadrant: number
  if (east >= 0 && north > 0) {
    quadrant = 0
    a = east
    b = north
  } else if (east > 0 && north <= 0) {
    quadrant = 90
    a = -north
    b = east
  } else if (east <= 0 && north < 0) {
    quadrant = 180
    a = -east
    b = -north
  } else if (east < 0 && north >= 0) {
    quadrant = 270
    a = north
    b = -east
  } else {
    return 0
  }

  // The largest k in 0–89 with tan(k) <= a / b
  let lo = 0
  let hi = 89
  while (lo < hi) {
    const mid = Math.trunc((lo + hi + 1) / 2)
    if (SIN14[mid] * b <= SIN14[90 - mid] * a) lo = mid
    else hi = mid - 1
  }
  return quadrant + lo
}

/** A bar's shape worked out once per draw (BarGeometry in Bar.cpp). */
export interface BarGeometry {
  left: number
  top: number
  width: number
  height: number
  /** How far along the bar is filled: pixels, or degrees on an arc. */
  fill: number
  /** Position along the bar of the pixel at (px, py), or -1 when it's outside the shape. */
  along: (px: number, py: number) => number
}

/** `permille`: how full, 0–1000. */
export function barGeometry(x: number, y: number, bar: BarConfig, permille: number): BarGeometry {
  const arc = bar.shape === 'arc'
  let left: number
  let top: number
  let width: number
  let height: number
  let span: number
  let wraps = false
  let horizontal = false
  let outer2 = 0
  let inner2 = 0
  let ring = false
  let start = 0

  if (arc) {
    const radius = clamp(bar.radius, 1, 400)
    const thickness = clamp(bar.thickness, 1, radius)
    const inner = radius - thickness
    left = x - radius
    top = y - radius
    width = height = 2 * radius + 1
    outer2 = radius * radius + radius
    inner2 = inner * inner + inner
    ring = inner > 0
    start = ((bar.start % 360) + 360) % 360
    span = ((((bar.end - bar.start - 1) % 360) + 360) % 360) + 1
    wraps = span === 360
  } else {
    width = clamp(bar.w, 1, 800)
    height = clamp(bar.h, 1, 800)
    left = x - Math.trunc(width / 2)
    top = y - Math.trunc(height / 2)
    horizontal = width >= height
    span = horizontal ? width : height
  }

  const segments = clamp(bar.segments, 1, Math.min(span, MAX_SEGMENTS))
  let gap = 0
  if (segments > 1) {
    const widest = wraps ? Math.trunc(span / segments) - 1 : Math.trunc((span - segments) / (segments - 1))
    gap = clamp(bar.gap, 0, widest)
  }
  const total = wraps ? span : span + gap
  const fill = Math.trunc((clamp(permille, 0, 1000) * span + 500) / 1000)

  const along = (px: number, py: number) => {
    let t: number
    if (arc) {
      const dx = px - x
      const dy = py - y
      const d2 = dx * dx + dy * dy
      if (d2 > outer2 || (ring && d2 <= inner2)) return -1
      t = (angleOf(dx, dy) - start + 360) % 360
      if (t >= span) return -1
    } else {
      if (px < left || px >= left + width || py < top || py >= top + height) return -1
      t = horizontal ? px - left : top + height - 1 - py
    }
    if (segments > 1) {
      const segment = Math.trunc((t * segments) / total)
      if (t >= Math.trunc(((segment + 1) * total) / segments) - gap) return -1
    }
    return t
  }

  return { left, top, width, height, fill, along }
}

/**
 * Calls `plot` for every pixel of the bar that is drawn: the filled part, and the
 * rest of the shape when it has a track. A monochrome panel can't tell the two
 * apart, so there the track is a one-pixel outline (renderBarElement in Bar.cpp).
 */
export function drawBar(
  geometry: BarGeometry,
  track: boolean,
  mono: boolean,
  plot: (px: number, py: number, filled: boolean) => void,
) {
  const { left, top, width, height, fill, along } = geometry
  for (let py = top; py < top + height; py++) {
    for (let px = left; px < left + width; px++) {
      const t = along(px, py)
      if (t < 0) continue
      if (t < fill) plot(px, py, true)
      else if (track && !mono) plot(px, py, false)
      else if (track && (along(px - 1, py) < 0 || along(px + 1, py) < 0 || along(px, py - 1) < 0 || along(px, py + 1) < 0))
        plot(px, py, false)
    }
  }
}

/**
 * Whether a panel point is on the bar itself, give or take `slack` pixels, so a
 * click inside a ring's hole can go to whatever is drawn there.
 */
export function barHit(x: number, y: number, bar: BarConfig, px: number, py: number, slack = 2): boolean {
  const { along } = barGeometry(x, y, bar, 0)
  for (let dy = -slack; dy <= slack; dy++)
    for (let dx = -slack; dx <= slack; dx++) if (along(px + dx, py + dy) >= 0) return true
  return false
}
