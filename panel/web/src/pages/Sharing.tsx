import { useEffect, useState } from 'react'
import { post, remove, type Actor, type Rank, type Status } from '../api'
import { lengths, SteamIdField } from '../commands'
import { useAct, useFrame } from '../frame'
import { fullDate, isSteamId, when } from '../format'
import { useData } from '../live'
import { count, listed, t } from '../texts'
import { Ask, Check, Choices, Empty, Field, Loading, Panel } from '../ui'
import { useNow } from '../useNow'
import { RankForm, type Permission } from './Staff'

type Kinds = { bans: boolean; gags: boolean; mutes: boolean }
type Kind = keyof Kinds
/** A group that isn't saved yet has a made-up ID that starts with "new". */
type Group = { id: string; name: string; shares: Kinds; servers: string[] }
type SharingServer = { id: string; name: string; status: Status; gives: boolean; canShare: boolean | null; waiting: number; hasStaff: boolean; ranks: number }
type SharedRank = { rank: Rank; where: string }
type Sharing = { all: Kinds; computers: boolean; groups: Group[]; ranks: SharedRank[]; permissions: Permission[]; servers: SharingServer[] }
type Effect = { server: string; kind: Kind; gets: number; gives: number; changes: number; loses: number }

const kinds: Kind[] = ['bans', 'gags', 'mutes']
const kindNames: Record<Kind, string> = { bans: t('Bans'), gags: t('Gags'), mutes: t('Voice mutes') }
const amounts: Record<Kind, (n: number) => string> = {
  bans: (n) => count(n, '1 ban', '{0} bans'), gags: (n) => count(n, '1 gag', '{0} gags'), mutes: (n) => count(n, '1 voice mute', '{0} voice mutes'),
}
const nothing: Kinds = { bans: false, gags: false, mutes: false }
const everywhere = 'all'

/** What servers have in common. Panel owners choose it. Staff whose shared rank lets them give ranks only see the list of staff. */
export function SharingPage({ isOwner }: { isOwner: boolean }) {
  return (
    <>
      {isOwner && <Setup />}
      <StaffList />
    </>
  )
}

function Setup() {
  const { data, error, reload } = useData<Sharing>('/sharing', 'shared', 'servers', 'others', 'server', 'ranks')
  if (!data) return <Panel title={t('What servers share')}><Loading error={error} /></Panel>
  return (
    <>
      <Groups key={JSON.stringify([data.all, data.computers, data.groups, data.servers.map((s) => [s.id, s.gives])])} data={data} reload={reload} />
      <SharedRanks data={data} reload={reload} />
    </>
  )
}

type Draft = { all: Kinds; computers: boolean; groups: Group[]; onlyReceive: string[] }

/** Where a server's bans, gags or mutes count, or null for only there. */
const poolOf = (draft: Draft, server: string, kind: Kind) => (draft.all[kind] ? everywhere : (draft.groups.find((g) => g.shares[kind] && g.servers.includes(server))?.id ?? null))

function Groups({ data, reload }: { data: Sharing; reload: () => void }) {
  const { open } = useFrame()
  const saved: Draft = { all: data.all, computers: data.computers, groups: data.groups, onlyReceive: data.servers.filter((s) => !s.gives).map((s) => s.id) }
  const [draft, setDraft] = useState(saved)
  const [next, setNext] = useState(1)
  const isChanged = JSON.stringify(draft) !== JSON.stringify(saved)
  const setGroup = (id: string, change: Partial<Group>) => setDraft((d) => ({ ...d, groups: d.groups.map((g) => (g.id === id ? { ...g, ...change } : g)) }))
  const move = (server: string, to: string) => setDraft((d) => ({
    ...d,
    groups: d.groups.map((g) => ({ ...g, servers: g.id === to ? data.servers.map((s) => s.id).filter((s) => s === server || g.servers.includes(s)) : g.servers.filter((s) => s !== server) })),
  }))
  const name = (group?: Group) => open((close) => (
    <NameForm group={group} taken={[t('All servers'), ...draft.groups.filter((g) => g !== group).map((g) => g.name)]} onClose={close} use={(name) => {
      if (group) return setGroup(group.id, { name })
      setNext(next + 1)
      setDraft((d) => ({ ...d, groups: [...d.groups, { id: `new${next}`, name, shares: nothing, servers: [] }] }))
    }} />
  ))
  const save = () => open((close) => <SaveForm saved={saved} draft={draft} servers={data.servers} onDone={reload} onClose={close} />)
  const sharesBans = data.servers.some((s) => poolOf(draft, s.id, 'bans'))
  const sharesSomething = (id: string) => kinds.some((k) => poolOf(saved, id, k))

  return (
    <Panel title={t('What servers share')} action={<button onClick={() => name()}>{t('New group')}</button>}
      note={t('A ban, gag or voice mute that is shared counts on all of these servers, whichever one it was given on. Warnings, notes and jail stay on their own server.')}>
      <table className="sharing">
        <thead><tr><th>{t('Where')}</th>{kinds.map((k) => <th key={k}>{kindNames[k]}</th>)}<th><span className="hidden">{t('Actions')}</span></th></tr></thead>
        <tbody>
          <tr>
            <td><strong>{t('All servers')}</strong></td>
            {kinds.map((k) => <td key={k}><Check label={<span className="only-small">{kindNames[k]}</span>} name={t('Share between all servers: {0}', kindNames[k])} checked={draft.all[k]} onChange={(on) => setDraft({ ...draft, all: { ...draft.all, [k]: on } })} /></td>)}
            <td />
          </tr>
          {draft.groups.map((g) => (
            <tr key={g.id}>
              <td><strong>{g.name}</strong><small>{g.servers.length === 0 ? t('No servers yet') : data.servers.filter((s) => g.servers.includes(s.id)).map((s) => s.name).join(', ')}</small></td>
              {kinds.map((k) => (
                <td key={k}>
                  <Check label={<span className="only-small">{kindNames[k]}</span>} name={t('Share in {0}: {1}', g.name, kindNames[k])} help={draft.all[k] && t('All servers share these')} checked={draft.all[k] || g.shares[k]} disabled={draft.all[k]} onChange={(on) => setGroup(g.id, { shares: { ...g.shares, [k]: on } })} />
                </td>
              ))}
              <td className="actions">
                <button onClick={() => name(g)} aria-label={t('Rename {0}', g.name)}>{t('Rename')}</button>
                <button onClick={() => setDraft({ ...draft, groups: draft.groups.filter((x) => x !== g) })} aria-label={t('Remove the group {0}', g.name)}>{t('Remove')}</button>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      <table className="more">
        <thead><tr><th>{t('Server')}</th>{draft.groups.length > 0 && <th>{t('Group')}</th>}<th>{t('Punishments given here')}</th><th>{t('State')}</th></tr></thead>
        <tbody>
          {data.servers.map((s) => (
            <tr key={s.id}>
              <td><strong>{s.name}</strong></td>
              {draft.groups.length > 0 && (
                <td data-label={t('Group')}>
                  <select aria-label={t('Group of {0}', s.name)} value={draft.groups.find((g) => g.servers.includes(s.id))?.id ?? ''} onChange={(e) => move(s.id, e.target.value)}>
                    <option value="">{t('None')}</option>
                    {draft.groups.map((g) => <option key={g.id} value={g.id}>{g.name}</option>)}
                  </select>
                </td>
              )}
              <td>
                <Check label={t('Count on the others')} name={t('Punishments given on {0} count on the others', s.name)} help={draft.onlyReceive.includes(s.id) && t('It only gets shared punishments, and can’t change them.')} checked={!draft.onlyReceive.includes(s.id)}
                  onChange={(on) => setDraft({ ...draft, onlyReceive: data.servers.map((x) => x.id).filter((x) => (x === s.id ? !on : draft.onlyReceive.includes(x))) })} />
              </td>
              <td data-label={t('State')} className="wrap">{stateOf(s, sharesSomething(s.id))}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <p className="note more">{t('Leave “Count on the others” on for servers you control. Whoever controls a rented server can write anything into its lists.')}</p>
      {sharesBans && (
        <Check label={t('Recognise computers on all of these servers')} checked={draft.computers} onChange={(computers) => setDraft({ ...draft, computers })}
          help={t('When someone is banned on one server, the others that share its bans notice them too if they come back with another account on the same computer. Each server’s settings say what happens then.')} />
      )}
      {isChanged && (
        <div className="row more">
          <button className="primary" onClick={save}>{t('Save changes…')}</button>
          <button onClick={() => setDraft(saved)}>{t('Undo')}</button>
        </div>
      )}
    </Panel>
  )
}

function stateOf(server: SharingServer, shares: boolean) {
  if (server.canShare === false) return <span className="chip warn">{t('Its addon has to be updated first')}</span>
  if (server.canShare === null) return t('The panel hasn’t heard from it yet')
  if (server.waiting > 0) return server.status === 'online' ? count(server.waiting, 'Still gets 1 change', 'Still gets {0} changes') : count(server.waiting, 'Still gets 1 change when it is back', 'Still gets {0} changes when it is back')
  if (!server.hasStaff) return server.status === 'online' ? t('Still gets the newest shared ranks') : t('Still gets the newest shared ranks when it is back')
  return shares ? t('Up to date') : t('Keeps its punishments to itself')
}

function NameForm({ group, taken, use, onClose }: { group?: Group; taken: string[]; use: (name: string) => void; onClose: () => void }) {
  const [name, setName] = useState(group?.name ?? '')
  const isTaken = taken.some((t) => t.toLowerCase() === name.trim().toLowerCase())
  return (
    <Ask title={group ? t('Rename {0}', group.name) : t('New group')} action={group ? t('Rename') : t('Add')} valid={name.trim() !== '' && !isTaken} run={async () => use(name.trim())} onClose={onClose}>
      <Field label={t('Name')} help={isTaken ? t('There is already a group with that name.') : t('For servers that share more with each other than with the rest, such as “Sandbox”.')}><input value={name} onChange={(e) => setName(e.target.value)} maxLength={40} required data-first /></Field>
    </Ask>
  )
}

/** Says what will happen on each server before anything does. */
function SaveForm({ saved, draft, servers, onDone, onClose }: { saved: Draft; draft: Draft; servers: SharingServer[]; onDone: () => void; onClose: () => void }) {
  const [isCleaning, setCleaning] = useState(false)
  const body = (cleaning: boolean) => ({ ...draft, groups: draft.groups.map((g) => ({ ...g, id: g.id.startsWith('new') ? null : g.id })), isCleaning: cleaning })
  const [effects, setEffects] = useState<{ with: boolean; list: Effect[] } | null>(null)
  const [problem, setProblem] = useState<string | null>(null)
  const request = JSON.stringify(body(isCleaning))
  useEffect(() => {
    let current = true
    post<Effect[]>('/sharing/preview', JSON.parse(request)).then((list) => current && setEffects({ with: isCleaning, list }), (e: Error) => current && setProblem(e.message))
    return () => {
      current = false
    }
  }, [request, isCleaning])

  const isLeaving = servers.some((s) => kinds.some((k) => {
    const was = poolOf(saved, s.id, k)
    return was !== null && was !== poolOf(draft, s.id, k)
  }))
  const silent = servers.filter((s) => s.canShare !== true && kinds.some((k) => poolOf(draft, s.id, k)))
  const sentences = (server: string) => {
    const mine = effects!.list.filter((e) => e.server === server)
    const sum = (field: 'gets' | 'gives' | 'changes' | 'loses') => listed(mine.filter((e) => e[field] > 0).map((e) => amounts[e.kind](e[field])))
    const [gets, gives, changes, loses] = [sum('gets'), sum('gives'), sum('changes'), sum('loses')]
    return [
      gets && t('gets {0}', gets),
      gives && t('gives {0}', gives),
      changes && t('takes over {0} that another server has for longer', changes),
      loses && t('loses {0}', loses),
    ].filter(Boolean)
  }
  const lines = effects ? servers.map((s) => ({ name: s.name, id: s.id, what: sentences(s.id) })).filter((l) => l.what.length > 0) : []

  return (
    <Ask title={t('Save what servers share?')} action={t('Save')} wide valid={!problem && effects?.with === isCleaning} onClose={onClose} run={async () => {
      await post('/sharing', body(isCleaning))
      onDone()
      return t('Saved. The servers get the changes now.')
    }}>
      {problem ? <p className="error" role="alert">{problem}</p> : !effects ? <p>{t('One moment…')}</p> : lines.length === 0 ? <p>{t('No bans, gags or voice mutes change right now.')}</p> : (
        <ul className="plain" aria-live="polite">{lines.map((l) => <li key={l.id}><strong>{l.name}</strong> {l.what.join(', ')}.</li>)}</ul>
      )}
      {silent.length > 0 && <p className="note">{t('Not counted: {0}.', silent.map((s) => s.name).join(', '))} {silent.some((s) => s.canShare === false) ? t('An addon that is too old can’t share anything until you update it.') : t('The panel hasn’t heard from there yet.')}</p>}
      {isLeaving && <Check label={t('Remove what servers got from others')} help={t('Otherwise they keep those bans, gags and voice mutes, and can change them on their own.')} checked={isCleaning} onChange={setCleaning} />}
    </Ask>
  )
}

function SharedRanks({ data, reload }: { data: Sharing; reload: () => void }) {
  const { open } = useFrame()
  const places: [string, string][] = [[everywhere, t('All servers')], ...data.groups.map((g) => [g.id, g.name] as [string, string])]
  const placeName = (id: string) => places.find(([p]) => p === id)?.[1] ?? id
  const player: Rank = { id: 'player', name: t('Player'), immunity: 0, permissions: [] }
  const ranks = data.ranks.map((r) => r.rank)
  const nameOf = (id: string) => [player, ...ranks].find((r) => r.id === id)?.name ?? id
  const edit = (old?: SharedRank) => open((close) => (
    <RankForm rank={old?.rank} ranks={[...ranks, player]} permissions={data.permissions} places={places} place={old?.where} onClose={close} save={async (rank, where) => {
      await post('/sharing/ranks', { rank, where })
      reload()
    }} />
  ))
  const erase = (rank: Rank) => open((close) => (
    <Ask title={t('Delete the shared rank {0}?', rank.name)} action={t('Delete')} danger onClose={close} run={async () => {
      await remove('/sharing/ranks/' + rank.id)
      reload()
    }}>
      <p>{t('A server that has its own rank with the ID {0} uses that again.', <span className="code">{rank.id}</span>)}</p>
    </Ask>
  ))
  const sources = data.servers.filter((s) => s.ranks > 0)
  return (
    <Panel title={t('Shared ranks')} note={t('These are the same on every server where they count, and can only be changed here. A server’s own rank with the same ID is replaced for as long as it is shared. Owner is always there.')}
      action={<>
        {sources.length > 0 && <button onClick={() => open((close) => <CopyForm servers={sources} places={places} onDone={reload} onClose={close} />)}>{t('Copy from a server')}</button>}
        <button onClick={() => edit()}>{t('New rank')}</button>
      </>}>
      {data.ranks.length === 0 ? <Empty>{t('No shared ranks yet. Copying the ranks of one of your servers is a good start.')}</Empty> : (
        <table>
          <thead><tr><th>{t('Rank')}</th><th>{t('Where')}</th><th className="number">{t('Strength')}</th><th>{t('Permissions')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
          <tbody>
            {data.ranks.map((r) => (
              <tr key={r.rank.id}>
                <td className="rank"><strong>{r.rank.name}</strong></td>
                <td data-label={t('Where')}>{placeName(r.where)}</td>
                <td className="number" data-label={t('Strength')}>{r.rank.immunity}</td>
                <td className="wrap">{r.rank.permissions.includes('*') ? t('Everything') : [r.rank.inherits && t('Everything {0} has', nameOf(r.rank.inherits)), ...r.rank.permissions].filter(Boolean).join(', ') || t('None')}</td>
                <td className="actions">
                  <button onClick={() => edit(r)} aria-label={t('Change the shared rank {0}', r.rank.name)}>{t('Change')}</button>
                  <button className="danger" onClick={() => erase(r.rank)} aria-label={t('Delete the shared rank {0}', r.rank.name)}>{t('Delete')}</button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Panel>
  )
}

function CopyForm({ servers, places, onDone, onClose }: { servers: SharingServer[]; places: [string, string][]; onDone: () => void; onClose: () => void }) {
  const [server, setServer] = useState(servers[0].id)
  const [where, setWhere] = useState(everywhere)
  return (
    <Ask title={t('Copy ranks from a server')} action={t('Copy')} onClose={onClose} run={async () => {
      await post('/sharing/ranks/copy', { server, where })
      onDone()
    }}>
      <p>{t('Its ranks become shared ranks. Who has them stays as it is.')}</p>
      <Field label={t('Server')}><select value={server} onChange={(e) => setServer(e.target.value)}>{servers.map((s) => <option key={s.id} value={s.id}>{s.name} ({count(s.ranks, '1 rank', '{0} ranks')})</option>)}</select></Field>
      {places.length > 1 && <Field label={t('Where they count')}><select value={where} onChange={(e) => setWhere(e.target.value)}>{places.map(([id, name]) => <option key={id} value={id}>{name}</option>)}</select></Field>}
    </Ask>
  )
}

type Place = { id: string; name: string; ranks: { id: string; name: string }[] }
type SharedStaff = { steamId: string; name: string; rank: string; rankName: string; where: string; whereName: string; until: number; by?: Actor | null; at: number; canChange: boolean }

function StaffList() {
  const { open } = useFrame()
  const { act, busy } = useAct()
  const now = useNow()
  const { data, error, reload } = useData<{ places: Place[]; staff: SharedStaff[] }>('/sharing/staff', 'shared')
  const edit = (person?: SharedStaff) => open((close) => <StaffForm person={person} places={data!.places} onDone={reload} onClose={close} />)
  const take = (person: SharedStaff) => void act(async () => {
    await remove(`/sharing/staff/${person.where}/${person.steamId}`)
    reload()
  }, t('{0} doesn’t have the shared rank {1} any more.', person.name, person.rankName))
  return (
    <Panel title={t('Shared staff')} note={t('People with a rank on several servers. If they also have a rank on one of them, the stronger one counts there.')} action={data && data.places.length > 0 && <button onClick={() => edit()}>{t('Add staff')}</button>}>
      {!data ? <Loading error={error} /> : data.staff.length === 0 ? <Empty>{t('Nobody has a shared rank yet.')}</Empty> : (
        <table>
          <thead><tr><th>{t('Name')}</th><th>{t('Rank')}</th><th>{t('Where')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
          <tbody>
            {data.staff.map((s) => (
              <tr key={s.where + s.steamId}>
                <td><strong>{s.name}</strong><small className="code">{s.steamId}</small></td>
                <td>{s.rankName}{s.until > 0 && <small title={fullDate(s.until)}>{t('ends {0}', when(s.until, now))}</small>}</td>
                <td data-label={t('Where')}>{s.whereName}</td>
                <td className="actions">
                  {s.canChange && <button onClick={() => edit(s)} aria-label={t("Change {0}'s shared rank", s.name)}>{t('Change')}</button>}
                  {s.canChange && <button disabled={busy} onClick={() => take(s)} aria-label={t("Take {0}'s shared rank away", s.name)}>{t('Remove')}</button>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Panel>
  )
}

function StaffForm({ person, places, onDone, onClose }: { person?: SharedStaff; places: Place[]; onDone: () => void; onClose: () => void }) {
  const [steamId, setSteamId] = useState('')
  const [name, setName] = useState('')
  const [where, setWhere] = useState(person?.where ?? places[0].id)
  const ranks = places.find((p) => p.id === where)?.ranks ?? []
  const [chosen, setChosen] = useState(person?.rank ?? '')
  const [minutes, setMinutes] = useState(0)
  // Never start with Owner, unless there is nothing else.
  const rank = ranks.some((r) => r.id === chosen) ? chosen : (ranks.findLast((r) => r.id !== 'owner') ?? ranks[0])?.id ?? ''
  return (
    <Ask title={person ? t('Change {0}', person.name) : t('Add shared staff')} action={t('Save')} valid={rank !== '' && (!!person || isSteamId(steamId.trim()))} onClose={onClose} run={async () => {
      await post('/sharing/staff', { steamId: person?.steamId ?? steamId.trim(), name: person?.name ?? name, rank, where, minutes })
      onDone()
    }}>
      {!person && (
        <>
          <SteamIdField value={steamId} onChange={setSteamId} />
          <Field label={t('Name')} optional><input value={name} onChange={(e) => setName(e.target.value)} maxLength={64} /></Field>
        </>
      )}
      {!person && places.length > 1 && <Field label={t('Where it counts')}><select value={where} onChange={(e) => setWhere(e.target.value)}>{places.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}</select></Field>}
      <Field label={t('Rank')}><select value={rank} onChange={(e) => setChosen(e.target.value)}>{ranks.map((r) => <option key={r.id} value={r.id}>{r.name}</option>)}</select></Field>
      <Choices legend={t('For how long')} options={lengths} value={minutes} onChange={setMinutes} />
    </Ask>
  )
}
