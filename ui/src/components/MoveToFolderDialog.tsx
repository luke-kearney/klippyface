import { useState, type ReactNode } from 'react'
import { Folder } from 'lucide-react'
import { Button } from '@/components/ui/button'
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
import { Field } from '@/components/common'

/** Moves a sprite or a group to a folder: pick one, or type a new name. */
export function MoveToFolderDialog({
  name,
  current,
  folders,
  onMove,
  children,
}: {
  /** What is being moved, for the title. */
  name: string
  /** The folder it is in now; '' = unfiled. */
  current: string
  folders: string[]
  onMove: (folder: string) => Promise<unknown>
  children: ReactNode
}) {
  const [open, setOpen] = useState(false)
  const [folder, setFolder] = useState(current)
  const [busy, setBusy] = useState(false)
  const submit = async (f: string) => {
    setBusy(true)
    try {
      await onMove(f.trim())
      setOpen(false)
    } catch {
      // toasted by the mutation
    } finally {
      setBusy(false)
    }
  }
  return (
    <Dialog
      open={open}
      onOpenChange={(o) => {
        setOpen(o)
        if (o) setFolder(current)
      }}
    >
      <DialogTrigger asChild>{children}</DialogTrigger>
      <DialogContent>
        <form
          className="grid gap-4"
          onSubmit={(e) => {
            e.preventDefault()
            submit(folder)
          }}
        >
          <DialogHeader>
            <DialogTitle>Move “{name}”</DialogTitle>
            <DialogDescription>Pick a folder or type a new name. Leave empty for Unfiled.</DialogDescription>
          </DialogHeader>
          <Field label="Folder">
            <Input value={folder} onChange={(e) => setFolder(e.target.value)} placeholder="Unfiled" autoFocus />
          </Field>
          {folders.length > 0 && (
            <div className="flex flex-wrap gap-1.5">
              {['', ...folders].map((f) => (
                <Button
                  key={f || '(unfiled)'}
                  type="button"
                  size="sm"
                  variant={f === folder.trim() ? 'default' : 'outline'}
                  disabled={busy}
                  onClick={() => submit(f)}
                >
                  <Folder /> {f || 'Unfiled'}
                </Button>
              ))}
            </div>
          )}
          <DialogFooter>
            <Button type="submit" disabled={busy || folder.trim() === current}>
              Move
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
