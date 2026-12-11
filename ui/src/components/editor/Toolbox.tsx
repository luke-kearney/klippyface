import { useRef, useState, type ReactNode } from 'react'
import { Link } from 'react-router'
import { ChevronRight, ClipboardPaste, GripVertical, Plus, Search } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { ScrollArea } from '@/components/ui/scroll-area'
import { Tooltip, TooltipContent, TooltipTrigger } from '@/components/ui/tooltip'
import { SPRITE_MIME } from '@/components/editor/EditorCanvas'
import { TYPE_META } from '@/components/editor/Inspector'
import { SpriteThumb } from '@/components/SpriteThumb'
import { useDataKeys } from '@/hooks/queries'
import { useStoredState } from '@/hooks/useStoredState'
import { BAR_DEFAULTS, stringifyBar } from '@/lib/bar'
import { isImage } from '@/lib/image'
import { COMMON_DATA_KEYS } from '@/lib/render'
import { groupByFolder, type Bitmap } from '@/lib/sprite'
import type { FrameElement, Sprite } from '@/lib/types'
import { cn } from '@/lib/utils'

const WIDTH_KEY = 'klippyface.editor.toolboxWidth'
const CLOSED_KEY = 'klippyface.editor.toolboxClosed'
const LAYER_MIME = 'application/x-klippyface-layer'
const MIN_WIDTH = 180
const MAX_WIDTH = 520
const DEFAULT_WIDTH = 224

/** Names of the sections and sprite folders the user has folded shut, kept in the browser. */
function useClosed() {
  const [raw, setRaw] = useStoredState<string>(CLOSED_KEY, '[]')
  let closed: string[] = []
  try {
    const parsed: unknown = JSON.parse(raw)
    if (Array.isArray(parsed)) closed = parsed.filter((x): x is string => typeof x === 'string')
  } catch {
    // unreadable: everything open
  }
  const toggle = (name: string) =>
    setRaw(JSON.stringify(closed.includes(name) ? closed.filter((c) => c !== name) : [...closed, name]))
  return { isClosed: (name: string) => closed.includes(name), toggle }
}

function Section({
  title,
  open,
  onToggle,
  action,
  children,
}: {
  title: string
  open: boolean
  onToggle: () => void
  action?: ReactNode
  children: ReactNode
}) {
  return (
    <div className="grid gap-1.5">
      <div className="flex items-center justify-between">
        <button
          onClick={onToggle}
          aria-expanded={open}
          className="flex items-center gap-1 text-xs font-medium text-muted-foreground uppercase hover:text-foreground"
        >
          <ChevronRight className={cn('size-3.5 transition-transform', open && 'rotate-90')} />
          {title}
        </button>
        {action}
      </div>
      {open && children}
    </div>
  )
}

interface Props {
  elements: FrameElement[]
  selectedId: string | null
  onSelect: (id: string) => void
  /** Element ids back to front, as the frame keeps them. */
  onReorder: (ids: string[]) => void
  /** Puts the copied layer on this frame; absent when nothing has been copied. */
  onPaste?: () => void
  onAdd: (el: Pick<FrameElement, 'type' | 'value'> & Partial<FrameElement>) => void
  onAddSprite: (id: string) => void
  spriteList: Sprite[]
  sprites: Map<string, Bitmap>
  panelWidth: number
  disabled: boolean
}

/** The editor's left sidebar: the frame's layers, new elements, and the sprite palette. */
export function Toolbox({
  elements,
  selectedId,
  onSelect,
  onReorder,
  onPaste,
  onAdd,
  onAddSprite,
  spriteList,
  sprites,
  panelWidth,
  disabled,
}: Props) {
  const [storedWidth, setStoredWidth] = useStoredState<string>(WIDTH_KEY, String(DEFAULT_WIDTH))
  const [liveWidth, setLiveWidth] = useState<number | null>(null)
  const width = liveWidth ?? Math.min(MAX_WIDTH, Math.max(MIN_WIDTH, parseInt(storedWidth) || DEFAULT_WIDTH))
  const resize = useRef<{ startX: number; startWidth: number } | null>(null)
  const { isClosed, toggle } = useClosed()

  return (
    <aside className="relative hidden shrink-0 flex-col border-r lg:flex" style={{ width }}>
      <ScrollArea className="min-h-0 flex-1">
        <div className="grid gap-4 p-3">
          <Section
            title="Layers"
            open={!isClosed('layers')}
            onToggle={() => toggle('layers')}
            action={
              onPaste && (
                <button
                  onClick={onPaste}
                  disabled={disabled}
                  title="Paste the copied layer onto this frame (Ctrl+V)"
                  className="flex items-center gap-1 text-xs text-muted-foreground hover:text-foreground disabled:opacity-50"
                >
                  <ClipboardPaste className="size-3.5" /> Paste
                </button>
              )
            }
          >
            <LayerList
              elements={elements}
              selectedId={selectedId}
              onSelect={onSelect}
              onReorder={onReorder}
              spriteList={spriteList}
              disabled={disabled}
            />
          </Section>

          <Section title="Add" open={!isClosed('add')} onToggle={() => toggle('add')}>
            <Button
              variant="outline"
              size="sm"
              className="justify-start"
              onClick={() => onAdd({ type: 'text', value: 'Hello' })}
              disabled={disabled}
            >
              <TYPE_META.text.icon /> Text
            </Button>
            <Button
              variant="outline"
              size="sm"
              className="justify-start"
              onClick={() => onAdd({ type: 'datavalue', value: COMMON_DATA_KEYS[0].key })}
              disabled={disabled}
            >
              <TYPE_META.datavalue.icon /> Printer value
            </Button>
            <Button
              variant="outline"
              size="sm"
              className="justify-start"
              onClick={() =>
                onAdd({
                  type: 'bar',
                  value: 'print_stats.progress',
                  barConfig: stringifyBar({ ...BAR_DEFAULTS, w: Math.max(8, Math.floor(panelWidth * 0.6)) }),
                })
              }
              disabled={disabled}
            >
              <TYPE_META.bar.icon /> Bar
            </Button>
          </Section>

          <Section
            title="Sprites"
            open={!isClosed('sprites')}
            onToggle={() => toggle('sprites')}
            action={
              <Link to="/sprites" className="text-xs text-muted-foreground hover:text-foreground">
                Manage
              </Link>
            }
          >
            <SpritePalette
              spriteList={spriteList.filter((s) => !isImage(s))}
              sprites={sprites}
              onAddSprite={onAddSprite}
              disabled={disabled}
              isClosed={(folder) => isClosed(`folder:${folder}`)}
              onToggle={(folder) => toggle(`folder:${folder}`)}
              empty={{ to: '/sprites', text: 'Draw a sprite first' }}
              noun="sprites"
            />
          </Section>

          <Section
            title="Images"
            open={!isClosed('images')}
            onToggle={() => toggle('images')}
            action={
              <Link to="/images" className="text-xs text-muted-foreground hover:text-foreground">
                Manage
              </Link>
            }
          >
            <SpritePalette
              spriteList={spriteList.filter(isImage)}
              sprites={sprites}
              onAddSprite={onAddSprite}
              disabled={disabled}
              isClosed={(folder) => isClosed(`imagefolder:${folder}`)}
              onToggle={(folder) => toggle(`imagefolder:${folder}`)}
              empty={{ to: '/images', text: 'Import a picture first' }}
              noun="images"
            />
          </Section>
        </div>
      </ScrollArea>

      {/* Drag the edge to resize; double-click puts it back */}
      <div
        role="separator"
        aria-orientation="vertical"
        aria-label="Resize sidebar"
        className={cn(
          'absolute inset-y-0 -right-1 z-10 w-2 cursor-col-resize touch-none transition-colors hover:bg-primary/30',
          liveWidth !== null && 'bg-primary/40',
        )}
        onPointerDown={(e) => {
          e.currentTarget.setPointerCapture(e.pointerId)
          resize.current = { startX: e.clientX, startWidth: width }
          setLiveWidth(width)
        }}
        onPointerMove={(e) => {
          const r = resize.current
          if (r) setLiveWidth(Math.min(MAX_WIDTH, Math.max(MIN_WIDTH, r.startWidth + e.clientX - r.startX)))
        }}
        onPointerUp={() => {
          if (resize.current && liveWidth !== null) setStoredWidth(String(liveWidth))
          resize.current = null
          setLiveWidth(null)
        }}
        onDoubleClick={() => setStoredWidth(String(DEFAULT_WIDTH))}
      />
    </aside>
  )
}

/** What a layer is, in words: the text, the sprite's name, or the printer value's label. */
function useLayerName(spriteList: Sprite[]) {
  const { data } = useDataKeys()
  const keyLabel = (key: string) => (data ?? COMMON_DATA_KEYS).find((k) => k.key === key)?.label ?? key
  return (el: FrameElement) => {
    if (el.type === 'sprite') {
      const sprite = spriteList.find((s) => s.id === el.value)
      return sprite?.label || el.value || '—'
    }
    if (el.type === 'datavalue') return keyLabel(el.value)
    if (el.type === 'bar') return `Bar · ${keyLabel(el.value)}`
    return el.value || '—'
  }
}

/** The frame's elements, front-most first. Drag a row by its grip to change what's drawn over what. */
function LayerList({
  elements,
  selectedId,
  onSelect,
  onReorder,
  spriteList,
  disabled,
}: Pick<Props, 'elements' | 'selectedId' | 'onSelect' | 'onReorder' | 'spriteList' | 'disabled'>) {
  const layerName = useLayerName(spriteList)
  const [dragId, setDragId] = useState<string | null>(null)
  /** Where a dragged row would land: before or after the row with this id. */
  const [drop, setDrop] = useState<{ id: string; after: boolean } | null>(null)
  const rows = [...elements].reverse()

  /** Above or below the middle of the row the pointer is over. */
  const place = (e: React.DragEvent<HTMLElement>, id: string) => {
    const r = e.currentTarget.getBoundingClientRect()
    return { id, after: e.clientY > r.top + r.height / 2 }
  }

  // The landing place comes from the drop itself: the last drag-over's state may not have rendered yet
  const finish = (drop: { id: string; after: boolean } | null) => {
    if (dragId && drop && drop.id !== dragId) {
      const ids = rows.map((r) => r.id).filter((id) => id !== dragId)
      const at = ids.indexOf(drop.id) + (drop.after ? 1 : 0)
      ids.splice(at, 0, dragId)
      // Rows are front-most first; the frame keeps elements back to front
      const next = ids.reverse()
      if (next.some((id, i) => id !== elements[i]?.id)) onReorder(next)
    }
    setDragId(null)
    setDrop(null)
  }

  if (elements.length === 0) return <span className="text-xs text-muted-foreground">Empty frame</span>

  return (
    <div className="grid" onDragLeave={(e) => e.currentTarget === e.target && setDrop(null)}>
      {rows.map((el) => {
        const M = TYPE_META[el.type] ?? TYPE_META.text
        const name = layerName(el)
        return (
          <div
            key={el.id}
            role="button"
            tabIndex={0}
            title={el.type === 'text' ? undefined : el.value}
            draggable={!disabled}
            onClick={() => onSelect(el.id)}
            onKeyDown={(e) => {
              if (e.key === 'Enter' || e.key === ' ') {
                e.preventDefault()
                onSelect(el.id)
              }
            }}
            onDragStart={(e) => {
              e.dataTransfer.setData(LAYER_MIME, el.id)
              e.dataTransfer.effectAllowed = 'move'
              setDragId(el.id)
            }}
            onDragOver={(e) => {
              if (!dragId) return
              e.preventDefault()
              e.dataTransfer.dropEffect = 'move'
              const over = place(e, el.id)
              if (drop?.id !== over.id || drop.after !== over.after) setDrop(over)
            }}
            onDrop={(e) => {
              e.preventDefault()
              finish(place(e, el.id))
            }}
            onDragEnd={() => finish(null)}
            className={cn(
              'group relative flex cursor-pointer items-center gap-1.5 rounded-md py-1.5 pr-2 pl-1 text-left text-sm hover:bg-accent',
              el.id === selectedId && 'bg-accent font-medium',
              el.id === dragId && 'opacity-40',
            )}
          >
            {drop?.id === el.id && dragId !== el.id && (
              <span
                className={cn('pointer-events-none absolute inset-x-1 h-0.5 rounded bg-primary', drop.after ? '-bottom-px' : '-top-px')}
              />
            )}
            <GripVertical
              className={cn('size-3.5 shrink-0 text-muted-foreground/50 group-hover:text-muted-foreground', !disabled && 'cursor-grab')}
            />
            <M.icon className="size-3.5 shrink-0 text-muted-foreground" />
            <span className="truncate">{name}</span>
          </div>
        )
      })}
    </div>
  )
}

/** Sprites or images by folder, to click or drag onto the canvas; folders fold away and a filter narrows them. */
function SpritePalette({
  spriteList,
  sprites,
  onAddSprite,
  disabled,
  isClosed,
  onToggle,
  empty,
  noun,
}: Pick<Props, 'spriteList' | 'sprites' | 'onAddSprite' | 'disabled'> & {
  isClosed: (folder: string) => boolean
  onToggle: (folder: string) => void
  /** Where to send someone with nothing to pick from. */
  empty: { to: string; text: string }
  /** "sprites" or "images", for the filter box. */
  noun: string
}) {
  const [filter, setFilter] = useState('')
  const query = filter.trim().toLowerCase()
  const shown = query
    ? spriteList.filter((s) => `${s.label} ${s.id} ${s.folder}`.toLowerCase().includes(query))
    : spriteList
  const folders = groupByFolder(shown)
  const named = groupByFolder(spriteList).length > 1 || spriteList.some((s) => s.folder.trim())

  if (spriteList.length === 0)
    return (
      <Link to={empty.to} className="rounded-md border border-dashed p-3 text-center text-xs text-muted-foreground">
        <Plus className="mx-auto mb-1 size-4" />
        {empty.text}
      </Link>
    )

  return (
    <>
      <div className="relative">
        <Search className="pointer-events-none absolute top-1/2 left-2 size-3.5 -translate-y-1/2 text-muted-foreground" />
        <Input
          value={filter}
          onChange={(e) => setFilter(e.target.value)}
          placeholder={`Filter ${noun}`}
          aria-label={`Filter ${noun}`}
          className="h-8 pl-7 text-xs"
        />
      </div>
      {shown.length === 0 && <span className="text-xs text-muted-foreground">Nothing matches “{filter.trim()}”</span>}
      {folders.map(([folder, list]) => {
        // A filter shows every match, folded or not
        const open = !!query || !named || !isClosed(folder)
        return (
          <div key={folder} className="grid gap-1">
            {named && (
              <button
                onClick={() => onToggle(folder)}
                aria-expanded={open}
                className={cn(
                  'flex items-center gap-1 truncate text-left text-[11px] text-muted-foreground hover:text-foreground',
                  !folder && 'italic',
                )}
              >
                <ChevronRight className={cn('size-3 shrink-0 transition-transform', open && 'rotate-90')} />
                <span className="truncate">{folder || 'Unfiled'}</span>
                <span className="ml-auto pl-1 not-italic tabular-nums">{list.length}</span>
              </button>
            )}
            {open && (
              <div className="grid gap-1.5" style={{ gridTemplateColumns: 'repeat(auto-fill, minmax(3.5rem, 1fr))' }}>
                {list.map((s) => (
                  <Tooltip key={s.id}>
                    <TooltipTrigger asChild>
                      <button
                        draggable={!disabled}
                        onDragStart={(e) => {
                          e.dataTransfer.setData(SPRITE_MIME, s.id)
                          e.dataTransfer.effectAllowed = 'copy'
                        }}
                        onClick={() => !disabled && onAddSprite(s.id)}
                        className="grid aspect-square cursor-grab place-items-center rounded-md border bg-black p-1 hover:border-primary active:cursor-grabbing"
                      >
                        <SpriteThumb bitmap={sprites.get(s.id)} emptyLabel={s.label || s.id} />
                      </button>
                    </TooltipTrigger>
                    <TooltipContent>
                      {s.label || s.id} · {s.width}×{s.height} — drag onto the canvas
                    </TooltipContent>
                  </Tooltip>
                ))}
              </div>
            )}
          </div>
        )
      })}
    </>
  )
}
