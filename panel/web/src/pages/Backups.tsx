import { useState } from 'react'
import { post, remove } from '../api'
import { useServer } from '../commands'
import { useAct, useFrame } from '../frame'
import { ago, fullDate, size } from '../format'
import { useData } from '../live'
import { t } from '../texts'
import { Ask, Empty, Loading, Panel } from '../ui'
import { useNow } from '../useNow'

type Backup = { name: string; at: number; size: number; kind: string }
const kinds: Record<string, string> = { manual: t('Made by hand'), scheduled: t('Made by the schedule'), 'before-restore': t('Made before restoring another one'), 'before-update': t('Made before an update of the addon') }

export function BackupsPage() {
  const { path, server, can } = useServer()
  const { open } = useFrame()
  const { busy, act } = useAct()
  const now = useNow()
  const { data, error } = useData<Backup[]>(path + '/backups', 'backups')
  const { data: config } = useData<{ keepBackups: number }>(can('panel.settings') ? path + '/config' : null, 'servers')

  const restore = (b: Backup) => open((close) => (
    <Ask title={t('Go back to this backup?')} action={t('Restore')} danger run={() => post(`${path}/backups/${b.name}/restore`)} onClose={close}>
      <p>{t("The server's saved data goes back to {0}. That includes bans, ranks and everything the gamemode saved.", fullDate(b.at))}</p>
      <p>{server.startedHere && <>{t('The server restarts.')} </>}{t('The panel backs up what is there now first.')}</p>
      {!server.canPower && <p><strong>{t('Stop the server at your host first.')}</strong> {t('Otherwise it overwrites what is put back.')}</p>}
    </Ask>
  ))
  const erase = (b: Backup) => open((close) => (
    <Ask title={t('Delete this backup?')} action={t('Delete')} danger run={() => remove(`${path}/backups/${b.name}`)} onClose={close}><p>{t("The backup from {0} can't be brought back.", fullDate(b.at))}</p></Ask>
  ))
  return (
    <Panel title={t('Backups')} action={<button className="primary" disabled={busy || server.busy !== null} onClick={() => void act(() => post(path + '/backups'))}>{t('Back up now')}</button>}
      note={t("A backup has the server's saved data: bans, ranks, reports and what the gamemode saved. It doesn't include the game itself.")
        + (server.kind === 'plugin' ? ' ' + t("The plugin can't put one back. Stop the server and do that with the files at your host.") : '')}>
      {config && <Keep key={config.keepBackups} keep={config.keepBackups} />}
      {!data ? <Loading error={error} /> : data.length === 0 ? <Empty>{t('No backups yet. The schedule can make them for you.')}</Empty> : (
        <table>
          <thead><tr><th>{t('Made')}</th><th className="number">{t('Size')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
          <tbody>
            {data.map((b) => (
              <tr key={b.name}>
                <td><strong>{fullDate(b.at)}</strong><small>{ago(b.at, now)}. {kinds[b.kind] ?? b.kind}</small></td>
                <td className="number" data-label={t('Size')}>{size(b.size)}</td>
                <td className="actions">
                  {server.kind !== 'plugin' && <button disabled={server.busy !== null} onClick={() => restore(b)}>{t('Restore')}</button>}
                  <a className="button" href={`/api${path}/backups/${b.name}`} download>{t('Download')}</a>
                  <button className="danger" onClick={() => erase(b)}>{t('Delete')}</button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Panel>
  )
}

function Keep({ keep }: { keep: number }) {
  const { path } = useServer()
  const { busy, act } = useAct()
  const [value, setValue] = useState(String(keep))
  return (
    <form className="line short" onSubmit={(e) => { e.preventDefault(); void act(() => post(path + '/config', { keepBackups: Number(value) }), t('Saved.')) }}>
      <label htmlFor="keep">{t('Keep the newest')}</label>
      <input id="keep" type="number" min={1} max={200} value={value} onChange={(e) => setValue(e.target.value)} required />
      <button disabled={busy || value === String(keep)}>{t('Save')}</button>
    </form>
  )
}
