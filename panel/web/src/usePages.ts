import { useState } from 'react'
import { get } from './api'
import { useAct } from './frame'
import { useData, type Part } from './live'

/** A list with the newest first, which keeps itself up to date, and older ones on request. The path has a "?" in it. */
export function usePages<T extends { id: number }>(path: string, size: number, part: Part) {
  const { data, error } = useData<T[]>(path, part)
  const [older, setOlder] = useState<T[]>([])
  const [ended, setEnded] = useState(false)
  const { busy, act } = useAct()

  const seen = new Set(data?.map((row) => row.id))
  const rows = data && [...data, ...older.filter((row) => !seen.has(row.id))]
  const showOlder = () => act(async () => {
    const next = await get<T[]>(`${path}&before=${rows!.at(-1)!.id}`)
    // New ones push others off the first page, so keep those too.
    setOlder([...(older.length ? older : data!), ...next])
    setEnded(next.length < size)
  })
  return { rows, error, busy, showOlder: !ended && data && data.length >= size ? () => void showOlder() : undefined }
}
