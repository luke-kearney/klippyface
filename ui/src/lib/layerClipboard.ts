// A copied layer, kept in the browser so it can be pasted into another frame,
// set, group or tab. Not the system clipboard: only the editor reads it.

import type { FrameElement } from './types'

const KEY = 'klippyface.editor.layer'

/** Everything that makes a layer what it is; where it sits in the stack isn't copied. */
export type CopiedLayer = Pick<
  FrameElement,
  'type' | 'value' | 'label' | 'color' | 'colorKey' | 'x' | 'y' | 'size' | 'width' | 'height' | 'barConfig' | 'format'
>

let memory: CopiedLayer | null = null

export function copyLayer(el: FrameElement): CopiedLayer {
  const layer: CopiedLayer = {
    type: el.type,
    value: el.value,
    label: el.label,
    color: el.color,
    colorKey: el.colorKey,
    x: el.x,
    y: el.y,
    size: el.size,
    width: el.width,
    height: el.height,
    barConfig: el.barConfig,
    format: el.format,
  }
  memory = layer
  try {
    localStorage.setItem(KEY, JSON.stringify(layer))
  } catch {
    // storage unavailable: pasting still works in this tab
  }
  return layer
}

export function copiedLayer(): CopiedLayer | null {
  try {
    const parsed: unknown = JSON.parse(localStorage.getItem(KEY) ?? 'null')
    if (parsed && typeof parsed === 'object' && 'type' in parsed && 'value' in parsed) return parsed as CopiedLayer
  } catch {
    // unreadable: fall back to this tab's copy
  }
  return memory
}
