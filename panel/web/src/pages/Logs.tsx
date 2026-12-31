import { useDeferredValue, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { save } from '../api'
import { useServer } from '../commands'
import { DebugLogs } from '../debug'
import { ago, size } from '../format'
import { useAct } from '../frame'
import { useData } from '../live'
import { count, t } from '../texts'
import { Empty, Loading, Panel } from '../ui'
import { useNow } from '../useNow'

type LogFile = { name: string; size: number; /** Not every kind of connection knows this. */ at: number | null }

/** What the server wrote by itself, a file for each start. This also works for rented servers that have no live console. */
export function LogFiles() {
  const { path, server, session } = useServer()
  const now = useNow()
  const { data, error } = useData<LogFile[]>(path + '/logs')
  return (
    <Panel title={t('Log files')} action={session.panelOwner && <DebugLogs server={server.id} />}
      note={(server.canPower ? '' : t('This kind of connection has no live console, but the server writes the same things into these files.') + ' ') + t('Each start of the server begins a new one, and the game only keeps the newest.')}>
      {!data ? <Loading error={error} /> : data.length === 0 ? <Empty>{t('There are none, or the panel can\'t reach the folder "logs" of this server.')}</Empty> : (
        <table>
          <thead><tr><th>{t('File')}</th><th className="number">{t('Size')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
          <tbody>
            {data.map((f, i) => (
              <tr key={f.name}>
                <td><a href={`#/${server.id}/console/${f.name}`}><strong>{f.name}</strong></a><small>{[i === 0 && t('The newest one'), f.at && t('last written {0}', ago(f.at, now))].filter(Boolean).join(', ')}</small></td>
                <td className="number" data-label={t('Size')}>{size(f.size)}</td>
                <td className="actions"><SaveLog name={f.name} /></td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Panel>
  )
}

function SaveLog({ name }: { name: string }) {
  const { path } = useServer()
  const { busy, act } = useAct()
  return <button disabled={busy} aria-label={`${t('Download')} ${name}`} onClick={() => void act(() => save(`${path}/logs/${name}/file`))}>{t('Download')}</button>
}

/** Tens of thousands of lines at once would make the page slow. */
const atOnce = 5000

/** One log, from the end, with a search that only leaves the lines that fit. */
export function LogPage({ name }: { name: string }) {
  const { path, server } = useServer()
  const { data, error, reload } = useData<{ text: string; isCut: boolean }>(`${path}/logs/${name}`)
  const [search, setSearch] = useState('')
  const [most, setMost] = useState(atOnce)
  const box = useRef<HTMLDivElement>(null)
  /** How far from its end the text is scrolled. */
  const fromEnd = useRef(0)

  // Typing goes on while a long log is still being searched.
  const wanted = useDeferredValue(search.trim().toLowerCase())
  const lines = useMemo(() => data?.text.trimEnd().split('\n') ?? [], [data])
  const found = useMemo(() => (wanted ? lines.filter((l) => l.toLowerCase().includes(wanted)) : lines), [lines, wanted])
  const text = useMemo(() => found.slice(-most).join('\n'), [found, most])
  const left = found.length - most

  // What happened last is what most people look for. Earlier lines come above what someone is reading.
  useLayoutEffect(() => {
    if (box.current) box.current.scrollTop = box.current.scrollHeight - fromEnd.current
    fromEnd.current = 0
  }, [text])
  const showEarlier = () => {
    if (box.current) fromEnd.current = box.current.scrollHeight - box.current.scrollTop
    setMost(most + atOnce)
  }

  return (
    <Panel title={name} action={<><a href={`#/${server.id}/console`}>{t('All log files')}</a><button onClick={reload}>{t('Load again')}</button><SaveLog name={name} /></>}>
      {!data ? <Loading error={error} /> : (
        <>
          <div className="filters">
            <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder={t('Search this log, such as a name or "error"')} aria-label={t('Search this log')} />
          </div>
          {left > 0 && <button className="earlier" onClick={showEarlier}>{t('Show earlier lines ({0} left)', left)}</button>}
          {text ? <div className="console" ref={box} tabIndex={0} role="region" aria-label={name}>{text}</div> : <Empty>{wanted ? t('No line has that in it.') : t('This log is empty.')}</Empty>}
          <p className="note">{wanted ? t('{0} of {1} lines.', found.length, lines.length) : count(lines.length, '1 line.', '{0} lines.')}{data.isCut && ' ' + t('This is only the end of a long log. The download has more of it.')}</p>
        </>
      )}
    </Panel>
  )
}
