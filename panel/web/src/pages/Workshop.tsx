import { useState } from 'react'
import { post, remove } from '../api'
import { useServer } from '../commands'
import { useAct } from '../frame'
import { fullDate, size } from '../format'
import { useData } from '../live'
import { t } from '../texts'
import { Empty, Loading, Panel } from '../ui'

type Item = { id: string; title: string | null; game: string | null; updated: number; size: number; missing: boolean }

export function WorkshopPage() {
  const { path, server } = useServer()
  const { data, error, reload } = useData<Item[]>(path + '/workshop')
  const { busy, act } = useAct()
  const [item, setItem] = useState('')
  const add = () => act(() => post(path + '/workshop', { item }), t('Added. The server installs it at its next start.')).then((ok) => {
    if (ok) setItem('')
    reload()
  })
  return (
    <Panel title={t('Workshop')} note={t('The server downloads and updates these every time it starts.')}>
      <form className="line" onSubmit={(e) => { e.preventDefault(); void add() }}>
        <input value={item} onChange={(e) => setItem(e.target.value)} aria-label={t('Workshop item')} placeholder={t('Paste a Steam Workshop address or number')} required />
        <button className="primary" disabled={busy || !item.trim()}>{t('Add')}</button>
      </form>
      {!data ? <Loading error={error} /> : data.length === 0 ? <Empty>{t('Nothing from the Workshop yet.')}</Empty> : (
        <table>
          <thead><tr><th>{t('Item')}</th><th>{t('Updated')}</th><th className="number">{t('Size')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
          <tbody>
            {data.map((i) => (
              <tr key={i.id}>
                <td>
                  <a href={`https://steamcommunity.com/sharedfiles/filedetails/?id=${i.id}`} target="_blank" rel="noreferrer"><strong>{i.title ?? i.id}</strong></a>
                  {i.missing && <small className="error">{t("Steam doesn't show this item to everyone. If it is unlisted, the server installs it all the same. If not, it is private or deleted.")}</small>}
                  {i.game && i.game !== server.game && <small className="error">{t("Made for {0}, so it won't work in this gamemode.", i.game)}</small>}
                </td>
                <td data-label={t('Updated')}>{i.updated ? fullDate(i.updated) : ''}</td>
                <td className="number" data-label={t('Size')}>{i.size ? size(i.size) : ''}</td>
                <td className="actions"><button disabled={busy} onClick={() => void act(() => remove(`${path}/workshop/${i.id}`), t('Removed. It is gone after the next start.')).then(reload)} aria-label={t('Remove {0}', i.title ?? i.id)}>{t('Remove')}</button></td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Panel>
  )
}
