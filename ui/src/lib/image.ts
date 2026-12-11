// Image sprites: a coloured picture in the panel's own 16-bit colour (RGB565),
// with on/off transparency. The data is width × height pixels, two bytes each,
// little-endian, then a mask when some pixels are see-through: one bit a pixel in
// rows padded to whole bytes, leftmost pixel in the top bit, 1 = drawn. Nodes
// fetch these bytes as they are (server/Services/SpriteImage.cs).

import { stride, type Bitmap } from './sprite'
import type { Sprite } from './types'

export const IMAGE_FORMAT = 'rgb565'
/** The largest panel side anything draws on; the server refuses more. */
export const MAX_IMAGE_SIDE = 480

export const isImage = (s: Pick<Sprite, 'format'>) => s.format === IMAGE_FORMAT

// 4×4 ordered dither; the firmware (Renderer.cpp) and the server use the same table
// prettier-ignore
const BAYER = [
  [0, 8, 2, 10],
  [12, 4, 14, 6],
  [3, 11, 1, 9],
  [15, 7, 13, 5],
]

/** Whether a pixel of this colour is lit at (x, y) of its image on a monochrome panel. */
export function litOnMono(r: number, g: number, b: number, x: number, y: number): boolean {
  const luminance = (r * 77 + g * 150 + b * 29) >> 8
  return luminance > BAYER[y & 3][x & 3] * 16 + 8
}

// A 5- or 6-bit channel as the 8 bits the panel shows
const from5 = (v: number) => (v * 527 + 23) >> 6
const from6 = (v: number) => (v * 259 + 33) >> 6

const bytesOf = (b64: string) => {
  try {
    return Uint8Array.from(atob(b64), (c) => c.charCodeAt(0))
  } catch {
    return new Uint8Array()
  }
}

/** An image's pixels for drawing. Data that isn't a whole image of this size reads as fully see-through. */
export function decodeImage(b64: string, width: number, height: number): Bitmap {
  const count = width * height
  const bmp: Bitmap = { width, height, pixels: new Uint8Array(count), rgb: new Uint8Array(count * 3) }
  const data = bytesOf(b64)
  const s = stride(width)
  const hasMask = data.length === count * 2 + s * height
  if (data.length !== count * 2 && !hasMask) return bmp
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      const i = y * width + x
      const pixel = data[i * 2] | (data[i * 2 + 1] << 8)
      bmp.rgb![i * 3] = from5(pixel >> 11)
      bmp.rgb![i * 3 + 1] = from6((pixel >> 5) & 0x3f)
      bmp.rgb![i * 3 + 2] = from5(pixel & 0x1f)
      bmp.pixels[i] = hasMask ? (data[count * 2 + y * s + (x >> 3)] >> (7 - (x & 7))) & 1 : 1
    }
  }
  return bmp
}

/** The stored form of an image. The mask is left out when every pixel is drawn. */
export function encodeImage(bmp: Bitmap): string {
  const count = bmp.width * bmp.height
  const s = stride(bmp.width)
  const masked = bmp.pixels.some((p) => !p)
  const bytes = new Uint8Array(count * 2 + (masked ? s * bmp.height : 0))
  for (let i = 0; i < count; i++) {
    const pixel = ((bmp.rgb![i * 3] >> 3) << 11) | ((bmp.rgb![i * 3 + 1] >> 2) << 5) | (bmp.rgb![i * 3 + 2] >> 3)
    bytes[i * 2] = pixel & 0xff
    bytes[i * 2 + 1] = pixel >> 8
    if (masked && bmp.pixels[i]) {
      const x = i % bmp.width
      bytes[count * 2 + Math.floor(i / bmp.width) * s + (x >> 3)] |= 0x80 >> (x & 7)
    }
  }
  let bin = ''
  for (let i = 0; i < bytes.length; i += 0x8000) bin += String.fromCharCode(...bytes.subarray(i, i + 0x8000))
  return btoa(bin)
}

/** Bytes a node holds for an image of this size (and fetches each time it needs it). */
export const imageBytes = (bmp: Bitmap) =>
  bmp.width * bmp.height * 2 + (bmp.pixels.some((p) => !p) ? stride(bmp.width) * bmp.height : 0)

export interface ImportOptions {
  width: number
  height: number
  /** 'cover' fills the size and crops what sticks out; 'contain' fits the whole picture, see-through around it. */
  fit: 'cover' | 'contain'
  /** Break up the banding 16-bit colour gives smooth gradients. */
  dither: boolean
}

/**
 * A picture scaled and cropped to an image sprite. Colours are reduced to what
 * the panel can show, so the preview is what the display draws. A pixel less
 * than half opaque becomes see-through.
 */
export function bitmapFromPicture(img: CanvasImageSource, srcWidth: number, srcHeight: number, o: ImportOptions): Bitmap {
  const { width, height } = o
  const c = document.createElement('canvas')
  c.width = width
  c.height = height
  const ctx = c.getContext('2d', { willReadFrequently: true })!
  ctx.imageSmoothingQuality = 'high'
  const scale = o.fit === 'cover' ? Math.max(width / srcWidth, height / srcHeight) : Math.min(width / srcWidth, height / srcHeight)
  const w = srcWidth * scale
  const h = srcHeight * scale
  ctx.drawImage(img, (width - w) / 2, (height - h) / 2, w, h)
  const d = ctx.getImageData(0, 0, width, height).data

  const count = width * height
  const bmp: Bitmap = { width, height, pixels: new Uint8Array(count), rgb: new Uint8Array(count * 3) }
  // Rounds a channel down to `bits`, nudged by the dither pattern first, and back to 8 bits
  const reduce = (v: number, bits: number, x: number, y: number) => {
    const step = 256 >> bits
    const nudged = o.dither ? v + ((BAYER[y & 3][x & 3] + 0.5) / 16 - 0.5) * step : v
    const q = Math.min((1 << bits) - 1, Math.max(0, Math.round((nudged * ((1 << bits) - 1)) / 255)))
    return bits === 5 ? from5(q) : from6(q)
  }
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      const i = y * width + x
      if (d[i * 4 + 3] < 128) continue
      bmp.pixels[i] = 1
      bmp.rgb![i * 3] = reduce(d[i * 4], 5, x, y)
      bmp.rgb![i * 3 + 1] = reduce(d[i * 4 + 1], 6, x, y)
      bmp.rgb![i * 3 + 2] = reduce(d[i * 4 + 2], 5, x, y)
    }
  }
  return bmp
}
