import { useState } from 'react'

/** A string setting kept in the browser, so it survives reloads; in memory only when storage is unavailable. */
export function useStoredState<T extends string>(key: string, initial: T) {
  const [v, setV] = useState<T>(() => {
    try {
      return (localStorage.getItem(key) as T) || initial
    } catch {
      return initial
    }
  })
  const set = (x: T) => {
    setV(x)
    try {
      localStorage.setItem(key, x)
    } catch {
      // storage unavailable; keep in memory only
    }
  }
  return [v, set] as const
}
