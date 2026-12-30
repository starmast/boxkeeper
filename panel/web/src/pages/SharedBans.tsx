import { useState } from 'react'
import { post, remove, type Actor } from '../api'
import { lengths, SteamIdField } from '../commands'
import { useFrame } from '../frame'
import { actorName, duration, fullDate, givenAt, isSteamId, when } from '../format'
import { useData } from '../live'
import { listed, t } from '../texts'
import { Ask, Choices, Empty, Field, Loading, Panel, Switch, useFirst } from '../ui'
import { useNow } from '../useNow'

export type SharedKind = 'bans' | 'gags' | 'mutes'
export type SharedList = { pool: string; kind: SharedKind; name: string; servers: string[]; canGive: boolean; canLift: boolean; /** In minutes, or null for no limit. */ longest: number | null }
export type SharedLists = { canGiveRanks: boolean; lists: SharedList[] }

type Entry = { steamId: string; name: string; reason: string; by?: Actor | null; at: number; until: number; number: number; from?: string | null; missingOn: string[] }

type Words = { title: string; shared: string; give: string; lift: string; empty: string; add: string; giveOn: (where: string) => string; endsOn: (where: string) => string; change: (name: string) => string }
const words: Record<SharedKind, Words> = {
  bans: {
    title: t('Bans'), shared: t('Shared bans'), give: t('Ban'), lift: t('Unban'), empty: t('Nobody is banned.'), add: t('Ban by Steam ID'),
    giveOn: (where) => t('Ban on {0}', where), endsOn: (where) => t('This ends the ban on {0}.', where), change: (name) => t('Change the ban of {0}', name),
  },
  gags: {
    title: t('Gags (text chat)'), shared: t('Shared gags (text chat)'), give: t('Gag'), lift: t('Ungag'), empty: t('Nobody is gagged.'), add: t('Gag by Steam ID'),
    giveOn: (where) => t('Gag on {0}', where), endsOn: (where) => t('This ends the gag on {0}.', where), change: (name) => t('Change the gag of {0}', name),
  },
  mutes: {
    title: t('Mutes (voice)'), shared: t('Shared mutes (voice)'), give: t('Mute'), lift: t('Unmute'), empty: t('Nobody is muted.'), add: t('Mute by Steam ID'),
    giveOn: (where) => t('Mute on {0}', where), endsOn: (where) => t('This ends the mute on {0}.', where), change: (name) => t('Change the mute of {0}', name),
  },
}

/** The bans, gags and mutes that count on several servers. The address says which list, such as #/shared/all/bans. */
export function SharedBansPage({ lists, pool, kind, home }: { lists?: SharedLists; pool?: string; kind?: string; /** The server whose pages show more about a player. */ home: string | null }) {
  if (!lists) return <Loading />
  const list = lists.lists.find((l) => l.pool === pool && l.kind === kind) ?? lists.lists.find((l) => l.pool === pool) ?? lists.lists.find((l) => l.kind === kind) ?? lists.lists[0]
  if (!list) return <Loading error={t("Your servers don't share any bans, gags or mutes.")} />
  const pools = [...new Map(lists.lists.map((l) => [l.pool, l.name]))]
  const open = (pool: string, kind: string) => (location.hash = `#/shared/${pool}/${kind}`)
  return <List key={`${list.pool}/${list.kind}`} list={list} home={home} choices={(
    <>
      {pools.length > 1 && (
        <select aria-label={t('Where')} value={list.pool} onChange={(e) => open(e.target.value, list.kind)}>
          {pools.map(([id, name]) => <option key={id} value={id}>{name}</option>)}
        </select>
      )}
      <Switch label={t('List')} value={list.kind} onChange={(kind) => open(list.pool, kind)} options={lists.lists.filter((l) => l.pool === list.pool).map((l) => [l.kind, words[l.kind].title])} />
    </>
  )} />
}

function List({ list, home, choices }: { list: SharedList; home: string | null; choices: React.ReactNode }) {
  const { open } = useFrame()
  const now = useNow()
  const [search, setSearch] = useState('')
  const path = `/shared/${list.pool}/${list.kind}`
  const { data, error } = useData<Entry[]>(path, 'shared', 'others', 'bans', 'gags', 'mutes')
  const { shared, lift, empty, add, endsOn, change } = words[list.kind]

  const wanted = search.trim().toLowerCase()
  const shown = (data ?? []).filter((p) => !wanted || (p.number > 0 && `#${p.number}` === wanted) || [p.name, p.steamId, p.reason, p.from ?? '', actorName(p.by)].some((t) => t.toLowerCase().includes(wanted)))
  const { first, more } = useFirst(shown)
  const edit = (entry?: Entry) => open((close) => <GiveForm list={list} entry={entry} onClose={close} />)
  const end = (entry: Entry) => open((close) => (
    <Ask title={`${lift}: ${entry.name}`} action={lift} run={async () => (await remove<{ message: string }>(`${path}/${entry.steamId}`)).message} onClose={close}>
      <p>{endsOn(listed(list.servers))}</p>
    </Ask>
  ))

  return (
    <Panel title={shared} action={list.canGive && <button onClick={() => edit()}>{add}</button>} note={t('These count on {0}. A server that is off gets changes when it is back.', listed(list.servers))}>
      <div className="filters">
        {choices}
        <input type="search" placeholder={t('Search names, Steam IDs, reasons and servers')} aria-label={t('Search this list')} value={search} onChange={(e) => setSearch(e.target.value)} />
      </div>
      {!data ? <Loading error={error} /> : shown.length === 0 ? <Empty>{data.length === 0 ? empty : t('Nothing matches that.')}</Empty> : (
        <><table>
          <thead><tr><th>{t('Player')}</th><th>{t('Reason')}</th><th>{t('By')}</th><th>{t('Ends')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
          <tbody>
            {first.map((p) => (
              <tr key={p.steamId}>
                <td>{home ? <a className="player" href={`#/${home}/players/${p.steamId}`}><strong>{p.name}</strong><small className="code">{p.steamId}</small></a> : <><strong>{p.name}</strong><small className="code">{p.steamId}</small></>}</td>
                <td className="wrap">{p.reason}{p.missingOn.length > 0 && <small>{t('Not on {0} yet, or their rank there protects them', listed(p.missingOn))}</small>}</td>
                <td data-label={t('By')}>{actorName(p.by)} <small title={fullDate(p.at)}>{givenAt(p, now)}</small></td>
                <td data-label={t('Ends')}>{p.until === 0 ? t('Never') : <span title={fullDate(p.until)}>{when(p.until, now)}</span>}</td>
                <td className="actions">
                  {list.canGive && <button onClick={() => edit(p)} aria-label={change(p.name)}>{t('Change')}</button>}
                  {list.canLift && <button onClick={() => end(p)} aria-label={`${lift}: ${p.name}`}>{lift}</button>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>{more}</>
      )}
    </Panel>
  )
}

/** The length that it already has. */
const unchanged = -1

function GiveForm({ list, entry, onClose }: { list: SharedList; entry?: Entry; onClose: () => void }) {
  const [steamId, setSteamId] = useState('')
  const [name, setName] = useState('')
  const [reason, setReason] = useState('')
  const { longest } = list
  const allowed = lengths.filter(([, l]) => longest === null || (l > 0 && l <= longest))
  const options: [string, number][] = [
    ...(entry ? [[t('As it is'), unchanged] as [string, number]] : []),
    ...allowed,
    ...(longest && !allowed.some(([, l]) => l === longest) ? [[duration(longest), longest] as [string, number]] : []),
  ]
  const usual = list.kind === 'bans' ? 1440 : 60
  const [minutes, setMinutes] = useState(entry ? unchanged : options.some(([, l]) => l === usual) ? usual : (options[0]?.[1] ?? 0))
  const { give, giveOn, change } = words[list.kind]
  const path = `/shared/${list.pool}/${list.kind}`
  const run = async () => (entry
    ? await post<{ message: string }>(`${path}/${entry.steamId}`, { reason, minutes: minutes === unchanged ? null : minutes })
    : await post<{ message: string }>(path, { steamId: steamId.trim(), name, reason, minutes })).message
  return (
    <Ask title={entry ? change(entry.name) : giveOn(listed(list.servers))} action={entry ? t('Save') : give} danger={!entry && list.kind === 'bans'} valid={!!entry || isSteamId(steamId.trim())} run={run} onClose={onClose}>
      {!entry && (
        <>
          <SteamIdField value={steamId} onChange={setSteamId} />
          <Field label={t('Name')} optional><input value={name} onChange={(e) => setName(e.target.value)} maxLength={64} /></Field>
        </>
      )}
      <Choices legend={t('For how long')} options={options} value={minutes} onChange={setMinutes} />
      <Field label={t('Reason')}><input value={reason} onChange={(e) => setReason(e.target.value)} maxLength={200} placeholder={entry ? t('As it is') : t('The player will see this')} data-first={entry ? true : undefined} /></Field>
    </Ask>
  )
}
