import { useEffect, useState, type ReactNode } from 'react'
import { useNavigate, useParams } from 'react-router'
import { useQuery } from '@tanstack/react-query'
import { Monitor, Pencil, Plus, Save, Sparkles, Trash2 } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Input } from '@/components/ui/input'
import { Select, SelectContent, SelectGroup, SelectItem, SelectLabel, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Slider } from '@/components/ui/slider'
import { Textarea } from '@/components/ui/textarea'
import {
  ConfirmDelete,
  EmptyState,
  ErrorState,
  Field,
  FirmwareUpdateBadge,
  ChipTemp,
  configErrorText,
  NodeMemory,
  Loading,
  Page,
  PageHeader,
  OnlineBadge,
  relativeTime,
} from '@/components/common'
import { DisplayDialog, busSummary, parseBus } from '@/components/DisplayDialog'
import { SetPlayer, profileById } from '@/components/DisplayPreview'
import { keys, useApiMutation, useGroups, useNode, usePrinters, useSpriteBitmaps } from '@/hooks/queries'
import { api } from '@/lib/api'
import { cn } from '@/lib/utils'
import type { Assignment, Group, Node, NodeDisplay } from '@/lib/types'

export function NodeDetailPage() {
  const { nodeId = '' } = useParams()
  const navigate = useNavigate()
  const { data: node, isLoading, error } = useNode(nodeId)

  const remove = useApiMutation(() => api.deleteNode(nodeId), {
    invalidate: [keys.nodes],
    success: 'Node deleted',
    onSuccess: () => navigate('/nodes'),
  })

  if (isLoading) return <Loading />
  if (error || !node)
    return (
      <Page>
        <ErrorState error={error ?? new Error('Node not found')} />
      </Page>
    )

  return (
    <Page>
      <PageHeader
        crumbs={[{ label: 'Nodes', to: '/nodes' }]}
        title={
          <span className="flex items-center gap-3">
            {node.friendlyName || 'Unnamed node'}
            <OnlineBadge online={node.isOnline} />
            <FirmwareUpdateBadge node={node} />
          </span>
        }
        description={
          <>
            <code>{node.macAddress}</code> · seen {relativeTime(node.lastSeen)} · config v{node.lastConfigVersion}
            {node.board && (
              <>
                {' '}· board <code>{node.board}</code>
              </>
            )}
            {node.firmwareVersion && <> · fw {node.firmwareVersion}</>}
            {(node.chipTemperature != null || node.chipTemperatureSupported === false) && (
              <>
                {' '}· <ChipTemp node={node} />
              </>
            )}
            {node.configBytes != null && <> · faces {Math.max(1, Math.round(node.configBytes / 1024))} KB</>}
            {node.memory && (
              <>
                {' '}· <NodeMemory node={node} />
              </>
            )}
          </>
        }
        actions={
          <ConfirmDelete
            title="Delete node?"
            description="Its displays and assignments are removed too. The device will be rejected until re-added."
            onConfirm={() => remove.mutateAsync(undefined)}
          >
            <Button variant="outline" size="sm">
              <Trash2 /> Delete
            </Button>
          </ConfirmDelete>
        }
      />

      {node.configError && (
        <div role="alert" className="mb-6 rounded-lg border border-destructive/40 bg-destructive/10 px-4 py-3 text-sm">
          <div className="font-medium text-destructive">This display couldn't load its latest config</div>
          <p className="mt-1 text-muted-foreground">
            It reported that {configErrorText(node.configError)}. It is still showing the previous config, so changes made
            since then, such as assignments and brightness, haven't taken effect.
          </p>
        </div>
      )}
      {node.configWarning && (
        <div
          role="alert"
          className={cn(
            'mb-6 rounded-lg border px-4 py-3 text-sm',
            node.configWarning.level === 'error' ? 'border-destructive/40 bg-destructive/10' : 'border-amber-500/40 bg-amber-500/10',
          )}
        >
          <div className={cn('font-medium', node.configWarning.level === 'error' ? 'text-destructive' : 'text-amber-500')}>
            {node.configWarning.level === 'error' ? 'Too much for this board' : 'A lot for this board'}
          </div>
          <p className="mt-1 text-muted-foreground">{node.configWarning.message}</p>
        </div>
      )}

      <div className="grid gap-6 lg:grid-cols-[320px_1fr]">
        <NodeDetailsCard node={node} />
        <div className="grid gap-4">
          <div className="flex items-center justify-between">
            <h2 className="text-lg font-semibold">Displays</h2>
            <DisplayDialog nodeId={node.id} board={node.board} sortOrder={node.displays?.length ?? 0}>
              <Button size="sm">
                <Plus /> Add display
              </Button>
            </DisplayDialog>
          </div>
          {node.displays?.length === 0 && (
            <EmptyState icon={<Monitor />} title="No displays">
              Add the panels wired to this node, then choose what each one shows.
            </EmptyState>
          )}
          {node.displays?.map((d) => (
            <DisplayCard
              key={d.id}
              node={node}
              display={d}
              assignment={node.assignments?.find((a) => a.displayId === d.id)}
            />
          ))}
        </div>
      </div>
    </Page>
  )
}

/** Screen sleep choices, in seconds; 0 never sleeps. */
const SLEEP_OPTIONS: { value: number; label: string }[] = [
  { value: 60, label: '1 minute' },
  { value: 300, label: '5 minutes' },
  { value: 900, label: '15 minutes' },
  { value: 1800, label: '30 minutes' },
  { value: 3600, label: '1 hour' },
  { value: 0, label: 'Never' },
]

function sleepLabel(seconds: number) {
  return SLEEP_OPTIONS.find((o) => o.value === seconds)?.label ?? `${seconds} seconds`
}

/** A 5-100 % slider that follows the saved value and reports only when released, so a drag is one save. */
function BrightnessSlider({
  value,
  onCommit,
  disabled,
  note,
  label,
}: {
  value: number
  onCommit: (v: number) => void
  disabled?: boolean
  /** Shown after the percentage, e.g. what it works out to on screen. */
  note?: ReactNode
  label: string
}) {
  const [live, setLive] = useState(value)
  useEffect(() => setLive(value), [value])
  return (
    <div className="flex h-9 items-center gap-3">
      <Slider
        aria-label={label}
        min={5}
        max={100}
        step={5}
        value={[live]}
        disabled={disabled}
        onValueChange={([v]) => setLive(v)}
        onValueCommit={([v]) => v !== value && onCommit(v)}
      />
      <span className="shrink-0 text-right font-mono text-sm whitespace-nowrap">
        {live}%{note}
      </span>
    </div>
  )
}

/** Select value for "follow the default printer" (Radix selects can't use ''). */
const DEFAULT_PRINTER = 'default'

function NodeDetailsCard({ node }: { node: Node }) {
  const { data: printers } = usePrinters()
  const savedPrinter = node.printerId ?? DEFAULT_PRINTER
  const [printer, setPrinter] = useState(savedPrinter)
  const [name, setName] = useState(node.friendlyName)
  const [description, setDescription] = useState(node.description)
  const [sleepAfter, setSleepAfter] = useState(node.sleepAfterSeconds)
  const [sleepMode, setSleepMode] = useState(node.sleepMode)
  const [sleepBrightness, setSleepBrightness] = useState(node.sleepBrightness)
  useEffect(() => {
    setName(node.friendlyName)
    setDescription(node.description)
    setSleepAfter(node.sleepAfterSeconds)
    setSleepMode(node.sleepMode)
    setSleepBrightness(node.sleepBrightness)
    setPrinter(savedPrinter)
  }, [node.friendlyName, node.description, node.sleepAfterSeconds, node.sleepMode, node.sleepBrightness, savedPrinter])
  const dirty =
    printer !== savedPrinter ||
    name !== node.friendlyName ||
    description !== node.description ||
    sleepAfter !== node.sleepAfterSeconds ||
    sleepMode !== node.sleepMode ||
    sleepBrightness !== node.sleepBrightness
  // Keep a value set outside these choices (e.g. through the API) selectable
  const sleepOptions = SLEEP_OPTIONS.some((o) => o.value === node.sleepAfterSeconds)
    ? SLEEP_OPTIONS
    : [...SLEEP_OPTIONS, { value: node.sleepAfterSeconds, label: sleepLabel(node.sleepAfterSeconds) }]

  const save = useApiMutation(
    () =>
      api.updateNode(node.id, {
        friendlyName: name.trim(),
        description,
        sleepAfterSeconds: sleepAfter,
        sleepMode,
        sleepBrightness,
        printerId: printer === DEFAULT_PRINTER ? '' : printer,
      }), {
    invalidate: [keys.nodes, keys.printers],
    success: 'Saved',
  })
  // Saved on release, on its own: the name and description being edited are left alone
  const saveBrightness = useApiMutation(
    (brightness: number) =>
      api.updateNode(node.id, { friendlyName: node.friendlyName, description: node.description, brightness }),
    { invalidate: [keys.nodes] },
  )
  const displayCount = node.displays?.length ?? 0
  const defaultPrinter = printers?.find((p) => p.isDefault)
  // With one printer there's nothing to pick, unless the node still names one
  const showPrinter = (printers?.length ?? 0) > 1 || node.printerId != null

  return (
    <Card className="h-fit">
      <CardHeader>
        <CardTitle>Details</CardTitle>
      </CardHeader>
      <CardContent>
        <form
          className="grid gap-4"
          onSubmit={(e) => {
            e.preventDefault()
            save.mutate(undefined)
          }}
        >
          <Field label="Name">
            <Input value={name} onChange={(e) => setName(e.target.value)} />
          </Field>
          <Field label="Description">
            <Textarea value={description} onChange={(e) => setDescription(e.target.value)} rows={3} />
          </Field>
          {showPrinter && (
            <Field label="Printer" hint="Whose state this node's screens show. The default is the oldest printer on the Printers page.">
              <Select value={printer} onValueChange={setPrinter}>
                <SelectTrigger className="w-full" aria-label="Printer">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value={DEFAULT_PRINTER}>
                    Default{defaultPrinter ? ` (${defaultPrinter.name})` : ''}
                  </SelectItem>
                  {printers?.map((p) => (
                    <SelectItem key={p.id} value={p.id}>
                      {p.name}
                    </SelectItem>
                  ))}
                  {node.printerId != null && !printers?.some((p) => p.id === node.printerId) && (
                    <SelectItem value={node.printerId}>Unknown printer</SelectItem>
                  )}
                </SelectContent>
              </Select>
            </Field>
          )}
          <Field label="Screen sleep" hint="The screens sleep after this long without a state change while the printer is idle or finished. They stay on while printing, paused, heating, busy or in error. A touch (on touch boards) or a short press of BOOT wakes them.">
            <Select value={String(sleepAfter)} onValueChange={(v) => setSleepAfter(Number(v))}>
              <SelectTrigger className="w-full">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {sleepOptions.map((o) => (
                  <SelectItem key={o.value} value={String(o.value)}>
                    {o.label}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </Field>
          {sleepAfter !== 0 && (
            <Field
              label="When asleep"
              hint={
                sleepMode === 'dim'
                  ? 'Dimmed screens keep drawing, and show the group on a display\'s "Asleep" trigger if it has one. Prefer Screen off on OLEDs: they barely dim and a still image can burn in.'
                  : undefined
              }
            >
              <Select value={sleepMode} onValueChange={(v) => setSleepMode(v as Node['sleepMode'])}>
                <SelectTrigger className="w-full" aria-label="When asleep">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value="off">Screen off</SelectItem>
                  <SelectItem value="dim">Dim the screen</SelectItem>
                </SelectContent>
              </Select>
              {sleepMode === 'dim' && (
                <div className="flex h-9 items-center gap-3">
                  <Slider
                    aria-label="Brightness while asleep"
                    min={1}
                    max={30}
                    step={1}
                    value={[Math.min(sleepBrightness, 30)]}
                    onValueChange={([v]) => setSleepBrightness(v)}
                  />
                  <span className="shrink-0 font-mono text-sm">{sleepBrightness}%</span>
                </div>
              )}
            </Field>
          )}
          <Field
            label="Brightness"
            hint={
              displayCount > 1
                ? 'Dims every screen on this node. Each display\'s own brightness is a share of this.'
                : 'Applies when you release the slider.'
            }
          >
            <BrightnessSlider label="Node brightness" value={node.brightness} onCommit={(v) => saveBrightness.mutate(v)} />
          </Field>
          <Button type="submit" variant={dirty ? "default" : "secondary"} disabled={!dirty || save.isPending} className="justify-self-start">
            <Save /> {dirty ? 'Save' : 'Saved'}
          </Button>
        </form>
      </CardContent>
    </Card>
  )
}

/** Printer states the server works out (klippyface.state), in the order a print goes through them, then the node's own. */
const TRIGGERS: { key: string; label: string; dot: string }[] = [
  { key: 'state:idle', label: 'Idle', dot: 'bg-state-idle' },
  { key: 'state:busy', label: 'Busy (homing, macros)', dot: 'bg-state-busy' },
  { key: 'state:heating', label: 'Heating up', dot: 'bg-state-heating' },
  { key: 'state:printing', label: 'Printing', dot: 'bg-state-printing' },
  { key: 'state:paused', label: 'Paused', dot: 'bg-state-paused' },
  { key: 'state:complete', label: 'Complete', dot: 'bg-state-complete' },
  { key: 'state:cancelled', label: 'Cancelled', dot: 'bg-state-cancelled' },
  { key: 'state:error', label: 'Error', dot: 'bg-state-error' },
  // Fired by the node itself when its screens sleep in "dim" mode
  { key: 'screen:sleep', label: 'Asleep (dimmed)', dot: 'bg-muted-foreground' },
]
const NONE = '__none__'

function parseTriggers(json: string | undefined): Record<string, string | null> {
  try {
    const v = JSON.parse(json || '{}')
    return v && typeof v === 'object' ? v : {}
  } catch {
    return {}
  }
}

function DisplayCard({ node, display, assignment }: { node: Node; display: NodeDisplay; assignment?: Assignment }) {
  const { data: groups } = useGroups()
  const sprites = useSpriteBitmaps()
  const [defaultGroup, setDefaultGroup] = useState(assignment?.defaultGroup ?? '')
  const [triggers, setTriggers] = useState(() => parseTriggers(assignment?.triggersJson))
  const [previewGroup, setPreviewGroup] = useState<string | null>(null)

  useEffect(() => {
    setDefaultGroup(assignment?.defaultGroup ?? '')
    setTriggers(parseTriggers(assignment?.triggersJson))
  }, [assignment?.defaultGroup, assignment?.triggersJson])

  const dirty =
    defaultGroup !== (assignment?.defaultGroup ?? '') ||
    JSON.stringify(triggers) !== JSON.stringify(parseTriggers(assignment?.triggersJson))

  const shownGroup = previewGroup ?? defaultGroup
  const { data: group } = useQuery({
    queryKey: keys.group(shownGroup),
    queryFn: () => api.getGroup(shownGroup),
    enabled: !!shownGroup,
  })

  const save = useApiMutation(
    () =>
      api.upsertAssignment(node.id, display.id, {
        defaultGroup,
        // Keep any trigger keys this UI doesn't edit (e.g. macro:*), drop cleared ones.
        triggersJson: JSON.stringify(Object.fromEntries(Object.entries(triggers).filter(([, v]) => v !== ''))),
        activePreset: assignment?.activePreset ?? null,
      }),
    { invalidate: [keys.node(node.id)], success: 'Assignment saved — node will refresh' },
  )
  const starterFaces = useApiMutation(() => api.useStarterFaces(node.id, display.id), {
    invalidate: [keys.node(node.id), keys.groups],
    success: 'Starter faces assigned — node will refresh',
  })
  const remove = useApiMutation(() => api.deleteDisplay(node.id, display.id), {
    invalidate: [keys.node(node.id), keys.nodes],
    success: 'Display removed',
  })
  const saveBrightness = useApiMutation((v: number) => api.setDisplayBrightness(node.id, display.id, v), {
    invalidate: [keys.node(node.id)],
  })
  const saveRotation = useApiMutation(
    (rotation: number) => {
      const { id: _id, nodeId: _nodeId, brightness: _brightness, ...rest } = display
      return api.updateDisplay(node.id, display.id, { ...rest, rotation })
    },
    { invalidate: [keys.node(node.id)], success: 'Rotation saved — the screen restarts' },
  )

  // A node's only display follows the node's slider; panels without a backlight pin can't dim at all
  const onlyDisplay = (node.displays?.length ?? 0) <= 1
  const canDim = display.busType === 'i2c' || Number(parseBus(display.busConfig).bl ?? -1) >= 0
  const onScreen = Math.round((node.brightness * display.brightness) / 100)
  const brightnessHint = !canDim
    ? 'This display has no backlight pin (BL) set, so it can\'t be dimmed.'
    : onlyDisplay
      ? 'The only display on this node: use the node\'s brightness under Details.'
      : 'A share of the node\'s brightness. Applies when you release the slider.'

  // Groups drawn for a panel this size come first; the rest stay pickable
  const fits = (g: Group) => {
    const p = profileById(g.profile)
    return p.width === display.width && p.height === display.height
  }
  const fitting = (groups ?? []).filter(fits)
  const otherSizes = (groups ?? []).filter((g) => !fits(g))
  const groupItem = (g: Group) => (
    <SelectItem key={g.id} value={g.id}>
      {g.label || g.id}
    </SelectItem>
  )

  const groupSelect = (value: string, onChange: (v: string) => void, placeholder: string) => (
    <Select value={value || NONE} onValueChange={(v) => onChange(v === NONE ? '' : v)}>
      <SelectTrigger className="w-full min-w-0 *:data-[slot=select-value]:block *:data-[slot=select-value]:truncate">
        <SelectValue placeholder={placeholder} />
      </SelectTrigger>
      <SelectContent>
        <SelectItem value={NONE}>
          <span className="text-muted-foreground">{placeholder}</span>
        </SelectItem>
        {fitting.length > 0 && otherSizes.length > 0 ? (
          <>
            <SelectGroup>
              <SelectLabel>
                For this display ({display.width}×{display.height})
              </SelectLabel>
              {fitting.map(groupItem)}
            </SelectGroup>
            <SelectGroup>
              <SelectLabel>Other sizes</SelectLabel>
              {otherSizes.map(groupItem)}
            </SelectGroup>
          </>
        ) : (
          groups?.map(groupItem)
        )}
      </SelectContent>
    </Select>
  )

  return (
    <Card>
      <CardHeader className="flex flex-row items-start justify-between gap-2">
        <div>
          <CardTitle className="flex items-center gap-2">
            <Monitor className="size-4" />
            {display.label || 'Display'}
          </CardTitle>
          <CardDescription className="mt-1">
            {display.driverType.toUpperCase()} · {display.width}×{display.height} · {busSummary(display)}
            {display.rotation ? ` · rot ${display.rotation * 90}°` : ''}
          </CardDescription>
        </div>
        <div className="flex gap-1">
          <ConfirmDelete
            title="Use starter faces?"
            description={`Maps each printer state on "${display.label}" to the starter faces sized for ${display.width}×${display.height}, adding them to your library if needed. This replaces its current default and triggers.`}
            action="Use starter faces"
            onConfirm={() => starterFaces.mutateAsync(undefined)}
          >
            <Button variant="ghost" size="icon" aria-label="Use starter faces" title="Use starter faces for this display">
              <Sparkles />
            </Button>
          </ConfirmDelete>
          <DisplayDialog nodeId={node.id} board={node.board} display={display} sortOrder={display.sortOrder}>
            <Button variant="ghost" size="icon" aria-label="Edit display">
              <Pencil />
            </Button>
          </DisplayDialog>
          <ConfirmDelete
            title="Remove display?"
            description={`"${display.label}" and its assignment will be removed.`}
            onConfirm={() => remove.mutateAsync(undefined)}
          >
            <Button variant="ghost" size="icon" aria-label="Remove display">
              <Trash2 />
            </Button>
          </ConfirmDelete>
        </div>
      </CardHeader>
      <CardContent className="grid gap-6 md:grid-cols-[minmax(0,1fr)_260px]">
        <div className="grid min-w-0 gap-4">
          <div className="grid grid-cols-[minmax(0,1fr)_7rem] gap-4">
            <Field label="Brightness" hint={brightnessHint}>
              <BrightnessSlider
                label={`${display.label || 'Display'} brightness`}
                value={onlyDisplay ? node.brightness : display.brightness}
                disabled={onlyDisplay || !canDim}
                onCommit={(v) => saveBrightness.mutate(v)}
                note={
                  !onlyDisplay && canDim && node.brightness < 100 ? (
                    <span className="text-muted-foreground"> → {onScreen}%</span>
                  ) : undefined
                }
              />
            </Field>
            <Field label="Rotation">
              <Select
                value={String(display.rotation)}
                onValueChange={(v) => saveRotation.mutate(Number(v))}
                disabled={saveRotation.isPending}
              >
                <SelectTrigger className="w-full" aria-label="Rotation">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  {[0, 1, 2, 3].map((r) => (
                    <SelectItem key={r} value={String(r)}>
                      {r * 90}°
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </Field>
          </div>
          <Field label="Default animation" hint="Shown at start-up, and for any printer state below without a group of its own.">
            {groupSelect(defaultGroup, setDefaultGroup, 'None')}
          </Field>
          <div className="@container grid gap-2">
            <span className="text-sm font-medium">Printer state triggers</span>
            {/* Two columns only when this card column is wide enough, whatever the viewport */}
            <div className="grid gap-x-6 gap-y-2 @3xl:grid-cols-2">
              {TRIGGERS.map((t) => (
                <div
                  key={t.key}
                  className="grid grid-cols-[10.5rem_minmax(0,1fr)] items-center gap-2"
                  onMouseEnter={() => triggers[t.key] && setPreviewGroup(triggers[t.key])}
                  onMouseLeave={() => setPreviewGroup(null)}
                >
                  <span className="flex items-center gap-2 text-sm whitespace-nowrap text-muted-foreground">
                    <span className={cn('size-2 shrink-0 rounded-full', t.dot)} />
                    {t.label}
                  </span>
                  {groupSelect(
                    triggers[t.key] ?? '',
                    (v) => setTriggers((p) => ({ ...p, [t.key]: v })),
                    t.key === 'screen:sleep' ? 'Keep current face' : 'Use default',
                  )}
                </div>
              ))}
            </div>
          </div>
          <Button
            onClick={() => save.mutate(undefined)}
            variant={dirty ? 'default' : 'secondary'}
            disabled={!dirty || save.isPending}
            className="justify-self-start"
          >
            <Save /> {dirty ? 'Save assignment' : 'Saved'}
          </Button>
        </div>
        <div className="grid content-start gap-2">
          <span className="text-xs text-muted-foreground">
            Preview{group ? ` · ${group.label || group.id}` : ''}
            {previewGroup ? ' (hovered trigger)' : ''}
          </span>
          <div className="relative rounded-lg border bg-black p-2">
            {!shownGroup && (
              <span className="absolute inset-0 grid place-items-center text-xs text-muted-foreground">
                Pick an animation to preview
              </span>
            )}
            <SetPlayer
              autoPlay
              frames={group?.sets?.[0]?.frames}
              frameTime={group?.sets?.[0]?.frameTime}
              sprites={sprites}
              profile={{ width: display.width, height: display.height, driverType: display.driverType }}
            />
          </div>
        </div>
      </CardContent>
    </Card>
  )
}
