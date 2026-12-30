import type { ServerLine } from '../api'
import { ago, fullDate } from '../format'
import { useData } from '../live'
import { count, t } from '../texts'
import { Loading, Panel } from '../ui'
import { useNow } from '../useNow'
import { statusText } from './Overview'

/** Every server that someone can open, at a glance. */
export function AllServers() {
  const now = useNow()
  const { data, error } = useData<ServerLine[]>('/servers', 'servers', 'server', 'reports', 'ranks', 'settings', 'shared', 'others')
  if (!data) return <Loading error={error} />
  const playing = data.reduce((sum, s) => sum + s.players, 0)
  const online = data.filter((s) => s.status === 'online').length
  return (
    <Panel title={t('All servers')} note={t('{0} right now. {1} online.', count(playing, '1 player', '{0} players'), count(data.length, '{1} of 1 server', '{1} of {0} servers', online))}>
      <table>
        <thead><tr><th>{t('Server')}</th><th>{t('Status')}</th><th>{t('Map')}</th><th className="number">{t('Players')}</th><th className="number">{t('Open reports')}</th></tr></thead>
        <tbody>
          {data.map((s) => (
            <tr key={s.id}>
              <td className="wrap">
                <a className="player" href={`#/${s.id}/overview`}><strong>{s.name}</strong></a>
                {s.busy && <small>{s.busy}…</small>}
                {s.problem && <small className="error">{s.problem}</small>}
                {s.newVersion && !s.busy && <small>{t('There is a new version of the game server.')}</small>}
              </td>
              <td>
                <span className={`status ${s.status}`}>{s.status === 'offline' && !s.canPower ? t('Not answering') : statusText[s.status]}</span>
                {s.status !== 'online' && s.lastHeard && <small title={fullDate(s.lastHeard)}>{t('last seen {0}', ago(s.lastHeard, now))}</small>}
              </td>
              <td className="wrap" data-label={t('Map')}>{s.map ?? '–'}</td>
              <td className="number" data-label={t('Players')}>{s.status !== 'online' ? '–' : <a href={`#/${s.id}/players`}>{s.maxPlayers ? t('{0} of {1}', s.players, s.maxPlayers) : s.players}</a>}</td>
              <td className="number" data-label={t('Open reports')}>{s.openReports === null ? '–' : s.openReports > 0 ? <a href={`#/${s.id}/reports`}><span className="badge">{s.openReports}</span></a> : 0}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </Panel>
  )
}
