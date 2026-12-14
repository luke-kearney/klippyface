// How a data value that is a time is written, as the firmware does it
// (formatDuration / formatTimeOfDay in src/engine/Config.cpp). Keep the two in step.

/** A data value's `format`; '' = the default for its key. */
export type TimeFormat = '' | 'duration_long' | 'duration_short' | 'duration_upper' | 'duration_clock' | 'time_24h' | 'time_12h'

/** Formats for a duration (seconds), with what 11 hours 32 minutes looks like. */
export const DURATION_FORMATS: { value: TimeFormat; label: string }[] = [
  { value: 'duration_long', label: '11 hours, 32 minutes' },
  { value: 'duration_short', label: '11h 32m' },
  { value: 'duration_upper', label: '11H 32M' },
  { value: 'duration_clock', label: '11:32' },
]

/** Formats for a time of day (minutes past midnight). */
export const TIME_OF_DAY_FORMATS: { value: TimeFormat; label: string }[] = [
  { value: 'time_24h', label: '14:35' },
  { value: 'time_12h', label: '2:35 PM' },
]

/** Time left, or time printing so far: seconds. */
export const isDurationKey = (key: string) => key.startsWith('klippyface.print.remaining') || key.endsWith('_duration')

/** When the print will be done: minutes past the server's midnight, 1440 and up a later day. */
export const isTimeOfDayKey = (key: string) => key.startsWith('klippyface.print.finish')

const isDurationFormat = (f: string) => DURATION_FORMATS.some((d) => d.value === f)
const isTimeOfDayFormat = (f: string) => TIME_OF_DAY_FORMATS.some((d) => d.value === f)

/** "11 hours, 32 minutes", "11h 32m", "11H 32M" or "11:32". Days and hours, or hours and minutes; never all three. */
export function formatDuration(seconds: number, format: TimeFormat): string {
  const minutes = seconds > 0 ? Math.floor(seconds / 60) : 0
  const days = Math.floor(minutes / 1440)
  const hours = Math.floor((minutes % 1440) / 60)
  const mins = minutes % 60

  if (format === 'duration_clock') return `${days * 24 + hours}:${String(mins).padStart(2, '0')}`

  const long = format === 'duration_long'
  const parts: string[] = []
  const add = (n: number, unit: string, letter: string) =>
    parts.push(long ? `${n} ${unit}${n === 1 ? '' : 's'}` : `${n}${format === 'duration_upper' ? letter.toUpperCase() : letter}`)
  if (days > 0) {
    add(days, 'day', 'd')
    if (hours > 0) add(hours, 'hour', 'h')
  } else {
    if (hours > 0) add(hours, 'hour', 'h')
    if (mins > 0 || hours === 0) add(mins, 'minute', 'm')
  }
  return parts.join(long ? ', ' : ' ')
}

/** "14:35" or "2:35 PM"; a later day adds " +1". */
export function formatTimeOfDay(minutesPastMidnight: number, format: TimeFormat): string {
  const minutes = minutesPastMidnight > 0 ? Math.floor(minutesPastMidnight) : 0
  const day = Math.floor(minutes / 1440)
  const hour = Math.floor((minutes % 1440) / 60)
  const minute = String(minutes % 60).padStart(2, '0')
  const text =
    format === 'time_12h'
      ? `${hour % 12 === 0 ? 12 : hour % 12}:${minute} ${hour < 12 ? 'AM' : 'PM'}`
      : `${String(hour).padStart(2, '0')}:${minute}`
  return day > 0 ? `${text} +${day}` : text
}

/**
 * A number as a data value shows it when it is a time, or null when it isn't one.
 * A format chosen for the element wins; otherwise the key says what the number is.
 */
export function formatTime(key: string, value: number, format: string | undefined): string | null {
  const f = (format ?? '') as TimeFormat
  if (isDurationFormat(f) || (f === '' && isDurationKey(key))) return formatDuration(value, f || 'duration_short')
  if (isTimeOfDayFormat(f) || (f === '' && isTimeOfDayKey(key))) return formatTimeOfDay(value, f || 'time_24h')
  return null
}
