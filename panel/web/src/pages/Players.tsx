import { useState } from 'react'
import { post, type Elsewhere, type HistoryRecord, type KnownPlayer, type Player, type PlayerDetails, type Punishment, type SteamAccount, type Visit } from '../api'
import { isDangerous, playerCommands, useCommands, useServer } from '../commands'
import { actorName, ago, dateOnly, fullDate, lasting, thePanel, when } from '../format'
import { useAct } from '../frame'
import { useData } from '../live'
import { count, t } from '../texts'
import { Empty, Loading, Panel } from '../ui'
import { useNow } from '../useNow'
import { usePages } from '../usePages'

export function PlayerLink({ steamId, name }: { steamId: string; name: string }) {
  const { server } = useServer()
  return <a className="player" href={`#/${server.id}/players/${steamId}`}><strong>{name}</strong><small className="code">{steamId}</small></a>
}

// The server and the panel send these words.
const flagNames: Record<string, string> = {
  gagged: t('gagged'), muted: t('muted'), jailed: t('jailed'), frozen: t('frozen'), god: t('god mode'), unseen: t('vanished'),
  'possible ban evader': t('possible ban evader'), 'new account': t('new account'), 'VAC ban': t('VAC ban'), 'trade ban': t('trade ban'),
}
const alarming = ['possible ban evader', 'new account', 'VAC ban', 'trade ban']

const Flags = ({ flags }: { flags: string[] }) => flags.map((f) => <span key={f} className={alarming.includes(f) ? 'chip warn' : 'chip'}>{flagNames[f] ?? f}</span>)

/** Who is on the server, with the buttons people need most. */
export function OnlineTable() {
  const { server, rankName, mayAct, command } = useServer()
  const { ask } = useCommands()
  const now = useNow()
  if (server.status !== 'online') return <Empty>{server.status === 'unprotected' || server.status === 'outdated' ? t('Players appear here when the addon and the panel work together.') : t('Players appear here when the server is online.')}</Empty>
  if (server.players.length === 0) return <Empty>{t('Nobody is playing right now.')}</Empty>
  return (
    <table>
      <thead><tr><th>{t('Name')}</th><th>{t('Rank')}</th><th className="number">{t('Playing for')}</th><th className="number">{t('Ping')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
      <tbody>
        {server.players.map((p) => (
          <tr key={p.steamId}>
            <td><PlayerLink {...p} /></td>
            <td>{rankName(p.rank)} <Flags flags={p.flags} />{p.warnings > 0 && <span className="chip warn">{count(p.warnings, '1 warning', '{0} warnings')}</span>}</td>
            <td className="number" data-label={t('Playing for')}>{lasting(now - p.joinedAt, t('just joined'))}</td>
            <td className="number" data-label={t('Ping')}>{t('{0} ms', p.ping)}</td>
            <td className="actions">
              {mayAct(p.steamId, p.rank) && ['warn', 'kick', 'ban'].map(command).map((c) => c && (
                <button key={c.type} className={isDangerous(c.type) ? 'danger' : undefined} onClick={() => ask(c.type, p)} aria-label={`${c.title} ${p.name}`}>{c.title}</button>
              ))}
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  )
}

export function PlayersPage() {
  const { path } = useServer()
  const now = useNow()
  const [search, setSearch] = useState('')
  const { data, error } = useData<KnownPlayer[]>(`${path}/players?search=${encodeURIComponent(search.trim())}`, 'activity')
  const [last, setLast] = useState<KnownPlayer[]>()
  if (data && data !== last) setLast(data)
  const shown = data ?? last // Keeps the old list while a new search loads.
  return (
    <>
      <Panel title={t('Playing now')}><OnlineTable /></Panel>
      <Panel title={t('Everyone who has played')}>
        <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder={t('Search names, or paste a Steam ID')} aria-label={t('Search players')} />
        {!shown ? <Loading error={error} /> : shown.length === 0 ? <Empty>{search ? t('Nobody matches that.') : t('Players appear here after their first visit.')}</Empty> : (
          <table>
            <thead><tr><th>{t('Name')}</th><th>{t('Last here')}</th><th className="number">{t('Played')}</th><th className="number">{t('Visits')}</th></tr></thead>
            <tbody>
              {shown.map((p) => (
                <tr key={p.steamId}>
                  <td><PlayerLink {...p} /></td>
                  <td data-label={t('Last here')}><span title={fullDate(p.lastSeen)}>{ago(p.lastSeen, now)}</span></td>
                  <td className="number" data-label={t('Played')}>{lasting(p.seconds, t('{0}m', 0))}</td>
                  <td className="number" data-label={t('Visits')}>{p.visits}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Panel>
    </>
  )
}

/** What Steam says about someone, in a few words each. */
function accountFacts(account: SteamAccount, now: number) {
  const days = Math.max(0, Math.floor((now - (account.madeAt ?? 0)) / 86400))
  return [
    account.madeAt ? (days < 365 ? count(days, 'made on {1}, 1 day ago', 'made on {1}, {0} days ago', dateOnly(account.madeAt)) : t('made on {0}', dateOnly(account.madeAt))) : account.isPrivate ? t('age hidden by a private profile') : t('age unknown'),
    account.isVacBanned && t('has a VAC ban'),
    account.tradeBan && (account.tradeBan === 'Banned' ? t('banned from trading') : t('was banned from trading before')),
    account.isLimited && t('spent less than $5 at Steam'),
  ].filter(Boolean)
}

function Accounts({ player }: { player: PlayerDetails }) {
  const now = useNow()
  if (!player.others) return null
  const here = player.others
  const elsewhere = (player.othersElsewhere ?? []).filter((o) => !here.some((h) => h.steamId === o.steamId))
  return (
    <Panel title={t('Accounts')} note={player.account ? <>{t('Steam account: {0}. Looked up {1}.', accountFacts(player.account, now).join(' · '), ago(player.account.checkedAt, now))}</> : t('The Steam account is looked up when they join.')}>
      {here.length + elsewhere.length === 0 ? <Empty>{t('No other accounts were seen on the same computer.')}</Empty> : (
        <table>
          <thead><tr><th>{t('On the same computer')}</th><th>{t('Last there')}</th></tr></thead>
          <tbody>
            {here.map((o) => (
              <tr key={o.steamId}>
                <td><PlayerLink {...o} /></td>
                <td data-label={t('Last there')}><span title={fullDate(o.lastSeen)}>{ago(o.lastSeen, now)}</span>{o.isBanned && <span className="chip warn">{t('banned')}</span>}</td>
              </tr>
            ))}
            {elsewhere.map((o) => (
              <tr key={o.server + o.steamId}>
                <td><a href={`#/${o.server}/players/${o.steamId}`}>{o.name}</a><small>{t('on {0}', o.serverName)}</small></td>
                <td data-label={t('Last there')}><span title={fullDate(o.lastSeen)}>{ago(o.lastSeen, now)}</span>{o.isBanned && <span className="chip warn">{t('banned')}</span>}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Panel>
  )
}

const endings: Record<string, string> = {
  kicked: t('Kicked'),
  banned: t('Banned'),
  stopped: t('The server stopped'),
  'ban.refused': t('Refused, because they are banned'),
  'whitelist.refused': t('Refused, because they are not on the whitelist'),
  'evader.refused': t('Refused, as a possible ban evader'),
  'join.refused': t('Refused by a module'),
}

function Visits({ steamId, isOnline }: { steamId: string; isOnline: boolean }) {
  const { server, path } = useServer()
  const now = useNow()
  const { rows, error, busy, showOlder } = usePages<Visit>(`${path}/players/${steamId}/visits?`, 25, 'activity')
  const stayed = (v: Visit) => {
    if (v.ending?.endsWith('.refused')) return '–'
    if (v.leftAt === null) return isOnline ? lasting(now - v.joinedAt) : '–'
    const time = lasting(v.leftAt - v.joinedAt)
    return v.ending === 'stopped' ? t('at least {0}', time) : time
  }
  const ending = (v: Visit) => (v.leftAt === null ? (isOnline ? t('Still here') : server.status === 'offline' ? endings.stopped : t('Not known yet')) : v.ending ? (endings[v.ending] ?? v.ending) : t('Left, or lost the connection'))
  return (
    <Panel title={t('Connections')}>
      {!rows ? <Loading error={error} /> : rows.length === 0 ? <Empty>{t("They haven't been here since this panel started keeping track.")}</Empty> : (
        <table>
          <thead><tr><th>{t('Joined')}</th><th>{t('Stayed')}</th><th>{t('How it ended')}</th><th>{t('Computer')}</th></tr></thead>
          <tbody>
            {rows.map((v) => (
              <tr key={v.id}>
                <td>{fullDate(v.joinedAt)}<small>{t('{0}, as {1}', ago(v.joinedAt, now), v.name)}</small></td>
                <td data-label={t('Stayed')}>{stayed(v)}</td>
                <td data-label={t('How it ended')}>{ending(v)}</td>
                <td data-label={t('Computer')}>
                  {v.computer ? <span className="code">{v.computer}</span> : '–'}
                  {v.owner && <small>{t('Game borrowed from {0}', <a href={`#/${server.id}/players/${v.owner}`} className="code">{v.owner}</a>)}</small>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {showOlder && <button className="more" disabled={busy} onClick={showOlder}>{t('Show older')}</button>}
    </Panel>
  )
}

const recordNames: Record<string, string> = { ban: t('Ban'), gag: t('Gag'), mute: t('Mute'), jail: t('Jail'), warn: t('Warning'), kick: t('Kick'), note: t('Note'), 'ban.edit': t('Ban changed') }

/** What someone did on the other servers that this person can open. There is nothing to show for most people. */
function OnOtherServers({ steamId }: { steamId: string }) {
  const { path } = useServer()
  const now = useNow()
  const { data } = useData<Elsewhere[]>(`${path}/players/${steamId}/elsewhere`, 'others', 'shared', 'bans', 'gags', 'mutes')
  if (!data || data.length === 0) return null
  const active = (s: Elsewhere) => ([[t('Banned'), s.ban], [t('Gagged'), s.gag], [t('Muted'), s.mute]] as const).filter(([, p]) => p && (p.until === 0 || p.until > now))
  return (
    <Panel title={t('On your other servers')}>
      <table>
        <thead><tr><th>{t('Server')}</th><th>{t('Right now')}</th><th>{t('Latest records')}</th></tr></thead>
        <tbody>
          {data.map((s) => (
            <tr key={s.id}>
              <td>
                <a className="player" href={`#/${s.id}/players/${steamId}`}><strong>{s.name}</strong></a>
                <small>{[s.rank, s.lastSeen && t('last there {0}', ago(s.lastSeen, now))].filter(Boolean).join(' · ') || t('Never played there')}</small>
              </td>
              <td className="wrap">
                {active(s).map(([title, p]) => <div key={title}><strong>{title}</strong> {p!.until ? t('until {0}', fullDate(p!.until)) : t('permanently')}: {p!.reason}</div>)}
                {s.warnings > 0 && <span className="chip warn first">{count(s.warnings, '1 warning', '{0} warnings')}</span>}
                {active(s).length === 0 && s.warnings === 0 && t('Nothing')}
              </td>
              <td className="wrap">
                {s.records.map((r) => <div key={r.number}>{recordNames[r.type] ?? r.type}{r.reason && `: ${r.reason}`} <span className="note" title={fullDate(r.at)}>{ago(r.at, now)}</span></div>)}
                {s.count > s.records.length && <small>{t('and {0} more', s.count - s.records.length)}</small>}
                {s.count === 0 && t('None')}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </Panel>
  )
}

export function PlayerPage({ steamId }: { steamId: string }) {
  const { server, session, path, rankName, mayAct, command } = useServer()
  const { ask, now: send, busy } = useCommands()
  const now = useNow()
  const { act, busy: isBusy } = useAct()
  const { data: player, error, reload } = useData<PlayerDetails>(`${path}/players/${steamId}`, 'bans', 'gags', 'mutes', 'jails', 'ranks', 'history', 'settings', 'activity', 'shared')
  if (!player) return <Loading error={error} />

  const online = server.players.find((p: Player) => p.steamId === steamId)
  const target = { steamId, name: player.name }
  // What this server got from others and may not change.
  const locked = [...(player.ban?.locked ? ['ban.edit', 'unban'] : []), ...(player.gag?.locked ? ['ungag'] : []), ...(player.mute?.locked ? ['unmute'] : [])]
  const buttons = !mayAct(steamId, player.rank) ? [] : playerCommands(server.commands.filter((c) => !locked.includes(c.type)), { online: !!online, gagged: !!player.gag, muted: !!player.mute, jailed: !!player.jail, banned: !!player.ban, frozen: !!online?.flags.includes('frozen'), god: !!online?.flags.includes('god') })
  // Everyone may take back their own warnings and notes. Other people's take the right to unban.
  const mayRemove = (r: HistoryRecord) => (r.type === 'warn' || r.type === 'note') && command('record.remove') && (command('unban') || (session.steamId !== null && r.by?.steamId === session.steamId))
  const exclude = (isExcluded: boolean) => void act(async () => {
    await post(`${path}/players/${steamId}/playtime`, { isExcluded })
    reload()
  }, isExcluded ? t('{0} gets no ranks for playing any more.', player.name) : t('{0} can get ranks for playing again.', player.name))
  const facts = [
    online ? t('Playing for {0}', lasting(now - online.joinedAt)) : player.known ? t('Last here {0}', ago(player.known.lastSeen, now)) : t('Never played here'),
    player.known && count(player.known.visits, '{1} in 1 visit', '{1} in {0} visits', lasting(player.known.seconds, t('{0}m', 0))),
    player.known && t('first seen {0}', fullDate(player.known.firstSeen)),
  ].filter(Boolean)
  const active: [string, Punishment | null][] = [[t('Banned'), player.ban], [t('Gagged'), player.gag], [t('Muted'), player.mute], [t('In jail'), player.jail]]

  return (
    <>
      <section className="card">
        <div className="title">
          <div>
            <h1>{player.name}</h1>
            <p className="note"><span className="code">{steamId}</span> · <a href={`https://steamcommunity.com/profiles/${steamId}`} target="_blank" rel="noreferrer">{t('Steam profile')}</a></p>
          </div>
          <span>{rankName(player.rank)}{player.earned === player.rank && <small>{t('for playing')}</small>}</span>
        </div>
        <p className="note">{facts.join(' · ')} {online && <Flags flags={online.flags} />}{player.allowed && <span className="chip">{t('on the whitelist')}</span>}</p>
        {server.canReadLog && <p className="note"><a href={`#/${server.id}/activity/${steamId}`}>{t('What they said, did and built')}</a></p>}
        {(player.earned || player.isExcluded) && (
          <p className="note">
            {player.isExcluded ? t('Gets no ranks for playing.') : t('Has the rank {0} for playing.', rankName(player.earned!))}{' '}
            {command('rank.set') && mayAct(steamId, player.rank) && <button disabled={isBusy} onClick={() => exclude(!player.isExcluded)}>{player.isExcluded ? t('Allow again') : t('Take it away')}</button>}
          </p>
        )}
        {active.map(([title, p]) => p && (
          <p key={title} className="notice"><strong>{title}</strong>{p.number > 0 && ` (#${p.number})`} {p.until ? t('until {0}', fullDate(p.until)) : t('permanently')} {p.from === thePanel ? t('by {0} in the panel', actorName(p.by)) : p.from ? t('by {0} on {1}', actorName(p.by), p.from) : t('by {0}', actorName(p.by))}: {p.reason}</p>
        ))}
        {buttons.length > 0 && (
          <div className="row wrap-row">
            {buttons.map((c) => <button key={c.type} disabled={busy} title={c.help ?? undefined} className={isDangerous(c.type) ? 'danger' : undefined} onClick={() => ask(c.type, target)}>{c.title}</button>)}
          </div>
        )}
      </section>
      <Accounts player={player} />
      <Panel title={t('History')}>
        {player.records.length === 0 ? <Empty>{t('No warnings, bans or notes.')}</Empty> : (
          <table>
            <thead><tr><th>{t('What')}</th><th>{t('Text')}</th><th>{t('By')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
            <tbody>
              {player.records.map((r) => (
                <tr key={r.number}>
                  <td><strong>{recordNames[r.type] ?? r.type}</strong><small>#{r.number}</small></td>
                  <td className="wrap">{r.reason}{r.until > 0 && <small>{r.until > now ? t('ends {0}', when(r.until, now)) : t('ended {0}', when(r.until, now))}</small>}</td>
                  <td data-label={t('By')}>{actorName(r.by)} <small title={fullDate(r.at)}>{ago(r.at, now)}</small></td>
                  <td className="actions">
                    {mayRemove(r) && <button disabled={busy} onClick={() => void send('record.remove', { number: r.number })} aria-label={t('Remove record {0}', '#' + r.number)}>{t('Remove')}</button>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Panel>
      <OnOtherServers steamId={steamId} />
      <Visits key={steamId} steamId={steamId} isOnline={!!online} />
    </>
  )
}
