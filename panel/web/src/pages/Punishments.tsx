import { useState } from 'react'
import type { Punishment } from '../api'
import { useCommands, useServer } from '../commands'
import { actorName, fullDate, givenAt, when } from '../format'
import { useData } from '../live'
import { t } from '../texts'
import { Empty, Loading, Panel, Switch, useFirst } from '../ui'
import { useNow } from '../useNow'
import { PlayerLink } from './Players'

const lists = {
  bans: { title: t('Bans'), add: 'ban', lift: 'unban', empty: t('Nobody is banned.') },
  gags: { title: t('Gags (text chat)'), add: 'gag', lift: 'ungag', empty: t('Nobody is gagged.') },
  mutes: { title: t('Mutes (voice)'), add: 'mute', lift: 'unmute', empty: t('Nobody is muted.') },
  jails: { title: t('Jail'), add: 'jail', lift: 'unjail', empty: t('Nobody is in jail.') },
}
type List = keyof typeof lists

export function PunishmentsPage() {
  const { server, path, command, mayAct } = useServer()
  const { ask, busy } = useCommands()
  const now = useNow()
  const [list, setList] = useState<List>('bans')
  const [search, setSearch] = useState('')
  const { data, error } = useData<Punishment[]>(`${path}/${list}`, list)
  const { add, lift, empty } = lists[list]

  const wanted = search.trim().toLowerCase()
  const shared = list !== 'jails' ? server.shares[list] : undefined
  const note = shared && (server.gives ? t('These are shared ({0}). What you do here also counts on the other servers.', shared.name) : t("This server also gets the shared ones ({0}). It can't change those, and its own only count here.", shared.name))
  const numberOf = (p: Punishment) => (p.number ? `#${p.number}` : '')
  const shown = (data ?? []).filter((p) => !wanted || numberOf(p) === wanted || [p.name, p.steamId, p.reason, p.from ?? '', actorName(p.by)].some((t) => t.toLowerCase().includes(wanted)))
  const { first, more } = useFirst(shown)
  return (
    <Panel title={t('Bans and mutes')} action={command(add) && !command(add)!.online && <button onClick={() => ask(add)}>{t('{0} by Steam ID', command(add)!.title)}</button>} note={note}>
      <div className="filters">
        <Switch label={t('List')} value={list} onChange={setList} options={(Object.keys(lists) as List[]).filter((l) => l !== 'jails' || command('jail') || list === l).map((l) => [l, lists[l].title])} />
        <input type="search" placeholder={list === 'bans' ? t('Search names, Steam IDs and reasons, or #12') : t('Search names, Steam IDs and reasons')} aria-label={t('Search this list')} value={search} onChange={(e) => setSearch(e.target.value)} />
      </div>
      {!data ? <Loading error={error} /> : shown.length === 0 ? <Empty>{data.length === 0 ? empty : t('Nothing matches that.')}</Empty> : (
        <><table>
          <thead><tr><th>{t('Player')}</th><th>{t('Reason')}</th><th>{t('By')}</th><th>{t('Ends')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
          <tbody>
            {first.map((p) => (
              <tr key={p.steamId}>
                <td><PlayerLink {...p} /></td>
                <td className="wrap">{p.reason}{p.number > 0 && <small>{t('Number: {0}', numberOf(p))}</small>}</td>
                <td data-label={t('By')}>{actorName(p.by)} <small title={fullDate(p.at)}>{givenAt(p, now)}</small></td>
                <td data-label={t('Ends')}>{p.until === 0 ? t('Never') : <span title={fullDate(p.until)}>{when(p.until, now)}</span>}</td>
                <td className="actions">
                  {list === 'bans' && !p.locked && command('ban.edit') && mayAct(p.steamId) && <button disabled={busy} onClick={() => ask('ban.edit', p)} aria-label={t('Change the ban of {0}', p.name)}>{t('Change')}</button>}
                  {!p.locked && command(lift) && mayAct(p.steamId) && <button disabled={busy} onClick={() => ask(lift, p)} aria-label={`${command(lift)!.title} ${p.name}`}>{command(lift)!.title}</button>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>{more}</>
      )}
    </Panel>
  )
}
