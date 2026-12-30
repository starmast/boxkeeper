import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react'
import { ApiError, get } from './api'

export type ConsoleLine = { id: number; at: number; text: string }

/** What the panel says has changed. "servers" is the list of servers and their settings, "shared" what they share, "appeals" what banned players wrote, and "others" anything on a server that isn't open. */
export type Part = 'server' | 'bans' | 'gags' | 'mutes' | 'jails' | 'ranks' | 'history' | 'reports' | 'settings' | 'activity' | 'waiting' | 'backups' | 'samples' | 'servers' | 'shared' | 'appeals' | 'others'

type Live = {
  /** False while the page has lost touch with the panel and may be out of date. */
  connected: boolean
  versions: Record<string, number>
  listen: (hear: (line: ConsoleLine) => void) => () => void
  /** The person was signed out, or can't open this server any more. */
  lostAccess: () => void
}

export const LiveContext = createContext<Live>({ connected: true, versions: {}, listen: () => () => {}, lostAccess: () => {} })

/** Stays in touch with the panel about the open server, if there is one, and more roughly about the others. */
export function useLiveConnection(server: string | null, onLostAccess: () => void): Live {
  const [connected, setConnected] = useState(true)
  const [versions, setVersions] = useState<Record<string, number>>({})
  const listeners = useRef(new Set<(line: ConsoleLine) => void>())
  const lost = useRef(onLostAccess)
  const panelVersion = useRef<string | null>(null)
  useEffect(() => {
    lost.current = onLostAccess
  })

  useEffect(() => {
    let source: EventSource
    let retry: ReturnType<typeof setTimeout>
    const bump = (part: string) => setVersions((old) => ({ ...old, [part]: (old[part] ?? 0) + 1 }))

    const open = () => {
      source = new EventSource(server ? `/api/servers/${server}/live` : '/api/live')
      source.addEventListener('changed', (e) => {
        if (e.data === 'hello') {
          setConnected(true)
          bump('all')
        } else if (e.data !== 'still-here') bump(e.data)
      })
      source.addEventListener('version', (e) => {
        // The panel was updated, and this page is from before that.
        if (panelVersion.current && panelVersion.current !== e.data) location.reload()
        panelVersion.current = e.data
      })
      source.addEventListener('console', (e) => {
        const line = JSON.parse(e.data) as ConsoleLine
        listeners.current.forEach((hear) => hear(line))
      })
      source.onerror = () => {
        setConnected(false)
        // The browser reconnects by itself unless the panel refused, which happens when the session has ended.
        if (source.readyState === EventSource.CLOSED) {
          lost.current()
          retry = setTimeout(open, 3000)
        }
      }
    }
    open()
    return () => {
      clearTimeout(retry)
      source.close()
      setConnected(true)
    }
  }, [server])

  const listen = useCallback((hear: (line: ConsoleLine) => void) => {
    listeners.current.add(hear)
    return () => void listeners.current.delete(hear)
  }, [])
  const lostAccess = useCallback(() => lost.current(), [])
  return useMemo(() => ({ connected, versions, listen, lostAccess }), [connected, versions, listen, lostAccess])
}

/** Loads something, and loads it again when one of its parts changes. */
export function useData<T>(path: string | null, ...parts: Part[]) {
  const { versions, lostAccess } = useContext(LiveContext)
  const [state, setState] = useState<{ path: string | null; data?: T; error?: string }>({ path: null })
  const [again, setAgain] = useState(0)
  const version = ['all', ...parts].reduce((sum, part) => sum + (versions[part] ?? 0), 0)

  useEffect(() => {
    if (!path) return
    let current = true
    get<T>(path).then(
      (data) => current && setState({ path, data }),
      (e: ApiError) => {
        if (!current) return
        if (e.status === 401) lostAccess()
        setState((old) => ({ path, data: old.path === path ? old.data : undefined, error: e.message }))
      },
    )
    return () => {
      current = false
    }
  }, [path, version, again, lostAccess])

  const reload = useCallback(() => setAgain((n) => n + 1), [])
  const fits = state.path === path
  return { data: fits ? state.data : undefined, error: fits ? state.error : undefined, reload }
}
