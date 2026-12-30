import { useState } from 'react'
import type { Outcome, Rank, RankedUser, ServerLine } from '../api'
import { useCommands, useServer } from '../commands'
import { useFrame } from '../frame'
import { fullDate, lasting, when } from '../format'
import { useData } from '../live'
import { count, listed, maybe, t } from '../texts'
import { Ask, Check, Empty, Field, Loading, Panel, Switch, useFirst } from '../ui'
import { useNow } from '../useNow'
import { PlayerLink } from './Players'
import { PlaytimeRanks } from './Playtime'

export function StaffPage() {
  const { server, ranks, command, mayAct, rankName, rankOf, session } = useServer()
  const { ask } = useCommands()
  const now = useNow()
  const strength = (id: string) => ranks.ranks.find((r) => r.id === id)?.immunity ?? 0
  const sorted = (users: RankedUser[]) => [...users].sort((a, b) => strength(b.rank) - strength(a.rank) || a.name.localeCompare(b.name))
  const users = sorted(ranks.users)
  const { first, more } = useFirst(users)
  const shared = sorted(ranks.shared?.users ?? [])
  const canEdit = !!command('rank.set')
  return (
    <>
      <Panel title={t('Staff')} action={canEdit && <button onClick={() => ask('rank.set')}>{t('Add staff')}</button>}>
        {users.length === 0 ? <Empty>{t('Nobody has a rank yet.')}</Empty> : (
          <><table>
            <thead><tr><th>{t('Name')}</th><th>{t('Rank')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
            <tbody>
              {first.map((u) => (
                <tr key={u.steamId}>
                  <td><PlayerLink {...u} /></td>
                  <td>{rankName(u.rank)}{u.until ? <small title={fullDate(u.until)}>{t('ends {0}', when(u.until, now))}</small> : null}{rankOf(u.steamId) !== u.rank && <small>{t('{0} counts, from a shared rank', rankName(rankOf(u.steamId)))}</small>}</td>
                  <td className="actions">{canEdit && mayAct(u.steamId) && <button onClick={() => ask('rank.set', u)} aria-label={t("Change {0}'s rank", u.name)}>{t('Change rank')}</button>}</td>
                </tr>
              ))}
            </tbody>
          </table>{more}</>
        )}
      </Panel>
      {shared.length > 0 && (
        <Panel title={t('Shared staff')} action={session.panelOwner && <a href="#/sharing">{t('Sharing')}</a>} note={t('Their rank counts on several servers and can only be changed on the Sharing page.')}>
          <table>
            <thead><tr><th>{t('Name')}</th><th>{t('Rank')}</th></tr></thead>
            <tbody>
              {shared.map((u) => (
                <tr key={u.steamId + u.rank}>
                  <td><PlayerLink {...u} /></td>
                  <td>{rankName(u.rank)}{u.until ? <small title={fullDate(u.until)}>{t('ends {0}', when(u.until, now))}</small> : null}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </Panel>
      )}
      <RankList />
      <PlaytimeRanks />
      {server.canSeeWork && <Work />}
    </>
  )
}

type Worker = { steamId: string; name: string; bans: number; kicks: number; warnings: number; silences: number; reports: number; seconds: number }

/** What staff did, and how long they were there. */
function Work() {
  const { path, server } = useServer()
  const [days, setDays] = useState('30')
  const [where, setWhere] = useState<'here' | 'all'>('here')
  const { data, error } = useData<Worker[]>(`${path}/work?days=${days}&all=${where === 'all'}`, 'ranks', 'history', 'reports')
  const { data: servers = [] } = useData<ServerLine[]>('/servers', 'servers')
  const isAlone = servers.length < 2
  return (
    <Panel title={t('What staff did')} note={isAlone ? undefined : where === 'here' ? t('Only on {0}. A shared ban counts on the server where it was given.', server.name) : t('On all servers where you can see this.')}>
      <div className="filters">
        <Switch label={t('How far back')} options={[7, 30, 90].map((d) => [String(d), count(d, '1 day', '{0} days')])} value={days} onChange={setDays} />
        {!isAlone && <Switch<'here' | 'all'> label={t('Where')} options={[['here', t('This server')], ['all', t('All servers')]]} value={where} onChange={setWhere} />}
      </div>
      {!data ? <Loading error={error} /> : data.length === 0 ? <Empty>{t('Nobody has a rank yet.')}</Empty> : (
        <table>
          <thead><tr><th>{t('Name')}</th><th className="number">{t('Bans')}</th><th className="number">{t('Kicks')}</th><th className="number">{t('Warnings')}</th><th className="number">{t('Gags and mutes')}</th><th className="number">{t('Finished reports')}</th><th className="number">{t('Played')}</th></tr></thead>
          <tbody>
            {data.map((w) => (
              <tr key={w.steamId}>
                <td><PlayerLink {...w} /></td>
                <td className="number" data-label={t('Bans')}>{w.bans}</td>
                <td className="number" data-label={t('Kicks')}>{w.kicks}</td>
                <td className="number" data-label={t('Warnings')}>{w.warnings}</td>
                <td className="number" data-label={t('Gags and mutes')}>{w.silences}</td>
                <td className="number" data-label={t('Finished reports')}>{w.reports}</td>
                <td className="number" data-label={t('Played')}>{lasting(w.seconds, t('{0}m', 0))}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Panel>
  )
}

function RankList() {
  const { ranks, command, outranks, rankName, path } = useServer()
  const { send } = useCommands()
  const { open } = useFrame()
  const canEdit = !!command('rank.save')
  const isShared = (rank: Rank) => ranks.shared?.ranks.some((r) => r.id === rank.id) ?? false
  const { data: permissions = [] } = useData<Permission[]>(canEdit ? path + '/permissions' : null, 'settings', 'server')
  const edit = (rank?: Rank) => open((close) => <RankForm rank={rank} ranks={ranks.ranks} permissions={permissions} save={(r) => send('rank.save', { newRank: r })} onClose={close} />)
  const erase = (rank: Rank) => open((close) => (
    <Ask title={t('Delete the rank {0}?', rank.name)} action={t('Delete')} danger run={() => send('rank.delete', { rank: rank.id })} onClose={close}>
      <p>{t('That only works when nobody has it any more.')}</p>
    </Ask>
  ))
  return (
    <Panel title={t('Ranks')} action={canEdit && <button onClick={() => edit()}>{t('New rank')}</button>} note={t('A rank can only act on people whose rank has a lower strength.')}>
      <table>
        <thead><tr><th>{t('Rank')}</th><th className="number">{t('Strength')}</th><th>{t('Permissions')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
        <tbody>
          {ranks.ranks.map((r) => (
            <tr key={r.id}>
              <td className="rank"><strong>{r.name}</strong>{isShared(r) && <span className="chip">{t('shared')}</span>}</td>
              <td className="number" data-label={t('Strength')}>{r.immunity}</td>
              <td className="wrap">{r.permissions.includes('*') ? t('Everything') : [r.inherits && t('Everything {0} has', rankName(r.inherits)), ...r.permissions].filter(Boolean).join(', ') || t('None')}</td>
              <td className="actions">
                {canEdit && !isShared(r) && r.id !== 'owner' && outranks(r.id) && <button onClick={() => edit(r)} aria-label={t('Change the rank {0}', r.name)}>{t('Change')}</button>}
                {command('rank.delete') && !isShared(r) && r.id !== 'owner' && r.id !== 'player' && outranks(r.id) && <button className="danger" onClick={() => erase(r)} aria-label={t('Delete the rank {0}', r.name)}>{t('Delete')}</button>}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </Panel>
  )
}

export type Permission = { name: string; help: string | null; pages?: string[] | null }

const about = (p: Permission) => [maybe(p.help), p.pages?.length ? t('It opens these pages of the menu in the game: {0}.', listed(p.pages.map((page) => t(page)))) : ''].filter(Boolean).join(' ')

/** A form for a server's rank, or for a shared one, which also has a place where it counts. */
export function RankForm({ rank, ranks, permissions, places, place, save, onClose }: {
  rank?: Rank
  ranks: Rank[]
  permissions: Permission[]
  places?: [string, string][]
  place?: string
  save: (rank: Rank, where: string) => Promise<Outcome | void>
  onClose: () => void
}) {
  const [where, setWhere] = useState(place ?? places?.[0][0] ?? '')
  const [name, setName] = useState(rank?.name ?? '')
  const [strength, setStrength] = useState(String(rank?.immunity ?? 25))
  const [inherits, setInherits] = useState(rank ? (rank.inherits ?? '') : 'player')
  const [chosen, setChosen] = useState(new Set(rank?.permissions))

  const id = rank?.id ?? name.toLowerCase().replace(/[^a-z0-9]+/g, '_').replace(/^_+|_+$/g, '').slice(0, 20)
  const taken = !rank && ranks.some((r) => r.id === id)
  const isPlayer = rank?.id === 'player'

  /** What it gets from the ranks it builds on, which can't be turned off here. */
  const given = new Set<string>()
  for (let r = ranks.find((r) => r.id === inherits); r; r = ranks.find((x) => x.id === r!.inherits)) r.permissions.forEach((p) => given.add(p))

  // Keep permissions of a gamemode that isn't running now, or saving would quietly drop them.
  const names = new Set(permissions.map((p) => p.name))
  const all = [...permissions, ...[...chosen].filter((p) => !names.has(p)).map((p) => ({ name: p, help: places ? t('None of your servers uses it now.') : t('Not used by the gamemode that is running now.') }))]
  const toggle = (permission: string, on: boolean) => {
    const next = new Set(chosen)
    if (on) next.add(permission)
    else next.delete(permission)
    setChosen(next)
  }

  return (
    <Ask title={rank ? t('Change {0}', rank.name) : t('New rank')} action={t('Save')} wide valid={id !== '' && !taken && (isPlayer || Number(strength) >= 1)} onClose={onClose}
      run={() => save({ id, name: name.trim(), immunity: isPlayer ? 0 : Number(strength), inherits: inherits || null, permissions: [...chosen] }, where)}>
      <div className="columns">
        <Field label={t('Name')} help={taken && t('There is already a rank with that name.')}><input value={name} onChange={(e) => setName(e.target.value)} maxLength={30} required data-first /></Field>
        {!isPlayer && <Field label={t('Strength')} help={t('1 to 99. Higher ranks can act on lower ones.')}><input type="number" min={1} max={99} value={strength} onChange={(e) => setStrength(e.target.value)} required /></Field>}
        {!isPlayer && (
          <Field label={t('Builds on')} help={t("It also gets that rank's permissions.")}>
            <select value={inherits} onChange={(e) => setInherits(e.target.value)}>
              <option value="">{t('Nothing')}</option>
              {ranks.filter((r) => r.id !== id && r.id !== 'owner').map((r) => <option key={r.id} value={r.id}>{r.name}</option>)}
            </select>
          </Field>
        )}
        {places && places.length > 1 && (
          <Field label={t('Where it counts')}>
            <select value={where} onChange={(e) => setWhere(e.target.value)}>{places.map(([id, name]) => <option key={id} value={id}>{name}</option>)}</select>
          </Field>
        )}
      </div>
      <fieldset className="permissions">
        <legend>{t('Permissions')}</legend>
        {all.map((p) => <Check key={p.name} label={<span className="code">{p.name}</span>} help={given.has(p.name) ? <>{about(p)} {t('Comes with the rank it builds on.')}</> : about(p)} checked={chosen.has(p.name) || given.has(p.name)} disabled={given.has(p.name)} onChange={(on) => toggle(p.name, on)} />)}
      </fieldset>
    </Ask>
  )
}
