import { useState } from 'react'
import { post, remove, type Actor, type ServerLine } from '../api'
import { lengths } from '../commands'
import { ago, duration, fullDate, when } from '../format'
import { useFrame } from '../frame'
import { useData } from '../live'
import { count, listed, t } from '../texts'
import { Ask, Check, Empty, Field, Loading, Panel } from '../ui'
import { useNow } from '../useNow'

type Key = { id: string; name: string; start: string; servers: string[]; may: string[]; strength: number; longestBan: number; until: number; at: number; by: Actor | null; hasEnded: boolean; lastUse: number | null }

const everywhere = 'all'

const reading: [string, string][] = [
  ['players', t('See who is playing')],
  ['records', t('Read bans, gags, voice mutes and the records of players')],
  ['events', t('Read what happens, such as joining, leaving and bans')],
  ['log', t('Read chat, kills and building, but no private messages')],
]
const doing: [string, string][] = [
  ['boxkeeper.kick', t('Kick')],
  ['boxkeeper.ban', t('Ban')],
  ['boxkeeper.unban', t('Unban')],
  ['boxkeeper.warn', t('Warn')],
  ['boxkeeper.gag', t('Gag and ungag')],
  ['boxkeeper.mute', t('Mute and unmute')],
  ['boxkeeper.announce', t('Show messages to one or all players')],
]
const names = new Map([...reading, ...doing])

/** Acting on a player depends on their rank. Unbanning too, because a banned admin is still one. */
const againstPlayers = (right: string) => right.startsWith('boxkeeper.') && right !== 'boxkeeper.announce'

/** Keys for programs that the owner has written or set up, such as a Discord bot. */
export function KeysPanel({ servers, onChange }: { servers: ServerLine[]; onChange: () => void }) {
  const { open } = useFrame()
  const now = useNow()
  const { data, error, reload } = useData<{ keys: Key[] }>('/keys')
  const refresh = () => {
    reload()
    onChange()
  }
  const nameOf = (id: string) => servers.find((s) => s.id === id)?.name
  const edit = (key?: Key) => open((close) => (
    <KeyForm item={key} servers={servers} onClose={close} onDone={(secret) => {
      refresh()
      if (secret) open((close) => <Secret secret={secret} onClose={close} />)
    }} />
  ))
  const erase = (key: Key) => open((close) => (
    <Ask title={t('Remove the key {0}?', key.name)} action={t('Remove')} danger onClose={close} run={async () => {
      await remove('/keys/' + key.id)
      refresh()
    }}>
      <p>{t('Programs that use it stop working at once. What they did stays.')}</p>
    </Ask>
  ))
  return (
    <Panel title={t('Keys for your own tools')} note={t('A program with a key can use this panel, such as a Discord bot or a shop. docs/api.md says how.')} action={servers.length > 0 && <button onClick={() => edit()}>{t('Make a key')}</button>}>
      {!data ? <Loading error={error} /> : data.keys.length === 0 ? <Empty>{t('No keys yet.')}</Empty> : (
        <table>
          <thead><tr><th>{t('Name')}</th><th>{t('What it may do')}</th><th>{t('Last used')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
          <tbody>
            {data.keys.map((k) => (
              <tr key={k.id}>
                <td>
                  <strong>{k.name}</strong><small className="code">{k.start}…</small>
                  {k.until > 0 && <small className={k.hasEnded ? 'warn' : undefined} title={fullDate(k.until)}>{k.hasEnded ? t('ended {0}', when(k.until, now)) : t('ends {0}', when(k.until, now))}</small>}
                </td>
                <td className="wrap" data-label={t('What it may do')}>
                  {k.may.map((m) => names.get(m) ?? m).join(' · ') || t('Only see the names of the servers')}
                  <small>{k.servers.includes(everywhere) ? t('On all servers') : listed(k.servers.map(nameOf).filter((n) => n !== undefined)) || t('On no server any more')}{k.may.some(againstPlayers) && ` · ${t('Strength: {0}', k.strength)}`}{k.may.includes('boxkeeper.ban') && k.longestBan > 0 && ` · ${t('Bans for up to {0}', duration(k.longestBan))}`}</small>
                </td>
                <td data-label={t('Last used')}>{k.lastUse ? <span title={fullDate(k.lastUse)}>{ago(k.lastUse, now)}</span> : t('Never')}</td>
                <td className="actions">
                  <button onClick={() => edit(k)} aria-label={t('Change the key {0}', k.name)}>{t('Change')}</button>
                  <button className="danger" onClick={() => erase(k)} aria-label={t('Remove the key {0}', k.name)}>{t('Remove')}</button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Panel>
  )
}

function KeyForm({ item, servers, onDone, onClose }: { item?: Key; servers: ServerLine[]; onDone: (secret?: string) => void; onClose: () => void }) {
  const [name, setName] = useState(item?.name ?? '')
  const [isEverywhere, setIsEverywhere] = useState(item?.servers.includes(everywhere) ?? servers.length < 2)
  const [chosen, setChosen] = useState(new Set(item?.servers.filter((s) => servers.some((x) => x.id === s))))
  const [may, setMay] = useState(new Set(item?.may))
  const [strength, setStrength] = useState(String(item?.strength ?? 50))
  const [longestBan, setLongestBan] = useState(item?.longestBan ?? 1440)
  const [days, setDays] = useState(item ? '' : '0')
  const toggle = (set: Set<string>, value: string, on: boolean) => {
    const next = new Set(set)
    if (on) next.add(value)
    else next.delete(value)
    return next
  }
  const right = ([id, label]: [string, string]) => <Check key={id} label={label} checked={may.has(id)} onChange={(on) => setMay(toggle(may, id, on))} />
  const banLengths = lengths.some(([, m]) => m === longestBan) ? lengths : [...lengths, [duration(longestBan), longestBan] as [string, number]]
  return (
    <Ask title={item ? t('Change the key {0}', item.name) : t('Make a key')} action={t('Save')} wide valid={name.trim() !== '' && (isEverywhere || chosen.size > 0)} onClose={onClose} run={async () => {
      const request = { name, servers: isEverywhere ? [everywhere] : [...chosen], may: [...may], strength: Number(strength), longestBan, days: days === '' ? null : Number(days) }
      if (item) await post('/keys/' + item.id, request)
      onDone(item ? undefined : (await post<{ secret: string }>('/keys', request)).secret)
    }}>
      <div className="columns">
        <Field label={t('Name')} help={t('Players and the log see it as the one who did something.')}><input value={name} onChange={(e) => setName(e.target.value)} maxLength={40} required data-first /></Field>
        <Field label={t('How long it works')}>
          <select value={days} onChange={(e) => setDays(e.target.value)}>
            {item && <option value="">{t('As it is now')}</option>}
            <option value="0">{t('Until you remove it')}</option>
            {[30, 90, 365].map((d) => <option key={d} value={d}>{count(d, '1 day from now', '{0} days from now')}</option>)}
          </select>
        </Field>
      </div>
      {servers.length > 1 && (
        <fieldset>
          <legend>{t('Where it works')}</legend>
          <Check label={t('On all servers, also new ones')} checked={isEverywhere} onChange={setIsEverywhere} />
          {!isEverywhere && servers.map((s) => <Check key={s.id} label={s.name} checked={chosen.has(s.id)} onChange={(on) => setChosen(toggle(chosen, s.id, on))} />)}
        </fieldset>
      )}
      <div className="columns">
        <fieldset><legend>{t('What it may read')}</legend>{reading.map(right)}</fieldset>
        <fieldset><legend>{t('What it may do to players')}</legend>{doing.map(right)}</fieldset>
      </div>
      {[...may].some(againstPlayers) && (
        <div className="columns">
          <Field label={t('Strength')} help={t('It can only act on people whose rank is weaker. A new server starts with 50 for moderators and 75 for admins.')}><input type="number" min={1} max={100} value={strength} onChange={(e) => setStrength(e.target.value)} required /></Field>
          {may.has('boxkeeper.ban') && (
            <Field label={t('Longest ban')}>
              <select value={longestBan} onChange={(e) => setLongestBan(Number(e.target.value))}>{banLengths.map(([label, minutes]) => <option key={minutes} value={minutes}>{label}</option>)}</select>
            </Field>
          )}
        </div>
      )}
    </Ask>
  )
}

/** The only time that anyone sees the whole key. */
function Secret({ secret, onClose }: { secret: string; onClose: () => void }) {
  const [isCopied, setIsCopied] = useState(false)
  return (
    <Ask title={t('Your new key')} action={t('I have saved it')} canCancel={false} onClose={onClose} run={async () => {}}>
      <p>{t('Copy it now. It is never shown again. Whoever has it can do what it allows, so keep it out of web pages and code that others can read.')}</p>
      <pre className="code">{secret}</pre>
      <div className="row"><button type="button" onClick={() => void navigator.clipboard.writeText(secret).then(() => setIsCopied(true))}>{isCopied ? t('Copied.') : t('Copy')}</button></div>
    </Ask>
  )
}
