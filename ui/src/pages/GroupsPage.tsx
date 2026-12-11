import { useMemo, useState, type DragEvent } from 'react'
import { Link, useNavigate } from 'react-router'
import { toast } from 'sonner'
import { ChevronRight, Folder, FolderInput, Layers, Plus, Search, Sparkles } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from '@/components/ui/dialog'
import { Input } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Textarea } from '@/components/ui/textarea'
import { EmptyState, ErrorState, Field, Loading, Page, PageHeader } from '@/components/common'
import { DISPLAY_PROFILES, SetPlayer, profileById } from '@/components/DisplayPreview'
import { MoveToFolderDialog } from '@/components/MoveToFolderDialog'
import { keys, useApiMutation, useGroup, useGroups, useSpriteBitmaps } from '@/hooks/queries'
import { useStoredState } from '@/hooks/useStoredState'
import { api, sanitizeId, slugify } from '@/lib/api'
import type { Group } from '@/lib/types'
import { cn } from '@/lib/utils'

const DRAG_TYPE = 'application/x-klippyface-group'
const COLLAPSED_KEY = 'klippyface.groups.collapsed'
const DISPLAY_KEY = 'klippyface.groups.display'
const ALL_DISPLAYS = 'all'

/** Groups by folder: named folders A–Z, then unfiled; each in the library's own order. */
function byFolder(groups: Group[]): [string, Group[]][] {
  const folders = new Map<string, Group[]>()
  for (const g of groups) {
    const f = (g.folder ?? '').trim()
    folders.set(f, [...(folders.get(f) ?? []), g])
  }
  return [...folders.entries()].sort(([a], [b]) => (!a ? 1 : !b ? -1 : a.localeCompare(b)))
}

function loadCollapsed(): globalThis.Set<string> {
  try {
    const parsed: unknown = JSON.parse(localStorage.getItem(COLLAPSED_KEY) ?? '[]')
    return new Set(Array.isArray(parsed) ? parsed.filter((x): x is string => typeof x === 'string') : [])
  } catch {
    return new Set()
  }
}

export function GroupsPage() {
  const { data: groups, isLoading, error } = useGroups()
  const sprites = useSpriteBitmaps()
  const [query, setQuery] = useState('')
  const [display, setDisplay] = useStoredState<string>(DISPLAY_KEY, ALL_DISPLAYS)
  const [collapsed, setCollapsed] = useState(loadCollapsed)
  const [dropTarget, setDropTarget] = useState<string | null>(null)

  const folders = useMemo(() => [...new Set((groups ?? []).map((g) => (g.folder ?? '').trim()).filter(Boolean))].sort(), [groups])
  // The displays that have groups drawn for them, in the profile list's order
  const displays = useMemo(() => {
    const counts = new Map<string, number>()
    for (const g of groups ?? []) {
      const id = profileById(g.profile).id
      counts.set(id, (counts.get(id) ?? 0) + 1)
    }
    return DISPLAY_PROFILES.filter((p) => counts.has(p.id)).map((p) => ({ ...p, count: counts.get(p.id)! }))
  }, [groups])
  // A remembered display that no group is drawn for any more shows everything
  const shownDisplay = displays.some((d) => d.id === display) ? display : ALL_DISPLAYS

  const sections = useMemo(() => {
    const q = query.trim().toLowerCase()
    const match = (g: Group) =>
      (shownDisplay === ALL_DISPLAYS || profileById(g.profile).id === shownDisplay) &&
      (!q || [g.label, g.id, g.folder ?? '', g.description].some((f) => f.toLowerCase().includes(q)))
    return byFolder((groups ?? []).filter(match))
  }, [groups, query, shownDisplay])

  const move = useApiMutation(
    ({ group, folder }: { group: Group; folder: string }) =>
      api.updateGroup(group.id, {
        label: group.label,
        description: group.description,
        profile: group.profile,
        folder,
        sortOrder: group.sortOrder,
      }),
    { invalidate: [keys.groups] },
  )

  function toggle(folder: string) {
    setCollapsed((c) => {
      const next = new Set(c)
      if (!next.delete(folder)) next.add(folder)
      try {
        localStorage.setItem(COLLAPSED_KEY, JSON.stringify([...next]))
      } catch {
        // per-browser nicety only
      }
      return next
    })
  }

  const dropProps = (folder: string) => ({
    onDragOver: (e: DragEvent) => {
      if (!e.dataTransfer.types.includes(DRAG_TYPE)) return
      e.preventDefault()
      e.dataTransfer.dropEffect = 'move'
      setDropTarget(folder)
    },
    onDragLeave: (e: DragEvent) => {
      if (!e.currentTarget.contains(e.relatedTarget as Node | null)) setDropTarget(null)
    },
    onDrop: (e: DragEvent) => {
      e.preventDefault()
      setDropTarget(null)
      const group = groups?.find((g) => g.id === e.dataTransfer.getData(DRAG_TYPE))
      if (group && (group.folder ?? '').trim() !== folder) move.mutate({ group, folder })
    },
  })

  // With no folders at all, skip the section chrome and show one flat grid.
  const flat = folders.length === 0
  const filtered = !!query.trim() || shownDisplay !== ALL_DISPLAYS

  return (
    <Page>
      <PageHeader
        title="Groups"
        description="A group holds one or more animated sets. A display shows a group starting with its first set; a set that has played its loops hands over to the next. Drag groups between folders to organise them."
        actions={
          <>
            <StarterPackButton />
            <AddGroupDialog
              nextOrder={groups?.length ?? 0}
              existing={new Set(groups?.map((g) => g.id))}
              folders={folders}
              display={shownDisplay === ALL_DISPLAYS ? DISPLAY_PROFILES[0].id : shownDisplay}
            />
          </>
        }
      />
      {error && <ErrorState error={error} />}
      {isLoading && <Loading />}
      {groups?.length === 0 && (
        <EmptyState icon={<Layers />} title="No groups yet">
          Create a group such as “Idle faces”, then add animated sets to it, or add the starter faces.
        </EmptyState>
      )}
      {!!groups?.length && (
        <div className="mb-6 flex flex-wrap items-center gap-x-4 gap-y-3">
          <div className="relative w-full max-w-sm">
            <Search className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted-foreground" />
            <Input
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              placeholder="Search label, ID, folder or description"
              className="pl-8"
              aria-label="Search groups"
            />
          </div>
          {displays.length > 1 && (
            <div className="flex flex-wrap gap-1.5" role="group" aria-label="Filter by display">
              {[{ id: ALL_DISPLAYS, label: 'All displays', count: groups.length }, ...displays].map((d) => (
                <Button
                  key={d.id}
                  size="sm"
                  variant={d.id === shownDisplay ? 'default' : 'outline'}
                  aria-pressed={d.id === shownDisplay}
                  onClick={() => setDisplay(d.id)}
                >
                  {d.label} <span className="text-xs font-normal opacity-70">{d.count}</span>
                </Button>
              ))}
            </div>
          )}
        </div>
      )}
      {!!groups?.length && sections.length === 0 && (
        <p className="text-sm text-muted-foreground">
          {query.trim() ? `No groups match “${query.trim()}”.` : 'No groups for this display.'}
        </p>
      )}
      <div className="grid gap-6">
        {sections.map(([folder, list]) => {
          const open = flat || !!query.trim() || !collapsed.has(folder)
          return (
            <section
              key={folder}
              {...dropProps(folder)}
              className={cn('-m-2 rounded-xl p-2 transition-colors', dropTarget === folder && 'bg-primary/5 ring-2 ring-primary/40')}
            >
              {!flat && (
                <button
                  type="button"
                  onClick={() => toggle(folder)}
                  className="mb-3 flex items-center gap-2 text-sm font-medium text-muted-foreground hover:text-foreground"
                  aria-expanded={open}
                >
                  <ChevronRight className={cn('size-4 transition-transform', open && 'rotate-90')} />
                  <Folder className="size-4" />
                  <span className={cn(!folder && 'italic')}>{folder || 'Unfiled'}</span>
                  <span className="text-xs font-normal">{list.length}</span>
                </button>
              )}
              {open && (
                <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
                  {list.map((g) => (
                    <GroupCard
                      key={g.id}
                      group={g}
                      sprites={sprites}
                      folders={folders}
                      showDisplay={!filtered || shownDisplay === ALL_DISPLAYS}
                      onMove={(f) => move.mutateAsync({ group: g, folder: f })}
                    />
                  ))}
                </div>
              )}
            </section>
          )
        })}
      </div>
    </Page>
  )
}

function GroupCard({
  group,
  sprites,
  folders,
  showDisplay,
  onMove,
}: {
  group: Group
  sprites: ReturnType<typeof useSpriteBitmaps>
  folders: string[]
  /** Name the display the group is drawn for, when the list mixes several. */
  showDisplay: boolean
  onMove: (folder: string) => Promise<unknown>
}) {
  const { data } = useGroup(group.id)
  const sets = data?.sets ?? []
  const profile = profileById(group.profile)
  return (
    <div className="group/card relative">
      <Link
        to={`/groups/${group.id}`}
        draggable
        onDragStart={(e) => {
          e.dataTransfer.setData(DRAG_TYPE, group.id)
          e.dataTransfer.effectAllowed = 'move'
        }}
      >
        <Card className="gap-0 overflow-hidden p-0 transition-colors group-hover/card:border-primary/50">
          <div className="bg-black p-3">
            <SetPlayer frames={sets[0]?.frames} frameTime={sets[0]?.frameTime} sprites={sprites} profile={profile} fit />
          </div>
          <div className="flex items-start justify-between gap-2 px-4 py-3">
            <div className="min-w-0">
              <div className="truncate font-medium">{group.label || group.id}</div>
              <code className="text-xs text-muted-foreground">{group.id}</code>
              {group.description && (
                <p className="mt-1 line-clamp-2 text-sm text-muted-foreground" title={group.description}>
                  {group.description}
                </p>
              )}
            </div>
            <div className="flex shrink-0 flex-col items-end gap-1 text-xs text-muted-foreground">
              <span>{data ? `${sets.length} set${sets.length === 1 ? '' : 's'}` : ''}</span>
              {showDisplay && <span>{profile.width}×{profile.height}</span>}
              {group.pendingPublish && (
                <span className="text-amber-500" title="Saved changes not yet sent to displays">
                  Unsynced
                </span>
              )}
            </div>
          </div>
        </Card>
      </Link>
      <MoveToFolderDialog name={group.label || group.id} current={(group.folder ?? '').trim()} folders={folders} onMove={onMove}>
        <Button
          variant="secondary"
          size="icon"
          className="absolute top-2 right-2 size-7 opacity-0 transition-opacity group-hover/card:opacity-100 focus-visible:opacity-100"
          aria-label="Move to folder"
          title="Move to folder"
        >
          <FolderInput />
        </Button>
      </MoveToFolderDialog>
    </div>
  )
}

function StarterPackButton() {
  const add = useApiMutation(api.importStarterPack, {
    invalidate: [keys.groups, keys.sprites],
    onSuccess: (r) =>
      r.groupsAdded || r.spritesAdded
        ? toast.success(`Added ${r.groupsAdded} groups and ${r.spritesAdded} sprites`)
        : toast.info('Starter faces are already in your library'),
  })
  return (
    <Button variant="outline" onClick={() => add.mutate(undefined)} disabled={add.isPending}>
      <Sparkles /> Starter faces
    </Button>
  )
}

function AddGroupDialog({
  nextOrder,
  existing,
  folders,
  display,
}: {
  nextOrder: number
  existing: globalThis.Set<string>
  folders: string[]
  /** The display the list is filtered to, offered as the new group's. */
  display: string
}) {
  const navigate = useNavigate()
  const [open, setOpen] = useState(false)
  const [label, setLabel] = useState('')
  const [description, setDescription] = useState('')
  const [profile, setProfile] = useState(display)
  const [folder, setFolder] = useState('')
  const [id, setId] = useState('')
  const [idTouched, setIdTouched] = useState(false)
  const effectiveId = idTouched ? id : slugify(label)
  const taken = existing.has(effectiveId)

  const create = useApiMutation(api.createGroup, {
    invalidate: [keys.groups],
    success: 'Group created',
    onSuccess: (g) => {
      setOpen(false)
      navigate(`/groups/${g.id}`)
    },
  })

  return (
    <Dialog
      open={open}
      onOpenChange={(o) => {
        setOpen(o)
        if (o) {
          setLabel('')
          setDescription('')
          setProfile(display)
          setFolder('')
          setId('')
          setIdTouched(false)
        }
      }}
    >
      <DialogTrigger asChild>
        <Button>
          <Plus /> New group
        </Button>
      </DialogTrigger>
      <DialogContent>
        <form
          className="grid gap-4"
          onSubmit={(e) => {
            e.preventDefault()
            create.mutate({
              id: effectiveId,
              label: label.trim(),
              description: description.trim(),
              // The 128×64 OLED is the default, saved as no profile
              profile: profile === DISPLAY_PROFILES[0].id ? '' : profile,
              folder: folder.trim(),
              sortOrder: nextOrder,
            })
          }}
        >
          <DialogHeader>
            <DialogTitle>New group</DialogTitle>
            <DialogDescription>The ID is what node assignments and GCODE macros refer to.</DialogDescription>
          </DialogHeader>
          <Field label="Label">
            <Input value={label} onChange={(e) => setLabel(e.target.value)} placeholder="Idle faces" autoFocus />
          </Field>
          <Field label="ID" hint={taken ? 'A group with this ID already exists.' : undefined}>
            <Input
              value={effectiveId}
              onChange={(e) => {
                setIdTouched(true)
                setId(sanitizeId(e.target.value))
              }}
              placeholder="idle_faces"
              className="font-mono"
            />
          </Field>
          <Field label="Display" hint="The screen its faces are drawn for. Sets open at this size in the editor.">
            <Select value={profile} onValueChange={setProfile}>
              <SelectTrigger className="w-full">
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
          </Field>
          <Field label="Folder" hint="Optional. Pick one below or type a new name.">
            <Input value={folder} onChange={(e) => setFolder(e.target.value)} placeholder="Unfiled" />
            {folders.length > 0 && (
              <div className="flex flex-wrap gap-1.5">
                {folders.map((f) => (
                  <Button
                    key={f}
                    type="button"
                    size="sm"
                    variant={f === folder.trim() ? 'default' : 'outline'}
                    onClick={() => setFolder(f)}
                  >
                    <Folder /> {f}
                  </Button>
                ))}
              </div>
            )}
          </Field>
          <Field label="Description" hint="Optional.">
            <Textarea
              value={description}
              onChange={(e) => setDescription(e.target.value)}
              placeholder="Calm faces shown while the printer is idle"
            />
          </Field>
          <DialogFooter>
            <Button type="submit" disabled={!effectiveId || !label.trim() || taken || create.isPending}>
              Create group
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
