import { createContext, useContext, useState } from 'react'
import { post, type Command, type Outcome, type Rank, type Ranks, type Server, type SignedIn } from './api'
import { useAct, useFrame } from './frame'
import { duration, isSteamId } from './format'
import { count, t } from './texts'
import { Ask, Choices, Field } from './ui'

export type Target = { steamId: string; name: string }

type Current = { server: Server; ranks: Ranks; session: SignedIn }
export const ServerContext = createContext<Current | null>(null)

/** The server this page is about, and what the signed-in person can do there. */
export function useServer() {
  const { server, ranks, session } = useContext(ServerContext)!
  // The strongest one counts, whether it is this server's own or shared.
  const strength = (id: string) => ranks.ranks.find((r) => r.id === id)?.immunity ?? 0
  const rankOf = (steamId: string) => [...ranks.users, ...(ranks.shared?.users ?? [])].filter((u) => u.steamId === steamId && (!u.until || u.until * 1000 > Date.now())).map((u) => u.rank).sort((a, b) => strength(b) - strength(a))[0] ?? 'player'
  const rankName = (id: string) => ranks.ranks.find((r) => r.id === id)?.name ?? id
  // The server checks this too. Hiding a button that would be refused just saves people a click.
  const outranks = (rankId: string) => server.immunity > strength(rankId)
  return {
    server, ranks, session, rankOf, rankName, outranks,
    path: `/servers/${server.id}`,
    command: (type: string) => server.commands.find((c) => c.type === type),
    can: (permission: Server['panel'][number]) => server.panel.includes(permission),
    mayAct: (steamId: string, rank = rankOf(steamId)) => steamId !== session.steamId && outranks(rank),
  }
}

/** Sends a command, or opens the form for it when it needs more than a player. */
export function useCommands() {
  const { path, command, ranks, outranks, rankOf } = useServer()
  const { open } = useFrame()
  const { busy, act } = useAct()
  const send = (type: string, args: object = {}) => post<Outcome>(`${path}/commands/${type}`, args)
  return {
    busy,
    send,
    now: (type: string, args: object = {}) => act(() => send(type, args)),
    ask: (type: string, target?: Target) => {
      const wanted = command(type)
      if (!wanted) return
      if (target && quick.includes(type)) void act(() => send(type, target))
      else open((close) => <CommandForm command={wanted} target={target} current={target && rankOf(target.steamId)} ranks={ranks.ranks.filter((r) => outranks(r.id))} send={send} onClose={close} />)
    },
  }
}

/** These can be taken back with one click, so they don't ask first. */
const quick = ['ungag', 'unmute', 'unjail', 'freeze', 'unfreeze', 'god', 'ungod', 'whitelist.add', 'whitelist.remove']
export const isDangerous = (type: string) => ['kick', 'ban', 'slay', 'strip', 'props.clean'].includes(type)

/** The buttons that make sense for a player right now. */
export function playerCommands(commands: Command[], state: { online: boolean; gagged: boolean; muted: boolean; jailed: boolean; banned: boolean; frozen: boolean; god: boolean }) {
  const opposite: Record<string, boolean> = {
    ban: !state.banned, 'ban.edit': state.banned, unban: state.banned, gag: !state.gagged, ungag: state.gagged, mute: !state.muted, unmute: state.muted, jail: !state.jailed, unjail: state.jailed,
    freeze: !state.frozen, unfreeze: state.frozen, god: !state.god, ungod: state.god,
  }
  return commands.filter((c) => c.title && c.takes.startsWith('player') && (state.online || !c.online) && (opposite[c.type] ?? true))
}

export const lengths: [string, number][] = [60, 1440, 4320, 10080].map((m): [string, number] => [duration(m), m]).concat([[count(30, '1 day', '{0} days'), 43200], [t('Permanent'), 0]])
const jailLengths: [string, number][] = [5, 15, 60, 1440, 0].map((m) => [duration(m), m])

/** The length that a ban already has. */
const unchanged = -1

/** A form for any command, built from what the command says it takes. */
function CommandForm({ command, target, current, ranks, send, onClose }: {
  command: Command
  target?: Target
  current?: string
  ranks: Rank[]
  send: (type: string, args: object) => Promise<Outcome>
  onClose: () => void
}) {
  const { server } = useServer()
  const takes = command.takes.split(' ')
  const isEdit = command.type === 'ban.edit'
  const has = (what: string) => takes.includes(what) || takes.includes(what + '?')
  const choices = target ? ranks : ranks.filter((r) => r.id !== 'player')
  const [steamId, setSteamId] = useState('')
  const [name, setName] = useState('')
  const [minutes, setMinutes] = useState(isEdit ? unchanged : command.type === 'ban' ? 1440 : command.type === 'rank.set' ? 0 : command.type === 'jail' ? 5 : 60)
  const [reason, setReason] = useState('')
  const [text, setText] = useState('')
  const [rank, setRank] = useState((current !== 'player' && current) || (choices.findLast((r) => r.id !== 'player')?.id ?? ''))

  const id = target?.steamId ?? steamId.trim()
  const title = command.title ?? command.help ?? command.type
  // A picked reason can have a length that isn't one of the usual ones.
  const usual = command.type === 'jail' ? jailLengths : lengths
  const picked = server.reasons.find((r) => r.minutes === minutes && !usual.some(([, l]) => l === minutes))
  const options: [string, number][] = [...(isEdit ? [[t('As it is'), unchanged] as [string, number]] : []), ...usual, ...(picked ? [[duration(minutes), minutes] as [string, number]] : [])]
  const needsPlayer = has('player') || has('players')
  const valid = (!needsPlayer || isSteamId(id)) && (!has('rank') || (rank !== '' && choices.some((r) => r.id === rank))) && (!(takes.includes('text') || takes.includes('value')) || text.trim() !== '')
  const run = () => send(command.type, {
    ...(needsPlayer && { steamId: id, name: target?.name ?? name.trim() }),
    ...(has('length') && { minutes }),
    ...(has('reason') && { reason }),
    ...((has('text') || has('value')) && { text }),
    ...(has('rank') && { rank }),
  })

  return (
    <Ask title={target ? `${title}: ${target.name}` : title} action={command.title ?? t('Send')} danger={isDangerous(command.type)} valid={valid} run={run} onClose={onClose}>
      {command.title && command.help && <p className="note">{command.help}</p>}
      {command.hint && <p className="note">{command.hint}</p>}
      {!target && needsPlayer && (
        <>
          <SteamIdField value={steamId} onChange={setSteamId} />
          <Field label={t('Name')} optional><input value={name} onChange={(e) => setName(e.target.value)} maxLength={64} /></Field>
        </>
      )}
      {has('rank') && (
        <Field label={t('Rank')}>
          <select value={rank} onChange={(e) => setRank(e.target.value)}>
            {choices.map((r) => <option key={r.id} value={r.id}>{r.id === 'player' ? t('Player (not staff)') : r.name}</option>)}
          </select>
        </Field>
      )}
      {has('length') && rank !== 'player' && <Choices legend={t('For how long')} options={options} value={minutes} onChange={setMinutes} />}
      {has('reason') && (
        <>
          <Field label={t('Reason')}><input value={reason} onChange={(e) => setReason(e.target.value)} maxLength={200} placeholder={isEdit ? t('As it is') : t('The player will see this')} data-first={target ? true : undefined} /></Field>
          {server.reasons.length > 0 && (
            <div className="row wrap-row" role="group" aria-label={t('Usual reasons')}>
              {server.reasons.map((r) => (
                <button key={r.text} type="button" onClick={() => {
                  setReason(r.text)
                  if (has('length') && r.minutes != null) setMinutes(r.minutes)
                }}>{r.text}{has('length') && r.minutes != null && <small> {duration(r.minutes)}</small>}</button>
              ))}
            </div>
          )}
        </>
      )}
      {has('value') && <Field label={t('Value')}><input value={text} onChange={(e) => setText(e.target.value)} maxLength={500} data-first={target ? true : undefined} /></Field>}
      {has('text') && <Field label={t('Text')}><input value={text} onChange={(e) => setText(e.target.value)} maxLength={300} data-first={target ? true : undefined} /></Field>}
    </Ask>
  )
}

export function SteamIdField({ value, onChange }: { value: string; onChange: (value: string) => void }) {
  const wrong = value.trim() !== '' && !isSteamId(value.trim())
  return (
    <Field label={t('Steam ID')} help={wrong ? t('A Steam ID has 17 digits and starts with 7656119 or 7656120.') : t('The 17-digit number that starts with 7656119 or 7656120.')}>
      <input value={value} onChange={(e) => onChange(e.target.value)} inputMode="numeric" spellCheck={false} required aria-invalid={wrong} className="code" />
    </Field>
  )
}
