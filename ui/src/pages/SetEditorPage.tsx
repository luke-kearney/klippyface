import { useCallback, useEffect, useMemo, useState } from 'react'
import { Link, useParams } from 'react-router'
import { toast } from 'sonner'
import { ChevronRight, Cloud, CloudAlert, CloudCheck, CloudUpload, Grid3x3, Layers2, Magnet, Pause, Play, RefreshCw } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { ScrollArea } from '@/components/ui/scroll-area'
import { Select, SelectContent, SelectGroup, SelectItem, SelectLabel, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Separator } from '@/components/ui/separator'
import { Toggle } from '@/components/ui/toggle'
import { Tooltip, TooltipContent, TooltipTrigger } from '@/components/ui/tooltip'
import { ErrorState, Loading } from '@/components/common'
import { DISPLAY_PROFILES, useFramePlayback } from '@/components/DisplayPreview'
import { EditorCanvas } from '@/components/editor/EditorCanvas'
import { Filmstrip } from '@/components/editor/Filmstrip'
import { ElementInspector, FrameInspector } from '@/components/editor/Inspector'
import { Toolbox } from '@/components/editor/Toolbox'
import { useSpriteBitmaps, useSprites } from '@/hooks/queries'
import { useSetDocument, type SetDocument } from '@/hooks/useSetDocument'
import { useStoredState } from '@/hooks/useStoredState'
import { copiedLayer, copyLayer, type CopiedLayer } from '@/lib/layerClipboard'
import type { FrameElement } from '@/lib/types'
import { cn } from '@/lib/utils'

const PROFILE_KEY = 'klippyface.editor.profile'
const SNAP_KEY = 'klippyface.editor.snap'

const isTyping = (t: EventTarget | null) =>
  t instanceof HTMLElement && (t.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(t.tagName))

export function SetEditorPage() {
  const { groupId = '', setId = '' } = useParams()
  const doc = useSetDocument(groupId, setId)
  const { data: spriteList = [] } = useSprites()
  const sprites = useSpriteBitmaps()

  const [profileId, setProfileId] = useStoredState(PROFILE_KEY, DISPLAY_PROFILES[0].id)
  const profile = DISPLAY_PROFILES.find((p) => p.id === profileId) ?? DISPLAY_PROFILES[0]
  // A group drawn for a specific display opens at that size; others keep the last pick
  const groupProfile = doc.group?.profile
  useEffect(() => {
    if (groupProfile && DISPLAY_PROFILES.some((p) => p.id === groupProfile)) setProfileId(groupProfile)
  }, [groupProfile])
  const [playing, setPlaying] = useState(false)
  const [speed, setSpeed] = useState('1')
  const [onion, setOnion] = useState(false)
  /** 'prev' | 'next' follow the current frame; 'frame:<id>' pins any frame in the group. */
  const [onionSource, setOnionSource] = useState('prev')
  const [grid, setGrid] = useState(true)
  const [snap, setSnap] = useStoredState<'on' | 'off'>(SNAP_KEY, 'on')
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [current, setCurrent] = useFramePlayback(doc.frames, playing, parseFloat(speed), doc.set?.frameTime)

  const frame = doc.frames[current]

  // This set's frames come from the live document (unsaved edits included); other
  // sets in the group from the server copy.
  const otherSets = (doc.group?.sets ?? []).filter((s) => s.id !== setId && s.frames?.length)
  const onionFrame = (() => {
    if (!onion || playing) return undefined
    if (onionSource === 'prev') return doc.frames[current - 1]
    if (onionSource === 'next') return doc.frames[current + 1]
    const id = onionSource.slice('frame:'.length)
    return doc.frames.find((f) => f.id === id) ?? otherSets.flatMap((s) => s.frames ?? []).find((f) => f.id === id)
  })()
  const onionPinMissing =
    onionSource.startsWith('frame:') &&
    !doc.frames.concat(otherSets.flatMap((s) => s.frames ?? [])).some((f) => `frame:${f.id}` === onionSource)
  const elements = useMemo(() => frame?.elements ?? [], [frame])
  const selected = elements.find((e) => e.id === selectedId) ?? null

  useEffect(() => {
    if (selectedId && !selected) setSelectedId(null)
  }, [selectedId, selected])

  // A pinned frame that was deleted falls back to the previous frame.
  useEffect(() => {
    if (onionPinMissing && !doc.loading) setOnionSource('prev')
  }, [onionPinMissing, doc.loading])

  const addElement = useCallback(
    async (el: Pick<FrameElement, 'type' | 'value'> & Partial<FrameElement>) => {
      if (!frame) return
      const created = await doc.addElement(frame.id, {
        label: '',
        color: '#FFFFFF',
        x: Math.floor(profile.width / 2),
        y: Math.floor(profile.height / 2),
        size: 1,
        ...el,
      })
      if (created) setSelectedId(created.id)
    },
    [frame, doc, profile.width, profile.height],
  )

  const addSprite = (id: string, x?: number, y?: number) => {
    const s = sprites.get(id)
    addElement({
      type: 'sprite',
      value: id,
      x: x ?? Math.floor((profile.width - (s?.width ?? 0)) / 2),
      y: y ?? Math.floor((profile.height - (s?.height ?? 0)) / 2),
    })
  }

  const duplicateElement = (el: FrameElement) =>
    addElement({
      type: el.type,
      value: el.value,
      label: el.label,
      color: el.color,
      colorKey: el.colorKey,
      x: el.x + 4,
      y: el.y + 4,
      size: el.size,
      width: el.width,
      height: el.height,
      barConfig: el.barConfig,
      format: el.format,
    })

  // A copied layer waits in the browser, so it can be pasted into another frame, set or group
  const [clip, setClip] = useState<CopiedLayer | null>(copiedLayer)
  useEffect(() => {
    // Copied in another tab, or before this one came back into view
    const refresh = () => setClip(copiedLayer())
    window.addEventListener('storage', refresh)
    window.addEventListener('focus', refresh)
    return () => {
      window.removeEventListener('storage', refresh)
      window.removeEventListener('focus', refresh)
    }
  }, [])

  const copySelected = (el: FrameElement) => {
    setClip(copyLayer(el))
    toast.success('Layer copied', { description: 'Paste it into any frame with Ctrl+V.' })
  }

  const pasteLayer = () => {
    const layer = copiedLayer()
    if (!layer || !frame) return
    // Pasted where it was copied from, it would hide the original: step it aside
    const onTop = elements.some((e) => e.type === layer.type && e.value === layer.value && e.x === layer.x && e.y === layer.y)
    addElement({ ...layer, x: layer.x + (onTop ? 4 : 0), y: layer.y + (onTop ? 4 : 0) })
  }

  const moveLayer = (el: FrameElement, dir: -1 | 1) => {
    if (!frame) return
    const ids = elements.map((e) => e.id)
    const i = ids.indexOf(el.id)
    const j = i + dir
    if (j < 0 || j >= ids.length) return
    ;[ids[i], ids[j]] = [ids[j], ids[i]]
    doc.reorderElements(frame.id, ids)
  }

  const duplicateFrame = async () => {
    if (!frame) return
    const f = await doc.addFrame(current, frame)
    if (f) setCurrent(current + 1)
  }

  // Keyboard shortcuts
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const mod = e.ctrlKey || e.metaKey
      // Works from inspector fields too, instead of the browser's Save page.
      if (mod && e.key.toLowerCase() === 's') {
        e.preventDefault()
        doc.sync.now()
        return
      }
      if (isTyping(e.target)) return
      if (e.key === ' ') {
        e.preventDefault()
        setPlaying((p) => !p)
        return
      }
      if (playing) return
      if (e.key === '[' || e.key === ',') setCurrent((c) => Math.max(0, c - 1))
      if (e.key === ']' || e.key === '.') setCurrent((c) => Math.min(doc.frames.length - 1, c + 1))
      if (mod && e.shiftKey && e.key.toLowerCase() === 'd') {
        e.preventDefault()
        duplicateFrame()
        return
      }
      // Paste needs no selection: the layer lands on the frame being shown
      if (mod && !e.shiftKey && e.key.toLowerCase() === 'v' && frame) {
        e.preventDefault()
        pasteLayer()
        return
      }
      if (!selected || !frame) return
      // Text highlighted on the page is what Ctrl+C is for, not the layer
      if (mod && !e.shiftKey && e.key.toLowerCase() === 'c' && !window.getSelection()?.toString()) {
        e.preventDefault()
        copySelected(selected)
        return
      }
      const step = e.shiftKey ? 8 : 1
      const nudge: Record<string, [number, number]> = {
        ArrowLeft: [-step, 0],
        ArrowRight: [step, 0],
        ArrowUp: [0, -step],
        ArrowDown: [0, step],
      }
      if (nudge[e.key]) {
        e.preventDefault()
        const [dx, dy] = nudge[e.key]
        doc.updateElement(frame.id, selected.id, { x: selected.x + dx, y: selected.y + dy })
      } else if (e.key === 'Delete' || e.key === 'Backspace') {
        e.preventDefault()
        doc.deleteElement(frame.id, selected.id)
      } else if (mod && e.key.toLowerCase() === 'd') {
        e.preventDefault()
        duplicateElement(selected)
      } else if (e.key === 'Escape') {
        setSelectedId(null)
      }
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  })

  if (doc.loading) return <Loading />
  if (doc.error || !doc.set)
    return (
      <div className="p-8">
        <ErrorState error={doc.error ?? new Error('Set not found')} />
      </div>
    )

  return (
    <div className="flex h-full flex-col">
      {/* Top bar */}
      <header className="flex flex-wrap items-center gap-2 border-b px-4 py-2">
        <div className="flex min-w-0 items-center gap-1 text-sm">
          <Link to="/groups" className="text-muted-foreground hover:text-foreground">
            Groups
          </Link>
          <ChevronRight className="size-3.5 text-muted-foreground" />
          <Link to={`/groups/${groupId}`} className="truncate text-muted-foreground hover:text-foreground">
            {doc.group?.label || groupId}
          </Link>
          <ChevronRight className="size-3.5 text-muted-foreground" />
          <span className="truncate font-medium">{doc.set.label || 'Untitled set'}</span>
        </div>
        <SyncIndicator saving={doc.saving} sync={doc.sync} />

        <div className="ml-auto flex items-center gap-1">
          <Select value={profile.id} onValueChange={setProfileId}>
            <SelectTrigger size="sm" className="w-44">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {DISPLAY_PROFILES.map((p) => (
                <SelectItem key={p.id} value={p.id}>
                  {p.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          <Separator orientation="vertical" className="mx-1 !h-6" />
          <Tooltip>
            <TooltipTrigger asChild>
              <Toggle size="sm" pressed={grid} onPressedChange={setGrid} aria-label="Pixel grid">
                <Grid3x3 />
              </Toggle>
            </TooltipTrigger>
            <TooltipContent>Pixel grid</TooltipContent>
          </Tooltip>
          <Tooltip>
            <TooltipTrigger asChild>
              <Toggle size="sm" pressed={onion} onPressedChange={setOnion} aria-label="Onion skin">
                <Layers2 />
              </Toggle>
            </TooltipTrigger>
            <TooltipContent>Onion skin: overlay another frame</TooltipContent>
          </Tooltip>
          {onion && (
            <Select value={onionSource} onValueChange={setOnionSource}>
              <SelectTrigger size="sm" className="w-36" aria-label="Onion skin frame">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value="prev">Previous frame</SelectItem>
                <SelectItem value="next">Next frame</SelectItem>
                <SelectGroup>
                  <SelectLabel>This set</SelectLabel>
                  {doc.frames.map((f, i) => (
                    <SelectItem key={f.id} value={`frame:${f.id}`}>
                      Frame {i + 1}
                    </SelectItem>
                  ))}
                </SelectGroup>
                {otherSets.map((s) => (
                  <SelectGroup key={s.id}>
                    <SelectLabel>{s.label || 'Untitled set'}</SelectLabel>
                    {s.frames!.map((f, i) => (
                      <SelectItem key={f.id} value={`frame:${f.id}`}>
                        {s.label || 'Untitled set'} · {i + 1}
                      </SelectItem>
                    ))}
                  </SelectGroup>
                ))}
              </SelectContent>
            </Select>
          )}
          <Tooltip>
            <TooltipTrigger asChild>
              <Toggle size="sm" pressed={snap === 'on'} onPressedChange={(p) => setSnap(p ? 'on' : 'off')} aria-label="Snap">
                <Magnet />
              </Toggle>
            </TooltipTrigger>
            <TooltipContent>Snap to centre and other elements (hold Alt to bypass)</TooltipContent>
          </Tooltip>
          <Separator orientation="vertical" className="mx-1 !h-6" />
          <Select value={speed} onValueChange={setSpeed}>
            <SelectTrigger size="sm" className="w-20">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {['0.25', '0.5', '1', '2'].map((s) => (
                <SelectItem key={s} value={s}>
                  {s}×
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          <Button size="sm" onClick={() => setPlaying((p) => !p)} className="w-24">
            {playing ? <Pause /> : <Play />} {playing ? 'Pause' : 'Play'}
          </Button>
        </div>
      </header>

      <div className="flex min-h-0 flex-1">
        <Toolbox
          elements={elements}
          selectedId={selectedId}
          onSelect={setSelectedId}
          onReorder={(ids) => frame && doc.reorderElements(frame.id, ids)}
          onPaste={clip && frame ? pasteLayer : undefined}
          onAdd={addElement}
          onAddSprite={(id) => addSprite(id)}
          spriteList={spriteList}
          sprites={sprites}
          panelWidth={profile.width}
          disabled={playing}
        />

        {/* Canvas */}
        <main className="min-w-0 flex-1 bg-[radial-gradient(circle_at_center,var(--color-muted)_0,transparent_70%)] p-4">
          <EditorCanvas
            frame={frame}
            onionFrame={onionFrame}
            sprites={sprites}
            profile={profile}
            selectedId={playing ? null : selectedId}
            interactive={!playing}
            showGrid={grid && !playing}
            snap={snap === 'on'}
            onSelect={setSelectedId}
            onMove={(el, x, y, done) => frame && doc.updateElement(frame.id, el.id, { x, y }, done)}
            onResize={(el, box, done) => frame && doc.updateElement(frame.id, el.id, box, done)}
            onDropSprite={(id, x, y) => addSprite(id, x, y)}
          />
        </main>

        {/* Inspector */}
        <aside className="hidden w-72 shrink-0 border-l md:block">
          <ScrollArea className="h-full">
            <div className="p-4">
              {selected && frame ? (
                <ElementInspector
                  key={selected.id}
                  element={selected}
                  index={elements.indexOf(selected)}
                  count={elements.length}
                  spriteList={spriteList}
                  driverType={profile.driverType}
                  panel={{ width: profile.width, height: profile.height }}
                  onChange={(patch) => doc.updateElement(frame.id, selected.id, patch)}
                  onMove={(dir) => moveLayer(selected, dir)}
                  onDuplicate={() => duplicateElement(selected)}
                  onCopy={() => copySelected(selected)}
                  onDelete={() => doc.deleteElement(frame.id, selected.id)}
                />
              ) : frame ? (
                <FrameInspector
                  frame={frame}
                  index={current}
                  set={doc.set}
                  driverType={profile.driverType}
                  onFrameChange={(patch) => doc.updateFrame(frame.id, patch)}
                  onSetChange={doc.updateSet}
                />
              ) : (
                <p className="text-sm text-muted-foreground">This set has no frames yet. Add one below.</p>
              )}
            </div>
          </ScrollArea>
        </aside>
      </div>

      <Filmstrip
        frames={doc.frames}
        current={current}
        onionId={onionFrame?.id}
        playing={playing}
        sprites={sprites}
        profile={profile}
        onSelect={(i) => {
          setPlaying(false)
          setCurrent(i)
        }}
        onReorder={doc.reorderFrames}
        onAdd={async () => {
          const f = await doc.addFrame(doc.frames.length ? current : -1)
          if (f) setCurrent(doc.frames.length ? current + 1 : 0)
        }}
        onDuplicate={duplicateFrame}
        onDelete={() => {
          if (!frame) return
          doc.deleteFrame(frame.id)
          setCurrent(Math.max(0, current - 1))
        }}
      />
    </div>
  )
}

/** Save + node sync state, with a Sync now button while displays are behind. */
function SyncIndicator({ saving, sync }: { saving: boolean; sync: SetDocument['sync'] }) {
  const [now, setNow] = useState(Date.now())
  useEffect(() => {
    if (sync.status !== 'pending') return
    const t = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(t)
  }, [sync.status])
  const secs = sync.dueAt ? Math.max(0, Math.ceil((sync.dueAt - now) / 1000)) : 0

  const [Icon, text, tone] = saving
    ? [CloudUpload, 'Saving…', 'text-muted-foreground']
    : sync.status === 'syncing'
      ? [RefreshCw, 'Syncing to displays…', 'text-muted-foreground']
      : sync.status === 'failed'
        ? [CloudAlert, 'Sync failed', 'text-destructive']
        : sync.status === 'pending'
          ? [Cloud, `Saved · displays sync in ${secs}s`, 'text-amber-500']
          : [CloudCheck, 'Synced to displays', 'text-muted-foreground/60']

  return (
    <div className="ml-2 flex items-center gap-1.5">
      <span className={cn('flex items-center gap-1 text-xs', tone)}>
        <Icon className={cn('size-3.5', (saving || sync.status === 'syncing') && 'animate-pulse')} />
        {text}
      </span>
      {(sync.status === 'pending' || sync.status === 'failed') && (
        <Tooltip>
          <TooltipTrigger asChild>
            <Button size="sm" variant="outline" className="h-6 px-2 text-xs" onClick={() => sync.now()} disabled={saving}>
              {sync.status === 'failed' ? 'Retry' : 'Sync now'}
            </Button>
          </TooltipTrigger>
          <TooltipContent>Push your saved edits to assigned displays now (Ctrl+S)</TooltipContent>
        </Tooltip>
      )}
    </div>
  )
}
