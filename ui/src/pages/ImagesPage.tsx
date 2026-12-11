import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { ImageUp, Images, Link2, Link2Off, Pencil, Search, Trash2 } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle, DialogTrigger } from '@/components/ui/dialog'
import { Input } from '@/components/ui/input'
import { Switch } from '@/components/ui/switch'
import { Textarea } from '@/components/ui/textarea'
import { ToggleGroup, ToggleGroupItem } from '@/components/ui/toggle-group'
import { ConfirmDelete, EmptyState, ErrorState, Field, Loading, Page, PageHeader } from '@/components/common'
import { SpriteThumb } from '@/components/SpriteThumb'
import { keys, useApiMutation, useSpriteBitmaps, useSprites } from '@/hooks/queries'
import { api, sanitizeId, slugify } from '@/lib/api'
import { IMAGE_FORMAT, MAX_IMAGE_SIDE, bitmapFromPicture, encodeImage, imageBytes, isImage, type ImportOptions } from '@/lib/image'
import type { Bitmap } from '@/lib/sprite'
import type { Sprite } from '@/lib/types'

/** A new image opens no larger than this a side; it can be made larger by hand. */
const DEFAULT_SIDE = 120

const kb = (bytes: number) => (bytes < 1024 ? `${bytes} B` : `${(bytes / 1024).toFixed(bytes < 10240 ? 1 : 0)} KB`)

export function ImagesPage() {
  const { data: sprites, isLoading, error } = useSprites()
  const bitmaps = useSpriteBitmaps()
  const [query, setQuery] = useState('')

  const images = useMemo(() => (sprites ?? []).filter(isImage), [sprites])
  const shown = useMemo(() => {
    const q = query.trim().toLowerCase()
    return q ? images.filter((s) => [s.label, s.id, s.description].some((f) => f.toLowerCase().includes(q))) : images
  }, [images, query])
  const taken = useMemo(() => new Set(sprites?.map((s) => s.id)), [sprites])

  const remove = useApiMutation(api.deleteSprite, { invalidate: [keys.sprites], success: 'Image deleted' })

  return (
    <Page>
      <PageHeader
        title="Images"
        description="Coloured pictures imported from a file, placed on frames like sprites. A display fetches an image when a face that uses it comes up."
        actions={
          <ImageDialog taken={taken}>
            <Button>
              <ImageUp /> Import picture
            </Button>
          </ImageDialog>
        }
      />
      {error && <ErrorState error={error} />}
      {isLoading && <Loading />}
      {sprites && images.length === 0 && (
        <EmptyState icon={<Images />} title="No images yet">
          Import a photo or a logo. PNG transparency is kept; everything is converted to the display's 16-bit colour.
        </EmptyState>
      )}
      {images.length > 0 && (
        <div className="relative mb-6 max-w-sm">
          <Search className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted-foreground" />
          <Input
            value={query}
            onChange={(e) => setQuery(e.target.value)}
            placeholder="Search label, ID or description"
            className="pl-8"
            aria-label="Search images"
          />
        </div>
      )}
      {images.length > 0 && shown.length === 0 && (
        <p className="text-sm text-muted-foreground">No images match “{query.trim()}”.</p>
      )}
      <div className="grid grid-cols-2 gap-4 sm:grid-cols-3 md:grid-cols-4 lg:grid-cols-6">
        {shown.map((s) => {
          const bitmap = bitmaps.get(s.id)
          return (
            <Card key={s.id} className="group/card relative h-full gap-0 overflow-hidden p-0">
              <div className="grid aspect-square place-items-center bg-[repeating-conic-gradient(#1a1a1a_0_25%,#0a0a0a_0_50%)] bg-[length:16px_16px] p-3">
                <SpriteThumb bitmap={bitmap} />
              </div>
              <div className="px-3 py-2">
                <div className="truncate text-sm font-medium">{s.label || s.id}</div>
                <code className="block truncate text-xs text-muted-foreground">{s.id}</code>
                <div className="mt-0.5 text-xs text-muted-foreground">
                  {s.width}×{s.height}
                  {bitmap && ` · ${kb(imageBytes(bitmap))}`}
                </div>
              </div>
              <div className="absolute top-2 right-2 flex gap-1 opacity-0 transition-opacity group-hover/card:opacity-100 focus-within:opacity-100">
                <ImageDialog taken={taken} image={s} bitmap={bitmap}>
                  <Button variant="secondary" size="icon" className="size-7" aria-label="Edit image" title="Edit or replace">
                    <Pencil />
                  </Button>
                </ImageDialog>
                <ConfirmDelete
                  title={`Delete “${s.label || s.id}”?`}
                  description="Frames that draw it will draw nothing there."
                  onConfirm={() => remove.mutate(s.id)}
                >
                  <Button variant="secondary" size="icon" className="size-7 hover:text-destructive" aria-label="Delete image" title="Delete">
                    <Trash2 />
                  </Button>
                </ConfirmDelete>
              </div>
            </Card>
          )
        })}
      </div>
    </Page>
  )
}

type Source = { element: HTMLImageElement; width: number; height: number; name: string }

/** Size for a picture: its own if small, else scaled to fit `side`, keeping its shape. */
function fitWithin(width: number, height: number, side: number) {
  const scale = Math.min(1, side / Math.max(width, height))
  return { width: Math.max(1, Math.round(width * scale)), height: Math.max(1, Math.round(height * scale)) }
}

/**
 * Imports a picture as a new image, or edits one: its label and description,
 * and optionally a new picture in its place. `image` and `bitmap` are the one
 * being edited.
 */
function ImageDialog({
  taken,
  image,
  bitmap,
  children,
}: {
  taken: globalThis.Set<string>
  image?: Sprite
  bitmap?: Bitmap
  children: ReactNode
}) {
  const [open, setOpen] = useState(false)
  const [source, setSource] = useState<Source | null>(null)
  const [label, setLabel] = useState('')
  const [description, setDescription] = useState('')
  const [id, setId] = useState('')
  const [idTouched, setIdTouched] = useState(false)
  const [width, setWidth] = useState(DEFAULT_SIDE)
  const [height, setHeight] = useState(DEFAULT_SIDE)
  const [locked, setLocked] = useState(true)
  const [fit, setFit] = useState<ImportOptions['fit']>('cover')
  const [dither, setDither] = useState(true)
  const [fileError, setFileError] = useState('')
  const preview = useRef<HTMLCanvasElement>(null)

  const effectiveId = image ? image.id : idTouched ? id : slugify(label)
  const idTaken = !image && taken.has(effectiveId)
  const sizeOk = width >= 1 && height >= 1 && width <= MAX_IMAGE_SIDE && height <= MAX_IMAGE_SIDE

  // What would be saved: the new picture converted, or the image as it is
  const result = useMemo(
    () => (source && sizeOk ? bitmapFromPicture(source.element, source.width, source.height, { width, height, fit, dither }) : bitmap),
    [source, sizeOk, width, height, fit, dither, bitmap],
  )

  useEffect(() => {
    const c = preview.current
    if (!c || !result?.rgb) return
    c.width = result.width
    c.height = result.height
    const img = new ImageData(result.width, result.height)
    for (let i = 0; i < result.width * result.height; i++) {
      img.data[i * 4] = result.rgb[i * 3]
      img.data[i * 4 + 1] = result.rgb[i * 3 + 1]
      img.data[i * 4 + 2] = result.rgb[i * 3 + 2]
      img.data[i * 4 + 3] = result.pixels[i] ? 255 : 0
    }
    c.getContext('2d')!.putImageData(img, 0, 0)
  }, [result, open])

  const save = useApiMutation(
    async () => {
      const body = {
        label: label.trim(),
        folder: image?.folder ?? '',
        description: description.trim(),
        width: result!.width,
        height: result!.height,
        format: IMAGE_FORMAT,
        dataBase64: source ? encodeImage(result!) : image!.dataBase64,
      }
      return image ? api.updateSprite(image.id, body) : api.createSprite({ id: effectiveId, ...body })
    },
    { invalidate: [keys.sprites], success: image ? 'Image saved' : 'Image imported', onSuccess: () => setOpen(false) },
  )

  const pick = (file: File | undefined) => {
    if (!file) return
    setFileError('')
    const url = URL.createObjectURL(file)
    const element = new Image()
    element.onload = () => {
      URL.revokeObjectURL(url)
      const next = { element, width: element.naturalWidth, height: element.naturalHeight, name: file.name }
      setSource(next)
      const size = fitWithin(next.width, next.height, DEFAULT_SIDE)
      setWidth(size.width)
      setHeight(size.height)
      setLocked(true)
      if (!image && !label) setLabel(file.name.replace(/\.[^.]+$/, '').replace(/[_-]+/g, ' '))
    }
    element.onerror = () => {
      URL.revokeObjectURL(url)
      setFileError(`“${file.name}” isn't a picture this browser can open.`)
    }
    element.src = url
  }

  // With the lock on, the other side follows to keep the picture's own shape
  const setSide = (side: 'width' | 'height', value: number) => {
    const v = Math.max(1, Math.min(MAX_IMAGE_SIDE, value || 1))
    const ratio = source ? source.width / source.height : 1
    if (side === 'width') {
      setWidth(v)
      if (locked && source) setHeight(Math.max(1, Math.min(MAX_IMAGE_SIDE, Math.round(v / ratio))))
    } else {
      setHeight(v)
      if (locked && source) setWidth(Math.max(1, Math.min(MAX_IMAGE_SIDE, Math.round(v * ratio))))
    }
  }

  const unchanged = !!image && !source && label.trim() === image.label && description.trim() === image.description
  const canSave = !!result && sizeOk && !!label.trim() && !!effectiveId && !idTaken && !unchanged && !save.isPending

  return (
    <Dialog
      open={open}
      onOpenChange={(o) => {
        setOpen(o)
        if (o) {
          setSource(null)
          setLabel(image?.label ?? '')
          setDescription(image?.description ?? '')
          setId('')
          setIdTouched(false)
          setWidth(image?.width ?? DEFAULT_SIDE)
          setHeight(image?.height ?? DEFAULT_SIDE)
          setLocked(true)
          setFit('cover')
          setDither(true)
          setFileError('')
        }
      }}
    >
      <DialogTrigger asChild>{children}</DialogTrigger>
      <DialogContent className="sm:max-w-2xl">
        <form
          className="grid gap-4"
          onSubmit={(e) => {
            e.preventDefault()
            if (canSave) save.mutate(undefined)
          }}
        >
          <DialogHeader>
            <DialogTitle>{image ? `Edit “${image.label || image.id}”` : 'Import picture'}</DialogTitle>
            <DialogDescription>
              The picture is scaled to the size below and converted to the display's 16-bit colour. Transparent parts of a PNG stay see-through.
            </DialogDescription>
          </DialogHeader>

          <div className="grid gap-4 sm:grid-cols-[minmax(0,1fr)_minmax(0,1fr)]">
            <div className="grid content-start gap-4">
              <Field label={image ? 'Replace with' : 'Picture'} hint={fileError || (source ? `${source.name} · ${source.width}×${source.height}` : undefined)}>
                <Input type="file" accept="image/*" onChange={(e) => pick(e.target.files?.[0])} />
              </Field>
              {source && (
                <>
                  <div className="grid grid-cols-[1fr_auto_1fr] items-end gap-2">
                    <Field label="Width">
                      <Input type="number" min={1} max={MAX_IMAGE_SIDE} value={width} onChange={(e) => setSide('width', parseInt(e.target.value))} className="font-mono" />
                    </Field>
                    <Button
                      type="button"
                      variant="ghost"
                      size="icon"
                      onClick={() => setLocked((l) => !l)}
                      aria-pressed={locked}
                      aria-label="Keep the picture's shape"
                      title={locked ? 'Keeping the picture’s shape' : 'Width and height set separately'}
                    >
                      {locked ? <Link2 /> : <Link2Off />}
                    </Button>
                    <Field label="Height">
                      <Input type="number" min={1} max={MAX_IMAGE_SIDE} value={height} onChange={(e) => setSide('height', parseInt(e.target.value))} className="font-mono" />
                    </Field>
                  </div>
                  {!locked && (
                    <Field label="When the shape differs">
                      <ToggleGroup type="single" variant="outline" size="sm" value={fit} onValueChange={(v) => v && setFit(v as ImportOptions['fit'])} className="w-full">
                        <ToggleGroupItem value="cover" className="flex-1 text-xs">
                          Fill and crop
                        </ToggleGroupItem>
                        <ToggleGroupItem value="contain" className="flex-1 text-xs">
                          Fit inside
                        </ToggleGroupItem>
                      </ToggleGroup>
                    </Field>
                  )}
                  <label className="flex items-center gap-2 text-sm">
                    <Switch checked={dither} onCheckedChange={setDither} />
                    Dither, to smooth gradients
                  </label>
                </>
              )}
              <Field label="Label">
                <Input value={label} onChange={(e) => setLabel(e.target.value)} placeholder="Workshop logo" />
              </Field>
              {!image && (
                <Field label="ID" hint={idTaken ? 'A sprite or image with this ID already exists.' : undefined}>
                  <Input
                    value={effectiveId}
                    onChange={(e) => {
                      setIdTouched(true)
                      setId(sanitizeId(e.target.value))
                    }}
                    placeholder="workshop_logo"
                    className="font-mono"
                  />
                </Field>
              )}
              <Field label="Description" hint="Optional.">
                <Textarea value={description} onChange={(e) => setDescription(e.target.value)} />
              </Field>
            </div>

            <div className="grid content-start gap-2">
              <span className="text-sm font-medium">As the display draws it</span>
              <div className="grid aspect-square place-items-center rounded-md border bg-[repeating-conic-gradient(#1a1a1a_0_25%,#0a0a0a_0_50%)] bg-[length:16px_16px] p-3">
                {result?.rgb ? (
                  <canvas ref={preview} className="pixelated max-h-full max-w-full" style={{ aspectRatio: `${result.width} / ${result.height}`, width: '100%' }} />
                ) : (
                  <span className="text-xs text-muted-foreground">Choose a picture</span>
                )}
              </div>
              {result && (
                <p className="text-xs text-muted-foreground">
                  {result.width}×{result.height} · {kb(imageBytes(result))} on the display
                  {!sizeOk && ` · at most ${MAX_IMAGE_SIDE} a side`}
                </p>
              )}
            </div>
          </div>

          <DialogFooter>
            <Button type="submit" disabled={!canSave}>
              {image ? 'Save' : 'Import'}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
