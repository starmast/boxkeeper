import { useState } from 'react'
import { post, remove, type Activity, type Outcome, type ServerLine, type SignedIn } from '../api'
import { SteamIdField } from '../commands'
import { useAct, useFrame } from '../frame'
import { ago, fullDate, isSteamId } from '../format'
import { useData } from '../live'
import { languages, listed, t } from '../texts'
import { Ask, Check, Empty, Field, Panel, useSubmit } from '../ui'
import { Lines } from './Activity'
import { DebugLogs, Report } from '../debug'
import { KeysPanel } from './Keys'
import { useNow } from '../useNow'
import { Updates } from './Updates'

type Info = { owners: { steamId: string; name: string }[]; accounts: { isOn: boolean; newDays: number }; /** What the panel's own log is written in. */ language: string; appeals: { isOn: boolean; retryDays: number; /** Null when only the browser knows it. */ address: string | null }; database: { product: string; /** The computer it is on, or null for a file of the panel's own. */ place: string | null; /** The daily copies of that file. */ copies: { folder: string; last: number | null; problem: string | null } | null }; /** Starting with Windows, or null where that makes no sense. */ start: { isOn: boolean } | null; version: string }

export function PanelPage({ session, servers, onServersChange, onSessionChange }: { session: SignedIn; servers: ServerLine[]; onServersChange: () => void; onSessionChange: () => Promise<void> }) {
  const { open } = useFrame()
  const info = useData<Info>('/panel')
  const activity = useData<Activity[]>('/panel/activity')
  const { act } = useAct()
  const now = useNow()
  const owners = info.data?.owners ?? []
  const refresh = () => {
    info.reload()
    activity.reload()
    void onSessionChange()
  }

  const dismiss = (owner: Info['owners'][number]) => open((close) => (
    <Ask title={t('Remove {0} as an owner?', owner.name)} action={t('Remove')} danger onClose={close} run={async () => {
      await remove('/panel/owners/' + owner.steamId)
      refresh()
    }}>
      <p>{t('They keep the rank they have on each server.')}</p>
    </Ask>
  ))

  const forget = (server: ServerLine) => open((close) => (
    <Ask title={t('Remove {0}?', server.name)} action={t('Remove')} danger onClose={close} run={async () => {
      await remove('/servers/' + server.id)
      onServersChange()
      refresh()
    }}>
      <p>{t("The panel stops looking after it. The server's files stay where they are.")}</p>
    </Ask>
  ))

  const signOutEveryone = () => open((close) => (
    <Ask title={t('Sign everyone out?')} action={t('Sign everyone out')} onClose={close} run={async () => {
      await post('/panel/sign-out-everyone')
      refresh()
    }}>
      <p>{t('You stay signed in here. Everyone else has to sign in again.')}</p>
    </Ask>
  ))

  return (
    <>
      <Panel title={t('Owners of this panel')} note={t("Owners can add servers and change everything here. A server's other staff get access through their rank.")}
        action={<>
          {session.recovery && <a className="button" href="/api/auth/steam?claim=true">{t('Link my Steam account')}</a>}
          <button onClick={() => open((close) => <OwnerForm onDone={refresh} onClose={close} />)}>{t('Add by Steam ID')}</button>
        </>}>
        {owners.length === 0 ? <Empty>{t('Only the recovery password can change the panel for now.')}</Empty> : (
          <table>
            <tbody>
              {owners.map((o) => (
                <tr key={o.steamId}>
                  <td><strong>{o.name}</strong><small className="code">{o.steamId}</small></td>
                  <td className="actions">{o.steamId !== session.steamId && <button onClick={() => dismiss(o)} aria-label={t('Remove {0}', o.name)}>{t('Remove')}</button>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Panel>
      <Panel title={t('Servers')} action={<a className="button" href="#/add">{t('Add a server')}</a>}>
        {servers.length === 0 ? <Empty>{t('No servers yet.')}</Empty> : (
          <table>
            <tbody>
              {servers.map((s) => (
                <tr key={s.id}>
                  <td><a href={`#/${s.id}/overview`}><strong>{s.name}</strong></a></td>
                  <td className="actions"><button onClick={() => forget(s)} aria-label={t('Remove {0}', s.name)}>{t('Remove')}</button></td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Panel>
      <Updates onDone={refresh} />
      {info.data?.start && (
        <Panel title={t('Starting with Windows')} note={t('The panel then starts by itself when you sign in to Windows, minimized and with the options it has now.')}>
          <Check label={t('Start when I sign in to Windows')} checked={info.data.start.isOn} onChange={(isOn) => void act(() => post('/panel/start', { isOn }), t('Saved.')).then(refresh)} />
        </Panel>
      )}
      {info.data && <AccountsForm key={JSON.stringify(info.data.accounts)} saved={info.data.accounts} onDone={refresh} />}
      {info.data && <AppealsForm key={`appeals ${JSON.stringify(info.data.appeals)}`} saved={info.data.appeals} servers={servers} onDone={refresh} />}
      <KeysPanel servers={servers} onChange={activity.reload} />
      {info.data && (
        <Panel title={t('Database')} note={info.data.database.place === null
          ? t("The panel keeps its data in a file in its data folder. It can use PostgreSQL, MySQL or MariaDB instead. docs/database.md says how.")
          : t("The panel keeps its data in {0} on {1}. Back it up together with the panel's data folder, which has the keys to the saved passwords.", info.data.database.product, info.data.database.place)}>
          {info.data.database.copies && <p>{info.data.database.copies.last ? t('It makes a copy each day and keeps the last seven. The newest is from {0}, in {1}.', <span title={fullDate(info.data.database.copies.last)}>{ago(info.data.database.copies.last, now)}</span>, <span className="code">{info.data.database.copies.folder}</span>) : t('It makes a copy each day and keeps the last seven. There is none yet.')}</p>}
          {info.data.database.copies?.problem && <p className="error">{t("The last copy wasn't made. {0}", info.data.database.copies.problem)}</p>}
        </Panel>
      )}
      <PasswordForm onDone={refresh} />
      <Panel title={t('Sign everyone out')} note={t('For when a phone or computer with the panel open was lost. Everyone has to sign in again, except you in this browser.')}
        action={<button onClick={signOutEveryone}>{t('Sign everyone out')}</button>} />
      <Panel title={t('Debug logs')} note={t("For when you report a bug or a crash: one file with the logs of the panel, the servers and the addon. Names, Steam IDs, addresses, passwords and chat are taken out, but please look through it before you post it. The panel doesn't send it anywhere.")}
        action={<><button onClick={() => open((close) => <Report onClose={close} />)}>{t('Report details')}</button><DebugLogs /></>} />
      <Panel title={t('Panel log')} note={info.data && t('Boxkeeper {0}', info.data.version)}>
        {info.data && (
          <Field label={t('Language of this log')} help={t('What is written from now on. Shared bans on Discord use the language of each server.')}>
            <select value={info.data.language} onChange={(e) => void act(() => post('/panel/language', { language: e.target.value })).then(refresh)}>
              {Object.entries(languages).map(([code, name]) => <option key={code} value={code}>{name}</option>)}
            </select>
          </Field>
        )}
        {activity.data && <Lines activity={activity.data} describe={(a) => ({ text: a.message ?? a.type })} />}
      </Panel>
    </>
  )
}

function OwnerForm({ onDone, onClose }: { onDone: () => void; onClose: () => void }) {
  const [steamId, setSteamId] = useState('')
  const [name, setName] = useState('')
  const run = async () => {
    await post('/panel/owners', { steamId, name })
    onDone()
  }
  return (
    <Ask title={t('Add an owner')} action={t('Add')} valid={isSteamId(steamId.trim())} run={run} onClose={onClose}>
      <p>{t('They can do everything here, including starting programs on this computer. Only add people you trust completely.')}</p>
      <SteamIdField value={steamId} onChange={setSteamId} />
      <Field label={t('Name')}><input value={name} onChange={(e) => setName(e.target.value)} maxLength={64} required /></Field>
    </Ask>
  )
}

function AccountsForm({ saved, onDone }: { saved: Info['accounts']; onDone: () => void }) {
  const { say } = useFrame()
  const [isOn, setIsOn] = useState(saved.isOn)
  const [newDays, setNewDays] = useState(String(saved.newDays))
  const { busy, error, submit } = useSubmit(async () => {
    await post('/panel/accounts', { isOn, newDays: Number(newDays) })
    say({ status: 'done', message: t('Saved.') })
    onDone()
  })
  return (
    <Panel title={t('Steam accounts of players')} note={t('Banned players often come back with a new account. The panel can look at the public Steam profile of everyone who joins, and warn staff about new accounts and Steam bans.')}>
      <form onSubmit={submit}>
        <Check label={t('Look up players who join')} checked={isOn} onChange={setIsOn} />
        <Field label={t('An account is new for this many days')} help={t("0 to never warn about new accounts. A private profile doesn't show its age.")}><input type="number" min={0} max={3650} value={newDays} onChange={(e) => setNewDays(e.target.value)} disabled={!isOn} required /></Field>
        {error}
        <div className="row"><button disabled={busy}>{t('Save')}</button></div>
      </form>
    </Panel>
  )
}

/** Whether only this computer or this network knows a name. */
const isPrivate = (host: string) => /^(localhost|127\.|10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.|\[|[^.:]+(:|$))/.test(host)

function AppealsForm({ saved, servers, onDone }: { saved: Info['appeals']; servers: ServerLine[]; onDone: () => void }) {
  const { say, open } = useFrame()
  const [isOn, setIsOn] = useState(saved.isOn)
  const [retryDays, setRetryDays] = useState(String(saved.retryDays))
  const address = saved.address ?? `${location.host}/appeal`
  const { busy, error, submit } = useSubmit(async () => {
    await post('/panel/appeals', { isOn, retryDays: Number(retryDays) })
    say({ status: 'done', message: t('Saved.') })
    onDone()
  })
  return (
    <Panel title={t('Ban appeals')} note={t('Banned players can sign in with Steam at {0}, see their own bans and ask for another look. Staff who can unban answer them here.', <a href="/appeal">{address}</a>)}
      action={saved.isOn && servers.length > 0 && <button onClick={() => open((close) => <AddressForm address={address} servers={servers} onClose={close} />)}>{t('Tell banned players')}</button>}>
      <form onSubmit={submit}>
        <Check label={t('Let banned players appeal')} checked={isOn} onChange={setIsOn} />
        <Field label={t('Days until someone can ask again about the same ban')}><input type="number" min={1} max={365} value={retryDays} onChange={(e) => setRetryDays(e.target.value)} disabled={!isOn} required /></Field>
        {isOn && isPrivate(address) && <p className="notice">{t("Players can't reach this address over the internet. The panel needs a public one first, and docs/install.md says how to set that up.")}</p>}
        {error}
        <div className="row"><button disabled={busy}>{t('Save')}</button></div>
      </form>
    </Panel>
  )
}

/** As long as the addon allows, because Steam cuts off what a banned player is told. */
const longestAddress = 40

function AddressForm({ address, servers, onClose }: { address: string; servers: ServerLine[]; onClose: () => void }) {
  const [text, setText] = useState(address)
  const isLong = new TextEncoder().encode(text.trim()).length > longestAddress
  const run = async () => {
    const failed: string[] = []
    let why = ''
    for (const server of servers)
      try {
        await post<Outcome>(`/servers/${server.id}/commands/settings.set`, { name: 'appeal', text: text.trim() })
      } catch (e) {
        failed.push(server.name)
        why ||= (e as Error).message
      }
    if (failed.length > 0) throw new Error(t("This didn't work on {0}: {1}", listed(failed), why))
    return t('Saved. Banned players see it when they try to join.')
  }
  return (
    <Ask title={t('Tell banned players')} action={t('Save')} valid={text.trim() !== '' && !isLong} run={run} onClose={onClose}>
      <p>{t('Someone who is banned and tries to join sees this address. It replaces the setting "Where to appeal a ban" on all of your servers.')}</p>
      <Field label={t('Address')} help={isLong ? t('This is too long. Use up to {0} characters, for example a shorter name that leads here.', longestAddress) : t('Up to {0} characters.', longestAddress)}>
        <input value={text} onChange={(e) => setText(e.target.value)} spellCheck={false} aria-invalid={isLong} required data-first />
      </Field>
    </Ask>
  )
}

function PasswordForm({ onDone }: { onDone: () => void }) {
  const { say } = useFrame()
  const [current, setCurrent] = useState('')
  const [password, setPassword] = useState('')
  const [again, setAgain] = useState('')
  const { busy, error, submit } = useSubmit(async () => {
    if (password !== again) throw new Error(t("The two new passwords don't match."))
    await post('/panel/password', { current, password })
    setCurrent('')
    setPassword('')
    setAgain('')
    say({ status: 'done', message: t('Changed. Everyone who used the old password is signed out.') })
    onDone()
  })
  return (
    <Panel title={t('Recovery password')}>
      <form onSubmit={submit}>
        <div className="columns three">
          <Field label={t('Current password')}><input type="password" value={current} onChange={(e) => setCurrent(e.target.value)} autoComplete="current-password" required /></Field>
          <Field label={t('New password')}><input type="password" value={password} onChange={(e) => setPassword(e.target.value)} minLength={10} autoComplete="new-password" required /></Field>
          <Field label={t('New password again')}><input type="password" value={again} onChange={(e) => setAgain(e.target.value)} autoComplete="new-password" required /></Field>
        </div>
        {error}
        <div className="row"><button disabled={busy}>{t('Change password')}</button></div>
      </form>
    </Panel>
  )
}
