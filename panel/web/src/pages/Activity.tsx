import { useState } from 'react'
import type { Activity } from '../api'
import { useServer } from '../commands'
import { ago, describe, fullDate, isWarning } from '../format'
import { t } from '../texts'
import { Empty, Loading, Panel } from '../ui'
import { useNow } from '../useNow'
import { usePages } from '../usePages'

const groups: [string, string][] = [
  ['', t('Everything')],
  ['bans', t('Bans')],
  ['punishments', t('Kicks, warnings and mutes')],
  ['reports', t('Reports')],
  ['appeals', t('Ban appeals')],
  ['staff', t('Staff chat and announcements')],
  ['players', t('Joining and leaving')],
  ['server', t('Server')],
  ['changes', t('Changes to ranks and settings')],
  ['actions', t('Other staff actions')],
  ['modules', t('Modules')],
]

/** What players do. It is never part of "Everything", because there is so much of it. */
const logs: [string, string][] = [
  ['logs', t('Chat, kills and building')],
  ['chat', t('Chat and private messages')],
  ['kills', t('Kills')],
  ['building', t('Building')],
]

/** Opens with everything that one player said and did if there is a Steam ID in the address. */
export function ActivityPage({ steamId = '' }: { steamId?: string }) {
  const { path } = useServer()
  const [group, setGroup] = useState(steamId ? 'logs' : '')
  const [search, setSearch] = useState(steamId)
  const query = new URLSearchParams({ ...(group && { group }), ...(search.trim() && { search: search.trim() }) }).toString()
  return (
    <Panel title={t('Activity')}>
      <div className="filters">
        <select value={group} onChange={(e) => setGroup(e.target.value)} aria-label={t('Kind of activity')}>
          {groups.map(([id, title]) => <option key={id} value={id}>{title}</option>)}
          <optgroup label={t('What players do')}>
            {logs.map(([id, title]) => <option key={id} value={id}>{title}</option>)}
          </optgroup>
        </select>
        <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder={t('Search names, Steam IDs and text')} aria-label={t('Search activity')} />
      </div>
      <Pages key={query} path={`${path}/activity?${query}`} />
    </Panel>
  )
}

/** The newest events, which keep themselves up to date, and older ones on request. */
export function Pages({ path }: { path: string }) {
  const { rows, error, busy, showOlder } = usePages<Activity>(path, 50, 'activity')
  if (!rows) return <Loading error={error} />
  if (rows.length === 0) return <Empty>{t('Nothing here.')}</Empty>
  return (
    <>
      <ActivityList activity={rows} />
      {showOlder && <button className="more" disabled={busy} onClick={showOlder}>{t('Show older')}</button>}
    </>
  )
}

export function ActivityList({ activity }: { activity: Activity[] }) {
  const { ranks } = useServer()
  return <Lines activity={activity} describe={(a) => describe(a, ranks.ranks)} />
}

export function Lines({ activity, describe }: { activity: Activity[]; describe: (a: Activity) => { text: string; detail?: string | null } }) {
  const now = useNow()
  return (
    <ol className="history">
      {activity.map((a) => {
        const { text, detail } = describe(a)
        return (
          <li key={a.id} className={isWarning(a.type) ? 'warning' : undefined}>
            <time dateTime={new Date(a.at * 1000).toISOString()} title={fullDate(a.at)}>{ago(a.at, now)}</time>
            <div>{text}{detail && <small>{detail}</small>}</div>
          </li>
        )
      })}
    </ol>
  )
}
