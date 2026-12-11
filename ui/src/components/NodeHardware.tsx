import type { ReactNode } from 'react'
import { Card, CardContent } from '@/components/ui/card'
import { relativeTime } from '@/components/common'
import { useServerVersion } from '@/hooks/queries'
import { boardInfo, type BoardShape } from '@/lib/boards'
import { cn } from '@/lib/utils'
import type { Node } from '@/lib/types'

const size = (bytes: number) => (bytes >= 1024 * 1024 ? `${(bytes / 1024 / 1024).toFixed(1)} MB` : `${Math.round(bytes / 1024)} KB`)

/** The node's board, firmware and how much of its memory is in use, at the top of its page. */
export function NodeHardware({ node }: { node: Node }) {
  const board = boardInfo(node.board)
  const m = node.memory
  return (
    <Card className="mb-6">
      <CardContent className="grid items-center gap-6 md:grid-cols-[auto_minmax(0,1fr)] xl:grid-cols-[auto_minmax(0,21rem)_minmax(0,1fr)]">
        <BoardPicture shape={board.shape} chip={board.chip} className="size-28 justify-self-center" />
        <div className="grid min-w-0 gap-3">
          <div>
            <div className="font-medium">{board.name}</div>
            <div className="text-sm text-muted-foreground">
              {board.chip}
              {m && <> · {m.psramTotal ? `${size(m.psramTotal)} extra RAM` : 'no extra RAM'}</>}
            </div>
          </div>
          <Firmware node={node} />
          <dl className="grid grid-cols-[auto_minmax(0,1fr)] gap-x-4 gap-y-0.5 text-sm">
            <dt className="text-muted-foreground">MAC</dt>
            <dd className="truncate font-mono">{node.macAddress}</dd>
            <dt className="text-muted-foreground">Last seen</dt>
            <dd>{relativeTime(node.lastSeen)}</dd>
            <dt className="text-muted-foreground">Config</dt>
            <dd>version {node.lastConfigVersion}</dd>
          </dl>
        </div>
        <div className="grid grid-cols-2 items-start gap-4 sm:grid-cols-4 md:col-span-2 xl:col-span-1">
          <Gauge
            label="Memory"
            used={m?.heapTotal ? m.heapTotal - m.heapFree : undefined}
            total={m?.heapTotal ?? undefined}
            center={m?.heapTotal ? percent(m.heapTotal - m.heapFree, m.heapTotal) : undefined}
            caption={m ? `${size(m.heapFree)} free${m.heapTotal ? ` of ${size(m.heapTotal)}` : ''}` : 'While online'}
            title="The chip's own RAM at the last heartbeat. It runs WiFi and everything else, and holds the faces on boards without extra RAM."
          />
          {m?.psramTotal ? (
            <Gauge
              label="Extra RAM"
              used={m.psramTotal - (m.psramFree ?? 0)}
              total={m.psramTotal}
              center={percent(m.psramTotal - (m.psramFree ?? 0), m.psramTotal)}
              caption={`${size(m.psramFree ?? 0)} free of ${size(m.psramTotal)}`}
              title="PSRAM at the last heartbeat. Faces, long animations and images live here."
            />
          ) : (
            <Gauge
              label="Extra RAM"
              caption={m ? 'None on this board' : 'While online'}
              title="PSRAM: extra RAM some boards have for faces and images."
            />
          )}
          <Gauge
            label="Faces"
            used={node.configBytes ?? undefined}
            total={node.configLimitBytes ?? undefined}
            // Coloured as the server judges the size, so the dial and the warning below agree
            tone={node.configWarning ? (node.configWarning.level === 'error' ? 'bad' : 'warn') : 'ok'}
            center={node.configBytes != null ? size(node.configBytes) : undefined}
            caption={
              node.configBytes == null
                ? 'Unknown'
                : node.configLimitBytes
                  ? `of about ${size(node.configLimitBytes)} it can load`
                  : 'Config size'
            }
            title="The size of the config this node is sent: every face assigned to its displays. The limit is roughly what its board can load."
          />
          <TempGauge node={node} />
        </div>
      </CardContent>
    </Card>
  )
}

const percent = (used: number, total: number) => `${Math.round((used / total) * 100)}%`

/** Release, and the build it came from for a dev build ("0.11.0+gf27b168"). */
function Firmware({ node }: { node: Node }) {
  const { data: server } = useServerVersion()
  if (!node.firmwareVersion)
    return <div className="text-sm text-muted-foreground">Firmware version not reported yet</div>
  const [release, build] = node.firmwareVersion.split('+', 2)
  const serverRelease = server?.version.split('+')[0]
  return (
    <div className="flex flex-wrap items-center gap-2 text-sm">
      <span className="rounded-md border bg-muted/40 px-2 py-0.5 font-mono font-medium">v{release}</span>
      {build && (
        <span className="rounded-md border border-dashed px-2 py-0.5 font-mono text-xs text-muted-foreground" title="A development build, from this commit">
          dev {build.replace(/^g(?=[0-9a-f]{7})/, '')}
        </span>
      )}
      {node.firmwareUpdateAvailable ? (
        <span className="text-primary">older than the server{serverRelease && ` (v${serverRelease})`}</span>
      ) : (
        serverRelease === release && <span className="text-success">same as the server</span>
      )}
    </div>
  )
}

function TempGauge({ node }: { node: Node }) {
  const t = node.chipTemperature
  if (t != null)
    return (
      <Gauge
        label="Chip"
        used={Math.max(0, t - 20)}
        total={70}
        tone={t >= 80 ? 'bad' : t >= 65 ? 'warn' : 'ok'}
        center={`${Math.round(t)}°C`}
        caption="Inside the chip"
        title="The chip's internal sensor at the last heartbeat. Drawn from 20 to 90 °C."
      />
    )
  return (
    <Gauge
      label="Chip"
      caption={node.chipTemperatureSupported === false ? 'No usable sensor' : 'While online'}
      title="The chip's internal temperature sensor. The classic ESP32 has none that works."
    />
  )
}

type Tone = 'ok' | 'warn' | 'bad'

const TONE: Record<Tone, string> = {
  ok: 'stroke-primary',
  warn: 'stroke-amber-500',
  bad: 'stroke-destructive',
}

/** A 270° dial; with nothing to show it stays an empty track. */
function Gauge({
  label,
  used,
  total,
  center,
  caption,
  title,
  tone,
}: {
  label: string
  used?: number
  total?: number
  center?: ReactNode
  caption: ReactNode
  title?: string
  tone?: Tone
}) {
  const r = 40
  const circumference = 2 * Math.PI * r
  const arc = circumference * 0.75
  const fraction = used != null && total ? Math.min(1, Math.max(0, used / total)) : null
  const shown: Tone = tone ?? (fraction == null ? 'ok' : fraction >= 0.9 ? 'bad' : fraction >= 0.75 ? 'warn' : 'ok')
  return (
    <div className="grid justify-items-center gap-1 text-center" title={title}>
      <div className="relative size-24">
        <svg viewBox="0 0 100 100" className="size-full rotate-[135deg]" aria-hidden="true">
          <circle
            cx="50"
            cy="50"
            r={r}
            fill="none"
            strokeWidth="9"
            strokeLinecap="round"
            className="stroke-muted"
            strokeDasharray={`${arc} ${circumference}`}
          />
          {fraction != null && (
            <circle
              cx="50"
              cy="50"
              r={r}
              fill="none"
              strokeWidth="9"
              strokeLinecap="round"
              className={cn(TONE[shown], 'transition-[stroke-dasharray] duration-700')}
              strokeDasharray={`${Math.max(0.01, arc * fraction)} ${circumference}`}
            />
          )}
        </svg>
        <span
          className={cn(
            'absolute inset-0 grid place-items-center pt-1 font-mono text-base font-semibold',
            center == null && 'text-muted-foreground',
          )}
        >
          {center ?? '—'}
        </span>
      </div>
      <span className="-mt-3 text-sm font-medium">{label}</span>
      <span className="text-xs leading-tight text-muted-foreground">{caption}</span>
    </div>
  )
}

/**
 * A drawing of the board, as on the flasher: the Waveshare boards as their screen,
 * with the Espressif chip that sits behind it; the bare boards as a board.
 */
export function BoardPicture({ shape, chip, className }: { shape: BoardShape; chip: string; className?: string }) {
  const face = (x: number, y: number) => (
    <g transform={`translate(${x} ${y})`}>
      <rect x="-10" y="-9" width="7" height="10" rx="3.5" className="fill-sky-400" />
      <rect x="3" y="-9" width="7" height="10" rx="3.5" className="fill-sky-400" />
      <path d="M-5 6 q5 4 10 0" fill="none" strokeWidth="2.5" strokeLinecap="round" className="stroke-sky-400" />
    </g>
  )
  const bezel = 'fill-black stroke-muted-foreground'
  const pcb = 'fill-card stroke-muted-foreground'
  const part = 'fill-muted-foreground'
  const line = 'fill-none stroke-muted-foreground'
  return (
    <svg viewBox="0 0 56 56" className={className} role="img" aria-label={`${chip} board`}>
      {shape === 'round' && (
        <>
          <circle cx="28" cy="28" r="25" strokeWidth="2" className={bezel} />
          {face(28, 28)}
        </>
      )}
      {shape === 'tall' && (
        <>
          <rect x="8" y="3" width="40" height="50" rx="9" strokeWidth="2" className={bezel} />
          {face(28, 27)}
        </>
      )}
      {shape === 'devkit' && (
        <>
          <rect x="15" y="3" width="26" height="50" rx="3" strokeWidth="2" className={pcb} />
          <path d="M21 12 v-4 h3 v4 h3 v-4 h3 v4 h3 v-4 h2" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" className={line} />
          <rect x="20" y="15" width="16" height="15" rx="1.5" className={part} />
          <rect x="24" y="46" width="8" height="7" rx="1" className={part} />
          <path d="M11 8 v40 M45 8 v40" strokeWidth="2" strokeLinecap="round" strokeDasharray="0.1 5" className={line} />
        </>
      )}
      {shape === 'mini' && (
        <>
          <rect x="17" y="12" width="22" height="32" rx="3" strokeWidth="2" className={pcb} />
          <rect x="22" y="17" width="12" height="12" rx="1.5" className={part} />
          <rect x="24" y="38" width="8" height="6" rx="1" className={part} />
          <path d="M13 16 v25 M43 16 v25" strokeWidth="2" strokeLinecap="round" strokeDasharray="0.1 5" className={line} />
        </>
      )}
      {(shape === 'round' || shape === 'tall') && <ChipBadge x={38} y={38} label={chip.replace(/^ESP32-?/, '') || '32'} />}
    </svg>
  )
}

/** The Espressif chip, tucked against the screen's corner: a small package with pins on each side. */
function ChipBadge({ x, y, label }: { x: number; y: number; label: string }) {
  const pins = [3, 7, 11]
  return (
    <g transform={`translate(${x} ${y})`}>
      {pins.map((p) => (
        <g key={p} strokeWidth="1.2" strokeLinecap="round" className="stroke-muted-foreground">
          <line x1={p} y1="-1.5" x2={p} y2="0.5" />
          <line x1={p} y1="13.5" x2={p} y2="15.5" />
          <line x1="-1.5" y1={p} x2="0.5" y2={p} />
          <line x1="13.5" y1={p} x2="15.5" y2={p} />
        </g>
      ))}
      <rect x="0.5" y="0.5" width="13" height="13" rx="1.5" strokeWidth="1" className="fill-zinc-800 stroke-muted-foreground" />
      <circle cx="3" cy="3" r="0.8" className="fill-muted-foreground" />
      <text x="7" y="9.4" textAnchor="middle" fontSize="5.5" fontWeight="700" className="fill-zinc-100 font-mono">
        {label}
      </text>
    </g>
  )
}
