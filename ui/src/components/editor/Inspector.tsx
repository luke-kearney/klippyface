import { useState } from 'react'
import { ArrowDown, ArrowUp, ClipboardCopy, Copy, Gauge, Image, Link2, Link2Off, RectangleHorizontal, Trash2, Type } from 'lucide-react'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { DURATION_FORMATS, TIME_OF_DAY_FORMATS, isDurationKey, isTimeOfDayKey } from '@/lib/timeFormat'
import { Select, SelectContent, SelectGroup, SelectItem, SelectLabel, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Separator } from '@/components/ui/separator'
import { Slider } from '@/components/ui/slider'
import { Switch } from '@/components/ui/switch'
import { Textarea } from '@/components/ui/textarea'
import { ToggleGroup, ToggleGroupItem } from '@/components/ui/toggle-group'
import { Field } from '@/components/common'
import { useDataKeys } from '@/hooks/queries'
import { parseBar, stringifyBar, type BarConfig } from '@/lib/bar'
import { isImage } from '@/lib/image'
import { COMMON_DATA_KEYS, MAX_ELEMENT_SIDE, isMono, sampleValue, spriteDrawnSize } from '@/lib/render'
import { groupByFolder } from '@/lib/sprite'
import type { DataKey, Frame, FrameElement, Set, Sprite } from '@/lib/types'
import { cn } from '@/lib/utils'

export const TYPE_META = {
  text: { label: 'Text', icon: Type },
  sprite: { label: 'Sprite', icon: Image },
  datavalue: { label: 'Data value', icon: Gauge },
  bar: { label: 'Bar', icon: RectangleHorizontal },
} as const

const SWATCHES = ['#FFFFFF', '#FF3B30', '#FF9500', '#FFCC00', '#34C759', '#00C7BE', '#007AFF', '#AF52DE']

function ColorField({
  value,
  onChange,
  mono,
  label = 'Colour',
}: {
  value: string
  onChange: (v: string) => void
  mono: boolean
  label?: string
}) {
  return (
    <Field label={label} hint={mono ? 'Monochrome panel: any non-black colour lights the pixel.' : undefined}>
      <div className="flex items-center gap-2">
        <input
          type="color"
          value={value}
          onChange={(e) => onChange(e.target.value.toUpperCase())}
          className="size-9 shrink-0 cursor-pointer rounded-md border bg-transparent p-1"
        />
        <Input value={value} onChange={(e) => onChange(e.target.value)} className="font-mono" />
      </div>
      {!mono && (
        <div className="flex gap-1">
          {SWATCHES.map((c) => (
            <button
              key={c}
              onClick={() => onChange(c)}
              className={cn('size-5 rounded-full border', value.toUpperCase() === c && 'ring-2 ring-ring ring-offset-1 ring-offset-background')}
              style={{ background: c }}
              aria-label={c}
            />
          ))}
        </div>
      )}
    </Field>
  )
}

/** Keys grouped by heading, in the order the server lists them; `current` is kept even if this printer doesn't offer it. */
function groupDataKeys(list: DataKey[], current: string): [string, DataKey[]][] {
  const all = list.some((k) => k.key === current) || !current ? list : [...list, { key: current, label: current, group: 'Other' }]
  const groups = new Map<string, DataKey[]>()
  for (const k of all) groups.set(k.group, [...(groups.get(k.group) ?? []), k])
  return [...groups]
}

/** Select can't hold '' as a value */
const DEFAULT_FORMAT = 'default'

/** The time formats a data key can be shown in; none for a key that isn't a time. */
function timeFormatsFor(key: string) {
  if (isTimeOfDayKey(key)) return TIME_OF_DAY_FORMATS
  if (isDurationKey(key)) return DURATION_FORMATS
  return []
}

function DataKeySelect({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  const { data } = useDataKeys()
  return (
    <Select value={value} onValueChange={onChange}>
      <SelectTrigger className="w-full">
        <SelectValue placeholder="Choose value" />
      </SelectTrigger>
      <SelectContent>
        {groupDataKeys(data ?? COMMON_DATA_KEYS, value).map(([group, list]) => (
          <SelectGroup key={group}>
            <SelectLabel>{group}</SelectLabel>
            {list.map((d) => (
              <SelectItem key={d.key} value={d.key}>
                {d.label} <span className="font-mono text-xs text-muted-foreground">{sampleValue(d.key)}</span>
              </SelectItem>
            ))}
          </SelectGroup>
        ))}
      </SelectContent>
    </Select>
  )
}

/** Fixed colour, or a colour from the printer such as the loaded filament's. */
function ElementColorField({ element, onChange, mono }: { element: FrameElement; onChange: (patch: Partial<FrameElement>) => void; mono: boolean }) {
  const { data } = useDataKeys()
  const colorKeys = (data ?? COMMON_DATA_KEYS).filter((k) => k.key.endsWith('.color'))
  const current = element.colorKey ?? ''
  if (current && !colorKeys.some((k) => k.key === current)) colorKeys.push({ key: current, label: current, group: 'Other' })

  return (
    <>
      {colorKeys.length > 0 && (
        <Field
          label="Colour from"
          hint={
            current
              ? mono
                ? 'Monochrome panel: the filament colour only matters on colour displays.'
                : 'Drawn in that colour (preview: a sample). The colour below is used while there is none, and by older firmware.'
              : undefined
          }
        >
          <Select value={current || FIXED_COLOR} onValueChange={(v) => onChange({ colorKey: v === FIXED_COLOR ? '' : v })}>
            <SelectTrigger className="w-full">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value={FIXED_COLOR}>Fixed colour</SelectItem>
              {colorKeys.map((k) => (
                <SelectItem key={k.key} value={k.key}>
                  {k.group} · {k.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </Field>
      )}
      <ColorField value={element.color || '#FFFFFF'} onChange={(color) => onChange({ color })} mono={mono} label={current ? 'Fallback colour' : 'Colour'} />
    </>
  )
}

const FIXED_COLOR = 'fixed'

const NumberInput = ({ value, onChange }: { value: number; onChange: (v: number) => void }) => (
  <Input type="number" value={value} onChange={(e) => onChange(parseInt(e.target.value) || 0)} className="font-mono" />
)

/** A bar's value, shape and track; its fill colour is the element's own. */
function BarFields({
  element,
  onChange,
  mono,
  panel,
}: {
  element: FrameElement
  onChange: (patch: Partial<FrameElement>) => void
  mono: boolean
  panel?: { width: number; height: number }
}) {
  const bar = parseBar(element.barConfig)
  const set = (patch: Partial<BarConfig>) => onChange({ barConfig: stringifyBar({ ...bar, ...patch }) })

  // An arc starts as a ring just inside the panel's edge
  const setShape = (shape: BarConfig['shape']) => {
    if (shape === bar.shape) return
    if (shape === 'arc' && panel) {
      const radius = Math.max(4, Math.floor(Math.min(panel.width, panel.height) / 2) - 1)
      onChange({
        x: Math.floor(panel.width / 2),
        y: Math.floor(panel.height / 2),
        barConfig: stringifyBar({ ...bar, shape, radius, thickness: Math.min(bar.thickness, radius) }),
      })
    } else {
      set({ shape })
    }
  }

  return (
    <>
      <Field label="Printer value" hint="Fills from 0 to 1, like print progress. Preview shows 42%.">
        <DataKeySelect value={element.value} onChange={(value) => onChange({ value })} />
      </Field>
      <Field label="Shape">
        <ToggleGroup
          type="single"
          variant="outline"
          size="sm"
          value={bar.shape}
          onValueChange={(v) => v && setShape(v as BarConfig['shape'])}
          className="w-full"
        >
          <ToggleGroupItem value="line" className="flex-1 text-xs">
            Straight
          </ToggleGroupItem>
          <ToggleGroupItem value="arc" className="flex-1 text-xs">
            Arc
          </ToggleGroupItem>
        </ToggleGroup>
      </Field>
      {bar.shape === 'line' ? (
        <div className="grid grid-cols-2 gap-3">
          <Field label="Width">
            <NumberInput value={bar.w} onChange={(w) => set({ w })} />
          </Field>
          <Field label="Height" hint="Taller than wide fills upwards.">
            <NumberInput value={bar.h} onChange={(h) => set({ h })} />
          </Field>
        </div>
      ) : (
        <>
          <div className="grid grid-cols-2 gap-3">
            <Field label="Radius">
              <NumberInput value={bar.radius} onChange={(radius) => set({ radius })} />
            </Field>
            <Field label="Thickness">
              <NumberInput value={bar.thickness} onChange={(thickness) => set({ thickness })} />
            </Field>
          </div>
          <div className="grid grid-cols-2 gap-3">
            <Field label="Start °">
              <NumberInput value={bar.start} onChange={(start) => set({ start })} />
            </Field>
            <Field label="End °">
              <NumberInput value={bar.end} onChange={(end) => set({ end })} />
            </Field>
          </div>
          <p className="text-xs text-muted-foreground">
            Degrees clockwise from the top; 0 to 360 is a full ring. Fills from the start.
          </p>
        </>
      )}
      <div className="grid grid-cols-2 gap-3">
        <Field label="Segments">
          <NumberInput value={bar.segments} onChange={(segments) => set({ segments: Math.max(1, segments) })} />
        </Field>
        <Field label="Gap" hint={bar.shape === 'arc' ? 'Degrees between segments.' : 'Pixels between segments.'}>
          <NumberInput value={bar.gap} onChange={(gap) => set({ gap: Math.max(0, gap) })} />
        </Field>
      </div>
      <Field
        label="Track"
        hint={
          mono ? 'The unfilled part. Monochrome panel: drawn as an outline.' : 'The unfilled part, in its own colour.'
        }
      >
        <div className="flex items-center gap-2">
          <Switch checked={bar.bg !== ''} onCheckedChange={(on) => set({ bg: on ? '#333333' : '' })} />
          {bar.bg !== '' && !mono && (
            <>
              <input
                type="color"
                value={bar.bg}
                onChange={(e) => set({ bg: e.target.value.toUpperCase() })}
                className="size-9 shrink-0 cursor-pointer rounded-md border bg-transparent p-1"
              />
              <Input value={bar.bg} onChange={(e) => set({ bg: e.target.value })} className="font-mono" />
            </>
          )}
        </div>
      </Field>
    </>
  )
}

export function ElementInspector({
  element,
  index,
  count,
  spriteList,
  driverType,
  panel,
  onChange,
  onMove,
  onDuplicate,
  onCopy,
  onDelete,
}: {
  element: FrameElement
  index: number
  count: number
  spriteList: Sprite[]
  driverType: string
  /** The panel being edited for, so a new arc can ring it. */
  panel?: { width: number; height: number }
  onChange: (patch: Partial<FrameElement>) => void
  onMove: (dir: -1 | 1) => void
  onDuplicate: () => void
  /** Copies the layer, to paste into another frame. */
  onCopy: () => void
  onDelete: () => void
}) {
  const meta = TYPE_META[element.type] ?? TYPE_META.text
  const sprite = element.type === 'sprite' ? spriteList.find((s) => s.id === element.value) : undefined
  const imageElement = !!sprite && isImage(sprite)
  const drawn = spriteDrawnSize(element, sprite)
  const stretched = element.type === 'sprite' && !!element.width && !!element.height
  const [keepShape, setKeepShape] = useState(true)
  // With the link on, the other side follows to keep the sprite's own shape
  const setSide = (side: 'width' | 'height', value: number) => {
    if (!sprite) return
    const clamp = (v: number) => Math.min(MAX_ELEMENT_SIDE, Math.max(1, Math.round(v) || 1))
    const v = clamp(value)
    const ratio = sprite.width / sprite.height
    if (side === 'width') onChange({ width: v, height: keepShape ? clamp(v / ratio) : drawn.h })
    else onChange({ height: v, width: keepShape ? clamp(v * ratio) : drawn.w })
  }
  return (
    <div className="grid gap-4">
      <div className="flex items-center justify-between">
        <Badge variant="secondary" className="gap-1">
          <meta.icon className="size-3" /> {imageElement ? 'Image' : meta.label}
        </Badge>
        <div className="flex">
          <Button variant="ghost" size="icon" onClick={() => onMove(1)} disabled={index === count - 1} aria-label="Bring forward">
            <ArrowUp />
          </Button>
          <Button variant="ghost" size="icon" onClick={() => onMove(-1)} disabled={index === 0} aria-label="Send backward">
            <ArrowDown />
          </Button>
          <Button variant="ghost" size="icon" onClick={onDuplicate} aria-label="Duplicate element" title="Duplicate on this frame (Ctrl+D)">
            <Copy />
          </Button>
          <Button variant="ghost" size="icon" onClick={onCopy} aria-label="Copy layer" title="Copy, to paste into another frame (Ctrl+C)">
            <ClipboardCopy />
          </Button>
          <Button variant="ghost" size="icon" onClick={onDelete} aria-label="Delete element" className="hover:text-destructive">
            <Trash2 />
          </Button>
        </div>
      </div>

      {element.type === 'text' && (
        <Field label="Text" hint="5×7 font, 6px per character. Centred on X/Y.">
          <Input value={element.value} onChange={(e) => onChange({ value: e.target.value })} />
        </Field>
      )}
      {element.type === 'sprite' && (
        <Field label={imageElement ? 'Image' : 'Sprite'}>
          <Select value={element.value} onValueChange={(v) => onChange({ value: v })}>
            <SelectTrigger className="w-full">
              <SelectValue placeholder="Choose sprite" />
            </SelectTrigger>
            <SelectContent>
              {groupByFolder(spriteList).map(([folder, list]) => (
                <SelectGroup key={folder}>
                  <SelectLabel>{folder || 'Unfiled'}</SelectLabel>
                  {list.map((s) => (
                    <SelectItem key={s.id} value={s.id}>
                      {s.label || s.id} <span className="text-muted-foreground">{s.width}×{s.height}</span>
                    </SelectItem>
                  ))}
                </SelectGroup>
              ))}
            </SelectContent>
          </Select>
        </Field>
      )}
      {element.type === 'datavalue' && (
        <Field label="Printer value" hint="Preview shows sample data. Centred on X/Y.">
          <DataKeySelect
            value={element.value}
            // A format for the old kind of value would misread the new one
            onChange={(value) => onChange({ value, format: timeFormatsFor(value).some((f) => f.value === element.format) ? element.format : '' })}
          />
        </Field>
      )}
      {element.type === 'datavalue' && timeFormatsFor(element.value).length > 0 && (
        <Field label="Format" hint="Older firmware leaves time left and done-at off the screen.">
          <Select value={element.format || DEFAULT_FORMAT} onValueChange={(v) => onChange({ format: v === DEFAULT_FORMAT ? '' : v })}>
            <SelectTrigger className="w-full">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value={DEFAULT_FORMAT}>Default ({timeFormatsFor(element.value) === DURATION_FORMATS ? '11h 32m' : '14:35'})</SelectItem>
              {timeFormatsFor(element.value).map((f) => (
                <SelectItem key={f.value} value={f.value}>
                  {f.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </Field>
      )}
      {element.type === 'bar' && <BarFields element={element} onChange={onChange} mono={isMono(driverType)} panel={panel} />}

      {element.type !== 'bar' && (
        <Field
          label="Size"
          hint={
            element.type === 'sprite'
              ? 'A whole multiple of its own size, or any width and height below.'
              : `Font scale: ${6 * (element.size || 1)}×${8 * (element.size || 1)}px per character.`
          }
        >
          <ToggleGroup
            type="single"
            variant="outline"
            size="sm"
            value={stretched ? '' : String(element.size || 1)}
            onValueChange={(v) => v && onChange({ size: +v, width: 0, height: 0 })}
            className="w-full"
          >
            {(element.type === 'sprite' ? [1, 2, 3, 4] : [1, 2, 3, 4, 5, 6, 7, 8]).map((n) => (
              <ToggleGroupItem key={n} value={String(n)} className="flex-1 px-0 font-mono text-xs">
                {n}×
              </ToggleGroupItem>
            ))}
          </ToggleGroup>
        </Field>
      )}
      {element.type === 'sprite' && sprite && (
        <>
          <div className="grid grid-cols-[1fr_auto_1fr] items-end gap-2">
            <Field label="Width">
              <NumberInput value={drawn.w} onChange={(w) => setSide('width', w)} />
            </Field>
            <Button
              type="button"
              variant="ghost"
              size="icon"
              onClick={() => setKeepShape((k) => !k)}
              aria-pressed={keepShape}
              aria-label="Keep its shape"
              title={keepShape ? 'Keeping its shape' : 'Width and height set separately'}
            >
              {keepShape ? <Link2 /> : <Link2Off />}
            </Button>
            <Field label="Height">
              <NumberInput value={drawn.h} onChange={(h) => setSide('height', h)} />
            </Field>
          </div>
          <p className="text-xs text-muted-foreground">
            Or drag a handle on the canvas; hold Shift to stretch it out of shape. Its own size is {sprite.width}×{sprite.height}
            {stretched ? '; far from that, it gets rough.' : '.'}
          </p>
        </>
      )}

      <div className="grid grid-cols-2 gap-3">
        <Field label="X">
          <NumberInput value={element.x} onChange={(x) => onChange({ x })} />
        </Field>
        <Field label="Y">
          <NumberInput value={element.y} onChange={(y) => onChange({ y })} />
        </Field>
      </div>
      {imageElement ? (
        <p className="text-xs text-muted-foreground">
          An image keeps its own colours{isMono(driverType) ? '; on this monochrome panel it is dithered to black and white' : ''}.
        </p>
      ) : (
        <ElementColorField element={element} onChange={onChange} mono={isMono(driverType)} />
      )}
      <p className="text-xs text-muted-foreground">
        Drag on the canvas, or use arrow keys to nudge (Shift = 8px). Delete removes, Ctrl+D duplicates. Ctrl+C copies the layer and Ctrl+V pastes it, into this frame or any other.
      </p>
    </div>
  )
}

export function FrameInspector({
  frame,
  index,
  set,
  driverType,
  onFrameChange,
  onSetChange,
}: {
  frame: Frame
  index: number
  set: Set
  driverType: string
  onFrameChange: (patch: Partial<Pick<Frame, 'durationMs' | 'bgColor'>>) => void
  onSetChange: (patch: Partial<Pick<Set, 'label' | 'description' | 'loopCount' | 'frameTime'>>) => void
}) {
  return (
    <div className="grid gap-4">
      <h3 className="text-sm font-semibold">Frame {index + 1}</h3>
      <Field label={`Duration · ${frame.durationMs} ms`}>
        <div className="flex items-center gap-3">
          <Slider
            min={50}
            max={5000}
            step={50}
            value={[frame.durationMs]}
            onValueChange={([v]) => onFrameChange({ durationMs: v })}
          />
          <Input
            type="number"
            min={30}
            max={60000}
            value={frame.durationMs}
            onChange={(e) => onFrameChange({ durationMs: Math.max(30, parseInt(e.target.value) || 0) })}
            className="w-24 font-mono"
          />
        </div>
      </Field>
      <ColorField
        value={frame.bgColor || '#000000'}
        onChange={(bgColor) => onFrameChange({ bgColor })}
        mono={isMono(driverType)}
      />
      <Separator />
      <h3 className="text-sm font-semibold">Set</h3>
      <Field label="Label">
        <Input value={set.label} onChange={(e) => onSetChange({ label: e.target.value })} />
      </Field>
      <Field label="Description">
        <Textarea
          value={set.description}
          onChange={(e) => onSetChange({ description: e.target.value })}
          placeholder="What this animation is for"
        />
      </Field>
      <div className="grid grid-cols-2 gap-3">
        <Field label="Loops" hint="0 = forever">
          <NumberInput value={set.loopCount} onChange={(loopCount) => onSetChange({ loopCount: Math.max(0, loopCount) })} />
        </Field>
        <Field label="Default ms" hint="For new frames">
          <NumberInput value={set.frameTime} onChange={(frameTime) => onSetChange({ frameTime })} />
        </Field>
      </div>
      <p className="text-xs text-muted-foreground">Click an element on the canvas to edit it.</p>
    </div>
  )
}
