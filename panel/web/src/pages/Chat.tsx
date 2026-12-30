import { useState } from 'react'
import type { Activity } from '../api'
import { useCommands, useServer } from '../commands'
import { actorName, ago, fullDate } from '../format'
import { useData } from '../live'
import { t } from '../texts'
import { Empty, Loading, Panel } from '../ui'
import { useNow } from '../useNow'

export function ChatPage() {
  const { path } = useServer()
  const { now: send, busy } = useCommands()
  const now = useNow()
  const [text, setText] = useState('')
  const { data, error } = useData<Activity[]>(path + '/activity?group=staff', 'activity')

  return (
    <Panel title={t('Staff chat')} note={t("Staff in the game see what you write here. Players don't.")}>
      <form className="line" onSubmit={(e) => { e.preventDefault(); void send('staff.say', { text }).then((ok) => ok && setText('')) }}>
        <input value={text} onChange={(e) => setText(e.target.value)} maxLength={300} aria-label={t('Message')} placeholder={t('Write to the other staff')} required autoComplete="off" />
        <button className="primary" disabled={busy || !text.trim()}>{t('Send')}</button>
      </form>
      {!data ? <Loading error={error} /> : data.length === 0 ? <Empty>{t('No messages yet.')}</Empty> : (
        <ol className="history">
          {data.map((a) => (
            <li key={a.id}>
              <time dateTime={new Date(a.at * 1000).toISOString()} title={fullDate(a.at)}>{ago(a.at, now)}</time>
              <div><strong>{actorName(a.actor)}</strong>{a.type === 'announce' && <span className="chip">{t('to everyone')}</span>} {a.reason ?? a.message}</div>
            </li>
          ))}
        </ol>
      )}
    </Panel>
  )
}
