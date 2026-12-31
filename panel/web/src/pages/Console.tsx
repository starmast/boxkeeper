import { useContext, useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react'
import { get, post } from '../api'
import { useServer } from '../commands'
import { useAct } from '../frame'
import { LiveContext, type ConsoleLine } from '../live'
import { t } from '../texts'
import { Empty, Panel } from '../ui'
import { LogFiles, LogPage } from './Logs'

const most = 2000

/** What a server says now, and what it wrote before. */
export function ConsolePage({ log }: { log?: string }) {
  const { server } = useServer()
  if (log) return <LogPage key={log} name={log} />
  return (
    <>
      {server.canPower && <LiveConsole />}
      <LogFiles key={server.status} />
    </>
  )
}

function LiveConsole() {
  const { path, server } = useServer()
  const { listen, versions } = useContext(LiveContext)
  const { act } = useAct()
  const [lines, setLines] = useState<ConsoleLine[]>([])
  const [text, setText] = useState('')
  const [typed, setTyped] = useState<string[]>([])
  const [back, setBack] = useState(0)
  const box = useRef<HTMLDivElement>(null)
  const atEnd = useRef(true)

  // Lines that arrive while the first ones load come twice, so every line is kept once.
  useEffect(() => {
    const add = (more: ConsoleLine[]) => setLines((old) => {
      const known = new Set(old.map((l) => l.id))
      const fresh = more.filter((l) => !known.has(l.id))
      return fresh.length === 0 ? old : [...old, ...fresh].sort((a, b) => a.id - b.id).slice(-most)
    })
    const stop = listen((line) => add([line]))
    get<ConsoleLine[]>(path + '/console').then(add, () => {})
    return stop
  }, [path, listen, versions.all])

  // Follow new lines, unless someone scrolled up to read.
  useLayoutEffect(() => {
    if (box.current && atEnd.current) box.current.scrollTop = box.current.scrollHeight
  }, [lines])

  const send = async () => {
    const command = text.trim()
    if (!command) return
    atEnd.current = true
    if (await act(() => post(path + '/console', { command }))) {
      setTyped([command, ...typed.filter((t) => t !== command)].slice(0, 50))
      setText('')
      setBack(0)
    }
  }

  const recall = (e: KeyboardEvent) => {
    if (e.key !== 'ArrowUp' && e.key !== 'ArrowDown') return
    e.preventDefault()
    const next = Math.min(typed.length, Math.max(0, back + (e.key === 'ArrowUp' ? 1 : -1)))
    setBack(next)
    setText(next === 0 ? '' : typed[next - 1])
  }

  return (
    <Panel title={t('Console')}>
      {lines.length === 0 ? <Empty>{server.hearsConsole ? t('Nothing yet.') : server.kind === 'local' ? t('The console appears here when you start the server from this panel.') : t("Your host's console can't be followed right now. Commands still work while the server is running.")}</Empty> : (
        <div className="console" ref={box} tabIndex={0} role="log" aria-label={t('Console')} onScroll={(e) => {
          const el = e.currentTarget
          atEnd.current = el.scrollHeight - el.scrollTop - el.clientHeight < 40
        }}>
          {lines.map((l) => <div key={l.id} className={l.text.startsWith('> ') ? 'typed' : undefined} title={new Date(l.at * 1000).toLocaleTimeString()}>{l.text || ' '}</div>)}
        </div>
      )}
      <form className="line" onSubmit={(e) => { e.preventDefault(); void send() }}>
        <input className="code" value={text} onChange={(e) => setText(e.target.value)} onKeyDown={recall} aria-label={t('Console command')} placeholder={server.startedHere ? t('Type a command') : t('Start the server first')} disabled={!server.startedHere} spellCheck={false} autoComplete="off" maxLength={500} />
        <button disabled={!server.startedHere || !text.trim()}>{t('Send')}</button>
      </form>
      <p className="note">{t('Boxkeeper commands work here too, with "say" in front: {0}', 'say !ban Sam 2d spamming')}</p>
    </Panel>
  )
}
