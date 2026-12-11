import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { barHit, parseBar } from '@/lib/bar'
import { MAX_ELEMENT_SIDE, blit, createCanvas, elementBox, isMono, isRound, renderFrame } from '@/lib/render'
import type { Bitmap } from '@/lib/sprite'
import type { Frame, FrameElement } from '@/lib/types'
import { cn } from '@/lib/utils'
import type { DisplayProfile } from '@/components/DisplayPreview'

export const SPRITE_MIME = 'application/x-klippyface-sprite'

type Box = ReturnType<typeof elementBox>

/** How close (in screen pixels) an edge must come to a target before it snaps. */
const SNAP_SCREEN_PX = 10

/**
 * Snap a box's left/centre/right (and top/middle/bottom) to the panel's edges and
 * centre lines and to the same lines of other elements. Returns the whole-pixel
 * shift to apply and the guide line positions (panel pixels, may be fractional).
 */
function snapBox(box: Box, others: Box[], W: number, H: number, threshold: number) {
  const axis = (start: number, size: number, panel: number, pick: (b: Box) => [number, number]) => {
    const targets = [
      0,
      panel / 2,
      panel,
      ...others.flatMap((b) => {
        const [s, z] = pick(b)
        return [s, s + z / 2, s + z]
      }),
    ]
    let best: { d: number; at: number } | null = null
    for (const t of targets)
      for (const edge of [start, start + size / 2, start + size]) {
        const d = t - edge
        if (Math.abs(d) <= threshold && (!best || Math.abs(d) < Math.abs(best.d))) best = { d, at: t }
      }
    return best ? { shift: Math.round(best.d), guide: best.at } : { shift: 0, guide: undefined }
  }
  const x = axis(box.x, box.w, W, (b) => [b.x, b.w])
  const y = axis(box.y, box.h, H, (b) => [b.y, b.h])
  return { dx: x.shift, dy: y.shift, guides: { x: x.guide, y: y.guide } }
}

type Guides = { x?: number; y?: number }

/** Resize handles: which way each pulls (-1 left/top, 1 right/bottom, 0 not at all) and its cursor. */
const HANDLES: [number, number, string][] = [
  [-1, -1, 'nwse-resize'],
  [0, -1, 'ns-resize'],
  [1, -1, 'nesw-resize'],
  [1, 0, 'ew-resize'],
  [1, 1, 'nwse-resize'],
  [0, 1, 'ns-resize'],
  [-1, 1, 'nesw-resize'],
  [-1, 0, 'ew-resize'],
]

interface Props {
  frame: Frame | undefined
  /** Faintly overlaid when onion skinning. */
  onionFrame?: Frame
  sprites: Map<string, Bitmap>
  profile: DisplayProfile
  selectedId: string | null
  interactive: boolean
  showGrid: boolean
  /** Snap dragged and dropped elements to the panel centre and other elements. Alt bypasses. */
  snap: boolean
  onSelect: (id: string | null) => void
  onMove: (el: FrameElement, x: number, y: number, done: boolean) => void
  /** A sprite or image dragged by a handle to a new size (and place, from its top or left). */
  onResize: (el: FrameElement, box: { x: number; y: number; width: number; height: number }, done: boolean) => void
  onDropSprite: (spriteId: string, x: number, y: number) => void
}

export function EditorCanvas({
  frame,
  onionFrame,
  sprites,
  profile,
  selectedId,
  interactive,
  showGrid,
  snap,
  onSelect,
  onMove,
  onResize,
  onDropSprite,
}: Props) {
  const wrapRef = useRef<HTMLDivElement>(null)
  const canvasRef = useRef<HTMLCanvasElement>(null)
  const onionRef = useRef<HTMLCanvasElement>(null)
  const [zoom, setZoom] = useState(4)
  const [hoverId, setHoverId] = useState<string | null>(null)
  const [dropHint, setDropHint] = useState<{ x: number; y: number } | null>(null)
  const [guides, setGuides] = useState<Guides | null>(null)
  const resize = useRef<{ el: FrameElement; hx: number; hy: number; startX: number; startY: number; box: Box } | null>(null)
  const drag = useRef<{ el: FrameElement; startX: number; startY: number; px: number; py: number; moved: boolean } | null>(
    null,
  )

  // Fit the largest integer zoom that fits the available space.
  useLayoutEffect(() => {
    const el = wrapRef.current
    if (!el) return
    const ro = new ResizeObserver(([entry]) => {
      const { width, height } = entry.contentRect
      const z = Math.floor(Math.min((width - 16) / profile.width, (height - 16) / profile.height))
      setZoom(Math.max(1, Math.min(z, 12)))
    })
    ro.observe(el)
    return () => ro.disconnect()
  }, [profile.width, profile.height])

  useEffect(() => {
    const c = createCanvas(profile.width, profile.height)
    renderFrame(c, frame ?? { bgColor: '#000000' }, sprites, profile.driverType)
    blit(canvasRef.current!.getContext('2d')!, c, 1)
  }, [frame, sprites, profile])

  useEffect(() => {
    if (!onionRef.current) return
    const ctx = onionRef.current.getContext('2d')!
    ctx.clearRect(0, 0, profile.width, profile.height)
    if (!onionFrame) return
    const c = createCanvas(profile.width, profile.height)
    renderFrame(c, { ...onionFrame, bgColor: '#000000' }, sprites, profile.driverType)
    blit(ctx, c, 1)
  }, [onionFrame, sprites, profile])

  const toPanel = (e: { clientX: number; clientY: number }) => {
    const r = canvasRef.current!.getBoundingClientRect()
    return { x: Math.floor((e.clientX - r.left) / zoom), y: Math.floor((e.clientY - r.top) / zoom) }
  }

  const elements = frame?.elements ?? []
  const W = profile.width * zoom
  const H = profile.height * zoom

  /**
   * The front-most element at a panel point. A bar only counts where it's drawn:
   * a ring's box covers everything inside it, which would otherwise be unreachable.
   */
  const elementAt = (p: { x: number; y: number }) => {
    for (let i = elements.length - 1; i >= 0; i--) {
      const el = elements[i]
      if (el.type === 'bar') {
        if (barHit(el.x, el.y, parseBar(el.barConfig), p.x, p.y)) return el
        continue
      }
      const b = elementBox(el, sprites)
      if (p.x >= b.x && p.x < b.x + b.w && p.y >= b.y && p.y < b.y + b.h) return el
    }
    return null
  }

  /**
   * The box a sprite takes when one of its handles is dragged. It keeps the
   * shape it had, whichever handle is used; holding Shift frees the shape, so a
   * corner sets both sides and an edge stretches one.
   */
  const resizeTo = (r: NonNullable<typeof resize.current>, e: React.PointerEvent) => {
    const dx = Math.round((e.clientX - r.startX) / zoom)
    const dy = Math.round((e.clientY - r.startY) / zoom)
    const side = (v: number) => Math.min(MAX_ELEMENT_SIDE, Math.max(1, v))
    let width = r.hx === 0 ? r.box.w : side(r.box.w + r.hx * dx)
    let height = r.hy === 0 ? r.box.h : side(r.box.h + r.hy * dy)
    if (!e.shiftKey) {
      // The side dragged further sets the scale; an edge only has the one
      const byWidth = r.hy === 0 || (r.hx !== 0 && Math.abs(width / r.box.w - 1) > Math.abs(height / r.box.h - 1))
      const scale = byWidth ? width / r.box.w : height / r.box.h
      width = side(Math.round(r.box.w * scale))
      height = side(Math.round(r.box.h * scale))
    }
    // The side opposite the handle stays put; dragged by an edge, the other way grows about its middle
    const along = (pull: number, start: number, was: number, now: number) =>
      pull === -1 ? start + was - now : pull === 0 ? start + Math.round((was - now) / 2) : start
    return { x: along(r.hx, r.box.x, r.box.w, width), y: along(r.hy, r.box.y, r.box.h, height), width, height }
  }

  /** Shift `box` onto nearby snap lines unless snapping is off or Alt is held. */
  const snapped = (box: Box, skipId: string | null, e: { altKey: boolean }) => {
    if (!snap || e.altKey) return { dx: 0, dy: 0, guides: null }
    const others = elements.filter((o) => o.id !== skipId).map((o) => elementBox(o, sprites))
    const r = snapBox(box, others, profile.width, profile.height, SNAP_SCREEN_PX / zoom)
    return { ...r, guides: r.guides.x === undefined && r.guides.y === undefined ? null : r.guides }
  }

  /** Dragged element position for the pointer event, snapped. */
  const dragTo = (d: NonNullable<typeof drag.current>, e: React.PointerEvent) => {
    const x = d.px + Math.round((e.clientX - d.startX) / zoom)
    const y = d.py + Math.round((e.clientY - d.startY) / zoom)
    const s = snapped(elementBox({ ...d.el, x, y }, sprites), d.el.id, e)
    return { x: x + s.dx, y: y + s.dy, guides: s.guides }
  }

  /** Top-left for a palette sprite dropped centred on the pointer, snapped. */
  const dropAt = (e: React.DragEvent, spriteId: string) => {
    const p = toPanel(e)
    const s = sprites.get(spriteId)
    const w = s?.width ?? 16
    const h = s?.height ?? 16
    const x = p.x - Math.floor(w / 2)
    const y = p.y - Math.floor(h / 2)
    const r = snapped({ x, y, w, h }, null, e)
    return { x: x + r.dx, y: y + r.dy, w, h, guides: r.guides }
  }

  return (
    <div ref={wrapRef} className="relative grid h-full w-full place-items-center overflow-hidden">
      <div
        className="relative rounded-sm shadow-[0_0_0_1px_var(--border),0_20px_60px_-20px_rgb(0_0_0/0.8)]"
        style={{ width: W, height: H }}
        onDragOver={(e) => {
          if (!interactive || !e.dataTransfer.types.includes(SPRITE_MIME)) return
          e.preventDefault()
          e.dataTransfer.dropEffect = 'copy'
          setDropHint(toPanel(e))
        }}
        onDragLeave={() => setDropHint(null)}
        onDrop={(e) => {
          const id = e.dataTransfer.getData(SPRITE_MIME)
          setDropHint(null)
          if (!id) return
          e.preventDefault()
          const p = dropAt(e, id)
          onDropSprite(id, p.x, p.y)
        }}
      >
        <canvas
          ref={canvasRef}
          width={profile.width}
          height={profile.height}
          className={cn('pixelated absolute inset-0 size-full', isMono(profile.driverType) && 'oled-glow')}
        />
        <canvas
          ref={onionRef}
          width={profile.width}
          height={profile.height}
          className="pixelated pointer-events-none absolute inset-0 size-full opacity-30 mix-blend-screen"
          style={{ filter: 'sepia(1) hue-rotate(160deg) saturate(4)' }}
        />
        {isRound(profile.driverType) && (
          // Corners exist in the frame buffer but the round panel doesn't show them
          <div
            className="pointer-events-none absolute inset-0"
            style={{ background: 'radial-gradient(circle closest-side, transparent 99.5%, rgb(0 0 0 / 0.65) 100%)' }}
          />
        )}
        {showGrid && zoom >= 4 && (
          <div
            className="pointer-events-none absolute inset-0"
            style={{
              backgroundImage:
                'linear-gradient(to right, rgb(255 255 255 / 0.06) 1px, transparent 1px), linear-gradient(to bottom, rgb(255 255 255 / 0.06) 1px, transparent 1px)',
              backgroundSize: `${zoom}px ${zoom}px`,
            }}
          />
        )}

        {interactive && (
          <div
            className="absolute inset-0 touch-none"
            onPointerDown={(e) => {
              if (e.target === e.currentTarget) onSelect(null)
            }}
          >
            {elements.map((el) => {
              const b = elementBox(el, sprites)
              const selected = el.id === selectedId
              return (
                <div
                  key={el.id}
                  className={cn(
                    'absolute cursor-move rounded-[1px] outline-1 outline-offset-1 transition-[outline-color]',
                    selected
                      ? 'outline-2 outline-primary'
                      : hoverId === el.id
                        ? 'outline-primary/60 outline-dashed'
                        : 'outline-transparent',
                  )}
                  style={{ left: b.x * zoom, top: b.y * zoom, width: b.w * zoom, height: b.h * zoom }}
                  onPointerEnter={() => setHoverId(el.id)}
                  onPointerLeave={() => setHoverId(null)}
                  onPointerDown={(e) => {
                    e.stopPropagation()
                    // A bar's box is bigger than the bar: off the bar, the click is for what's under it
                    const target = el.type === 'bar' ? elementAt(toPanel(e)) : el
                    onSelect(target?.id ?? null)
                    if (!target) return
                    e.currentTarget.setPointerCapture(e.pointerId)
                    drag.current = { el: target, startX: e.clientX, startY: e.clientY, px: target.x, py: target.y, moved: false }
                  }}
                  onPointerMove={(e) => {
                    const d = drag.current
                    if (!d) {
                      if (el.type === 'bar') setHoverId(elementAt(toPanel(e))?.id ?? null)
                      return
                    }
                    // A click without movement mustn't snap the element somewhere new.
                    const still =
                      Math.round((e.clientX - d.startX) / zoom) === 0 && Math.round((e.clientY - d.startY) / zoom) === 0
                    if (!d.moved && still) return
                    d.moved = true
                    const p = dragTo(d, e)
                    setGuides(p.guides)
                    onMove(d.el, p.x, p.y, false)
                  }}
                  onPointerUp={(e) => {
                    const d = drag.current
                    drag.current = null
                    setGuides(null)
                    if (!d?.moved) return
                    const p = dragTo(d, e)
                    onMove(d.el, p.x, p.y, true)
                  }}
                >
                  {selected && (
                    <span className="pointer-events-none absolute -top-5 left-0 rounded bg-primary px-1 font-mono text-[10px] whitespace-nowrap text-primary-foreground">
                      {el.x},{el.y}
                      {el.type === 'sprite' && ` · ${b.w}×${b.h}`}
                    </span>
                  )}
                  {selected &&
                    el.type === 'sprite' &&
                    HANDLES.map(([hx, hy, cursor]) => (
                      <span
                        key={`${hx},${hy}`}
                        className="absolute size-2.5 -translate-1/2 rounded-[2px] border border-primary-foreground bg-primary"
                        style={{ left: `${(hx + 1) * 50}%`, top: `${(hy + 1) * 50}%`, cursor }}
                        onPointerDown={(e) => {
                          e.stopPropagation()
                          e.currentTarget.setPointerCapture(e.pointerId)
                          resize.current = { el, hx, hy, startX: e.clientX, startY: e.clientY, box: b }
                        }}
                        onPointerMove={(e) => {
                          const r = resize.current
                          if (!r) return
                          e.stopPropagation()
                          onResize(r.el, resizeTo(r, e), false)
                        }}
                        onPointerUp={(e) => {
                          const r = resize.current
                          resize.current = null
                          if (!r) return
                          e.stopPropagation()
                          onResize(r.el, resizeTo(r, e), true)
                        }}
                      />
                    ))}
                </div>
              )
            })}
          </div>
        )}

        {guides?.x !== undefined && (
          <div className="pointer-events-none absolute inset-y-0 w-px bg-fuchsia-500" style={{ left: guides.x * zoom }} />
        )}
        {guides?.y !== undefined && (
          <div className="pointer-events-none absolute inset-x-0 h-px bg-fuchsia-500" style={{ top: guides.y * zoom }} />
        )}

        {dropHint && (
          <div
            className="pointer-events-none absolute size-2 -translate-1/2 rounded-full bg-primary"
            style={{ left: dropHint.x * zoom, top: dropHint.y * zoom }}
          />
        )}
      </div>
      <div className="absolute right-3 bottom-2 font-mono text-[11px] text-muted-foreground">
        {profile.width}×{profile.height} · {zoom}×
      </div>
    </div>
  )
}
