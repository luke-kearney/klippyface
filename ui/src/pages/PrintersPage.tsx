import { useEffect, useState } from 'react'
import { ChevronDown, Plus, Printer as PrinterIcon, Save, Trash2 } from 'lucide-react'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from '@/components/ui/dialog'
import { Input } from '@/components/ui/input'
import { Switch } from '@/components/ui/switch'
import { ConfirmDelete, EmptyState, ErrorState, Field, Loading, Page, PageHeader, StatusDot } from '@/components/common'
import { keys, useApiMutation, usePrinterState, usePrinters } from '@/hooks/queries'
import { api, type MoonrakerState, type Printer, type PrinterInput } from '@/lib/api'
import { cn } from '@/lib/utils'

const STATE_TEXT: Record<MoonrakerState, string> = {
  NotConfigured: 'Not set up',
  Connecting: 'Connecting…',
  KlippyNotReady: 'Klipper not ready',
  Ready: 'Connected',
  KlippyShutdown: 'Klipper shut down',
  Disconnected: 'Disconnected',
}

export function PrintersPage() {
  const { data, isLoading, error } = usePrinters()

  return (
    <Page>
      <PageHeader
        title="Printers"
        description="The server keeps a connection to each printer's Moonraker and passes its state on to the nodes that follow it. Nodes follow the default printer unless you pick another on the node's page."
        actions={<AddPrinterDialog first={data?.length === 0} />}
      />
      {error && <ErrorState error={error} />}
      {isLoading && <Loading />}
      {data?.length === 0 && (
        <EmptyState icon={<PrinterIcon />} title="No printers yet">
          Add your printer's Moonraker address to start getting printer data on your nodes.
        </EmptyState>
      )}
      <div className="grid gap-10">
        {data?.map((p) => <PrinterSection key={p.id} printer={p} />)}
      </div>
    </Page>
  )
}

function PrinterSection({ printer }: { printer: Printer }) {
  const remove = useApiMutation(api.deletePrinter, {
    invalidate: [keys.printers, keys.nodes, keys.dataKeys],
    success: `Printer "${printer.name}" deleted`,
  })

  return (
    <section className="grid gap-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h2 className="flex min-w-0 items-center gap-2 text-lg font-semibold">
          <StatusDot online={printer.status.connected} />
          <span className="truncate">{printer.name}</span>
          {printer.isDefault && <Badge variant="secondary">Default</Badge>}
        </h2>
        <ConfirmDelete
          title={`Delete printer "${printer.name}"?`}
          description={
            printer.nodes > 0
              ? `${printer.nodes} node${printer.nodes === 1 ? '' : 's'} picked this printer and will follow the default printer instead.`
              : 'The server disconnects from it. Nodes following it move to the default printer.'
          }
          onConfirm={() => remove.mutateAsync(printer.id)}
        >
          <Button variant="ghost" size="sm">
            <Trash2 /> Delete
          </Button>
        </ConfirmDelete>
      </div>
      <div className="grid gap-6 lg:grid-cols-2">
        <ConnectionCard printer={printer} />
        <StatusCard printer={printer} />
        <ValuesCard printer={printer} />
      </div>
    </section>
  )
}

function validPort(port: string) {
  const n = Number(port)
  return Number.isInteger(n) && n >= 1 && n <= 65535
}

/** Name, host, port, TLS and API key; shared by the add dialog and each printer's card. */
function PrinterFields({
  name,
  host,
  port,
  useTls,
  apiKey,
  hasApiKey,
  onChange,
}: {
  name: string
  host: string
  port: string
  useTls: boolean
  apiKey: string
  hasApiKey: boolean
  onChange: (change: Partial<{ name: string; host: string; port: string; useTls: boolean; apiKey: string }>) => void
}) {
  return (
    <>
      <Field label="Name">
        <Input value={name} onChange={(e) => onChange({ name: e.target.value })} placeholder="Voron 2.4" />
      </Field>
      <div className="grid grid-cols-[1fr_7rem] gap-3">
        <Field label="Host">
          <Input value={host} onChange={(e) => onChange({ host: e.target.value })} placeholder="192.168.1.50 or printer.local" />
        </Field>
        <Field label="Port">
          <Input value={port} onChange={(e) => onChange({ port: e.target.value })} inputMode="numeric" />
        </Field>
      </div>
      <label className="flex items-center gap-2 text-sm">
        <Switch checked={useTls} onCheckedChange={(v) => onChange({ useTls: v })} /> Secure WebSocket (wss://)
      </label>
      <Field
        label="API key"
        hint={
          hasApiKey
            ? 'A key is saved. Type a new one to replace it.'
            : 'Only needed if Moonraker doesn’t list this server under trusted_clients.'
        }
      >
        <Input
          type="password"
          value={apiKey}
          onChange={(e) => onChange({ apiKey: e.target.value })}
          placeholder={hasApiKey ? '••••••••' : 'Optional'}
          autoComplete="off"
        />
      </Field>
    </>
  )
}

function AddPrinterDialog({ first }: { first: boolean }) {
  const blank = { name: '', host: '', port: '7125', useTls: false, apiKey: '' }
  const [open, setOpen] = useState(false)
  const [form, setForm] = useState(blank)
  const valid = form.name.trim().length > 0 && form.host.trim().length > 0 && validPort(form.port)

  const create = useApiMutation(api.createPrinter, {
    invalidate: [keys.printers, keys.dataKeys],
    success: 'Printer added',
    onSuccess: () => {
      setOpen(false)
      setForm(blank)
    },
  })

  return (
    <Dialog open={open} onOpenChange={setOpen}>
      <DialogTrigger asChild>
        <Button>
          <Plus /> Add printer
        </Button>
      </DialogTrigger>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>Add printer</DialogTitle>
          <DialogDescription>
            {first
              ? 'Usually the machine running Klipper, port 7125. Every node follows it until you add more printers.'
              : 'Usually the machine running Klipper, port 7125. Pick it on a node’s page for that node to follow it.'}
          </DialogDescription>
        </DialogHeader>
        <form
          className="grid gap-4"
          onSubmit={(e) => {
            e.preventDefault()
            if (valid)
              create.mutate({
                name: form.name.trim(),
                host: form.host.trim(),
                port: Number(form.port),
                useTls: form.useTls,
                apiKey: form.apiKey === '' ? undefined : form.apiKey,
              })
          }}
        >
          <PrinterFields {...form} hasApiKey={false} onChange={(c) => setForm((f) => ({ ...f, ...c }))} />
          <div className="flex justify-end">
            <Button type="submit" disabled={!valid || create.isPending}>
              <Plus /> Add
            </Button>
          </div>
        </form>
      </DialogContent>
    </Dialog>
  )
}

function ConnectionCard({ printer }: { printer: Printer }) {
  const [name, setName] = useState(printer.name)
  const [host, setHost] = useState(printer.host)
  const [port, setPort] = useState(String(printer.port))
  const [useTls, setUseTls] = useState(printer.useTls)
  const [apiKey, setApiKey] = useState('')
  useEffect(() => {
    setName(printer.name)
    setHost(printer.host)
    setPort(String(printer.port))
    setUseTls(printer.useTls)
  }, [printer.name, printer.host, printer.port, printer.useTls])

  const portNumber = Number(port)
  const valid = name.trim().length > 0 && host.trim().length > 0 && validPort(port)
  const dirty =
    name !== printer.name || host !== printer.host || portNumber !== printer.port || useTls !== printer.useTls || apiKey !== ''

  const save = useApiMutation((d: PrinterInput) => api.updatePrinter(printer.id, d), {
    invalidate: [keys.printers],
    success: 'Printer saved',
    onSuccess: () => setApiKey(''),
  })

  return (
    <Card>
      <CardHeader>
        <CardTitle>Moonraker</CardTitle>
        <CardDescription>Usually the machine running Klipper, port 7125.</CardDescription>
      </CardHeader>
      <CardContent>
        <form
          className="grid gap-4"
          onSubmit={(e) => {
            e.preventDefault()
            if (valid)
              save.mutate({
                name: name.trim(),
                host: host.trim(),
                port: portNumber,
                useTls,
                apiKey: apiKey === '' ? undefined : apiKey,
              })
          }}
        >
          <PrinterFields
            name={name}
            host={host}
            port={port}
            useTls={useTls}
            apiKey={apiKey}
            hasApiKey={printer.hasApiKey}
            onChange={(c) => {
              if (c.name !== undefined) setName(c.name)
              if (c.host !== undefined) setHost(c.host)
              if (c.port !== undefined) setPort(c.port)
              if (c.useTls !== undefined) setUseTls(c.useTls)
              if (c.apiKey !== undefined) setApiKey(c.apiKey)
            }}
          />
          <div className="flex justify-end gap-2">
            {printer.hasApiKey && (
              <Button
                type="button"
                variant="outline"
                disabled={save.isPending}
                onClick={() =>
                  save.mutate({ name: printer.name, host: printer.host, port: printer.port, useTls: printer.useTls, apiKey: '' })
                }
              >
                Remove key
              </Button>
            )}
            <Button type="submit" disabled={!valid || !dirty || save.isPending}>
              <Save /> Save
            </Button>
          </div>
        </form>
      </CardContent>
    </Card>
  )
}

function StatusCard({ printer }: { printer: Printer }) {
  const { state, detail, connected, objects } = printer.status
  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          <StatusDot online={connected} />
          {STATE_TEXT[state] ?? state}
        </CardTitle>
        <CardDescription>
          {state === 'NotConfigured' && 'Enter Moonraker’s address to start getting printer data.'}
          {state === 'KlippyNotReady' && 'Moonraker is up but Klipper isn’t ready. Nodes show their offline face until it is.'}
          {state === 'KlippyShutdown' && 'Nodes following this printer show their error face until Klipper restarts.'}
          {state === 'Disconnected' && 'Retrying automatically.'}
          {state === 'Ready' && `${printer.host}:${printer.port}`}
        </CardDescription>
      </CardHeader>
      <CardContent className="grid gap-3 text-sm">
        {detail && <code className="rounded bg-muted px-2 py-1 text-xs break-all">{detail}</code>}
        {objects.length > 0 && (
          <div className="grid gap-1.5">
            <span className="text-muted-foreground">Subscribed objects</span>
            <div className="flex flex-wrap gap-1.5">
              {objects.map((o) => (
                <code key={o} className="rounded border px-1.5 py-0.5 text-xs">
                  {o}
                </code>
              ))}
            </div>
          </div>
        )}
      </CardContent>
    </Card>
  )
}

function ValuesCard({ printer }: { printer: Printer }) {
  const connected = printer.status.connected
  const [open, setOpen] = useState(false)
  const { data } = usePrinterState(printer.id, connected && open)
  const entries = Object.entries(data ?? {})

  return (
    <Card className="lg:col-span-2">
      <CardHeader>
        <button
          type="button"
          className="flex items-center justify-between gap-2 text-left"
          onClick={() => setOpen((o) => !o)}
          aria-expanded={open}
        >
          <div className="grid gap-1.5">
            <CardTitle>Live values</CardTitle>
            <CardDescription>Every data key the server has for this printer. A Printer value element shows one of these.</CardDescription>
          </div>
          <ChevronDown className={cn('size-4 shrink-0 transition-transform', open && 'rotate-180')} />
        </button>
      </CardHeader>
      {open && (
        <CardContent>
          {!connected && <p className="text-sm text-muted-foreground">Not connected.</p>}
          {connected && entries.length > 0 && (
            <div className="grid gap-x-6 sm:grid-cols-2">
              {entries.map(([key, value]) => (
                <div key={key} className="flex items-baseline justify-between gap-3 border-b py-1 text-sm">
                  <code className="truncate text-xs text-muted-foreground">{key}</code>
                  <span className={cn('shrink-0 font-mono text-xs', value === null && 'text-muted-foreground')}>
                    {typeof value === 'object' ? JSON.stringify(value) : String(value)}
                  </span>
                </div>
              ))}
            </div>
          )}
        </CardContent>
      )}
    </Card>
  )
}
