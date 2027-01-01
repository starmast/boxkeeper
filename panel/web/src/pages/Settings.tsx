import { useEffect, useRef, useState, type ReactNode } from 'react'
import { post, remove, type HostKind, type Kind } from '../api'
import { useCommands, useServer } from '../commands'
import { useAct, useFrame } from '../frame'
import { HostFields, hostKinds, newHost, PluginSteps, toRequest, type Findings, type Host } from '../host'
import { useData } from '../live'
import { languages, maybe, t } from '../texts'
import { Ask, Check, Empty, Field, Loading, Panel, useFirst, useSubmit } from '../ui'
import { PlayerLink } from './Players'

export function SettingsPage() {
  const { can, command, server } = useServer()
  return (
    <>
      {can('panel.settings') && <StartSettings />}
      {can('panel.server') && <Addon />}
      {can('panel.server') && server.kind !== 'plugin' && <LiveConnection />}
      {can('panel.server') && server.kind === 'local' && <Version />}
      {command('settings.set') && <AddonSettings />}
      {command('whitelist.add') && <Whitelist />}
    </>
  )
}

type Config = {
  kind: Kind
  name: string
  game: string
  map: string
  maxPlayers: number
  port: number
  queryPort: number
  startWithPanel: boolean
  restartAfterCrash: boolean
  hasPassword: boolean
  hasToken: boolean
  folder: string | null
  extra: string | null
  canChangeAll: boolean
  host: { address: string; port: number; user: string; folder: string; fingerprint: string; allowPlain: boolean } | null
}

function StartSettings() {
  const { path } = useServer()
  const { data, error } = useData<Config>(path + '/config', 'servers')
  if (!data) return <Panel title={t('Server')}><Loading error={error} /></Panel>
  // Someone else may have saved, so start the form again with the new values.
  const key = JSON.stringify(data)
  if (data.kind === 'local') return <StartForm key={key} config={data} />
  return (
    <>
      <RentedForm key={key} config={data} />
      {data.host && data.kind === 'plugin' && <PluginCard game={data.game} />}
      {data.host && data.kind !== 'plugin' && <ConnectionForm key={'c' + key} kind={data.kind} saved={data.host} />}
    </>
  )
}

/** A host decides how its servers start, so there is little to set here. */
function RentedForm({ config }: { config: Config }) {
  const { path } = useServer()
  const { say } = useFrame()
  const [name, setName] = useState(config.name)
  const [game, setGame] = useState(config.game)
  const { busy, error, submit } = useSubmit(async () => {
    await post(path + '/config', { name, game })
    say({ status: 'done', message: t('Saved.') })
  })
  return (
    <Panel title={t('Rented server')} note={t('Your host decides how this server starts. Change its map, password and number of players there.')}>
      <form onSubmit={submit}>
        <div className="columns">
          <Field label={t('Name in this panel')}><input value={name} onChange={(e) => setName(e.target.value)} maxLength={100} required /></Field>
          <Field label={t('Gamemode')} help={t('Such as facepunch.sandbox.')}><input className="code" value={game} onChange={(e) => setGame(e.target.value)} spellCheck={false} required /></Field>
        </div>
        {error}
        <div className="row"><button className="primary" disabled={busy}>{t('Save')}</button></div>
      </form>
    </Panel>
  )
}

function PluginCard({ game }: { game: string }) {
  const { path, server } = useServer()
  const { data, reload } = useData<LiveState>(path + '/live-connection', 'servers')
  useReloadAfterWork(reload)
  return (
    <Panel title={t('Plugin on the server')} note={data?.isOld ? t("An older plugin is connected. It works, but the panel hears from the server later. Download the new one, and delete {0} from the gamemode's Code folder.", <span className="code">BoxkeeperPlugin.Server.cs</span>)
      : server.isLinked ? t('Connected. After a new download, this ends until the new files are on the server.') : t('Not connected. Only the newest download works.')}>
      <PluginSteps server={server.id} game={game} />
    </Panel>
  )
}

function ConnectionForm({ kind, saved }: { kind: HostKind; saved: NonNullable<Config['host']> }) {
  const { path } = useServer()
  const { say } = useFrame()
  const [host, setHost] = useState<Host>({ ...newHost, ...saved, kind, port: saved.port ? String(saved.port) : '' })
  const [trustNewKey, setTrustNewKey] = useState(false)
  const { busy, error, submit } = useSubmit(async () => {
    const found = await post<Findings>(path + '/connection', { ...toRequest(host), trustNewKey })
    say(found.folder === null ? { status: 'refused', message: t('Connected, but there is no s&box server in that folder.') } : { status: 'done', message: t('Connected.') })
  })
  return (
    <Panel title={t('Connection to the host')} note={kind === 'pterodactyl' ? t('Through the host’s panel. The API key is never shown again.') : t('Through {0}. The password is never shown again.', hostKinds.find(([, k]) => k === kind)?.[0])}>
      <form onSubmit={submit}>
        <HostFields host={host} set={(change) => setHost({ ...host, ...change })} isSaved />
        <Field label={t('Folder')} optional help={t('The one with sbox-server in it. Empty is the top folder.')}><input className="code" value={host.folder} onChange={(e) => setHost({ ...host, folder: e.target.value })} spellCheck={false} /></Field>
        {saved.fingerprint && <Check label={t('Accept a new key from the file server')} help={<>{t('Only if your host says that it changed. The current one is {0}', <span className="code wrap">{saved.fingerprint}</span>)}</>} checked={trustNewKey} onChange={setTrustNewKey} />}
        {error}
        <div className="row"><button className="primary" disabled={busy}>{busy ? t('Connecting…') : t('Connect and save')}</button></div>
      </form>
    </Panel>
  )
}

function StartForm({ config }: { config: Config }) {
  const { path } = useServer()
  const { say } = useFrame()
  const [form, setForm] = useState({
    name: config.name, game: config.game, map: config.map, maxPlayers: config.maxPlayers || '', port: config.port || '', queryPort: config.queryPort || '',
    startWithPanel: config.startWithPanel, restartAfterCrash: config.restartAfterCrash, extra: config.extra ?? '',
  })
  const [password, setPassword] = useState<string | null>(null)
  const [token, setToken] = useState<string | null>(null)
  const set = (change: Partial<typeof form>) => setForm({ ...form, ...change })
  const { busy, error, submit } = useSubmit(async () => {
    const { extra, startWithPanel, ...rest } = form
    await post(path + '/config', {
      ...rest, maxPlayers: Number(form.maxPlayers), port: Number(form.port), queryPort: Number(form.queryPort), password, token,
      ...(config.canChangeAll && { extra, startWithPanel }),
    })
    say({ status: 'done', message: t('Saved. A running server uses it after a restart.') })
  })
  return (
    <Panel title={t('How the server starts')} note={config.folder && <>{t('Installed in {0}', <span className="code">{config.folder}</span>)}</>}>
      <form onSubmit={submit}>
        <div className="columns">
          <Field label={t('Server name')}><input value={form.name} onChange={(e) => set({ name: e.target.value })} maxLength={100} required /></Field>
          <Field label={t('Most players')} optional help={t("Empty uses the gamemode's own number.")}><input type="number" min={1} max={1000} value={form.maxPlayers} onChange={(e) => set({ maxPlayers: e.target.value })} /></Field>
          <Field label={t('Gamemode')} help={t('Such as facepunch.sandbox.')}><input className="code" value={form.game} onChange={(e) => set({ game: e.target.value })} spellCheck={false} required /></Field>
          <Field label={t('Map')} optional help={t('Such as facepunch.flatgrass, or a Workshop number.')}><input className="code" value={form.map} onChange={(e) => set({ map: e.target.value })} spellCheck={false} /></Field>
          <Secret label={t('Password to join')} isSet={config.hasPassword} value={password} onChange={setPassword} help={t('Leave it empty to let everyone join.')} />
          <Secret label={t('Steam game server token')} isSet={config.hasToken} value={token} onChange={setToken} help={<>{t("Keeps the server's address the same for players who saved it. {0} for app 590830.", <a href="https://steamcommunity.com/dev/managegameservers" target="_blank" rel="noreferrer">{t('Make one at Steam')}</a>)}</>} />
        </div>
        <Check label={t('Start it again after a crash')} checked={form.restartAfterCrash} onChange={(on) => set({ restartAfterCrash: on })} />
        {config.canChangeAll && <Check label={t('Start it together with this panel')} checked={form.startWithPanel} onChange={(on) => set({ startWithPanel: on })} />}
        <details>
          <summary>{t('Ports and extra options')}</summary>
          <div className="columns">
            <Field label={t('Game port')} optional help={t('Usually 27015.')}><input type="number" min={1024} max={65535} value={form.port} onChange={(e) => set({ port: e.target.value })} /></Field>
            <Field label={t('Query port')} optional help={t('Usually 27016.')}><input type="number" min={1024} max={65535} value={form.queryPort} onChange={(e) => set({ queryPort: e.target.value })} /></Field>
          </div>
          {config.canChangeAll && <Field label={t('Extra start options')} optional help={t('Added to the end of the command line.')}><input className="code" value={form.extra} onChange={(e) => set({ extra: e.target.value })} spellCheck={false} maxLength={1000} /></Field>}
        </details>
        {error}
        <div className="row"><button className="primary" disabled={busy}>{t('Save')}</button></div>
      </form>
    </Panel>
  )
}

/** A value that is never shown again. Null means "leave it as it is". */
function Secret({ label, isSet, value, onChange, help }: { label: string; isSet: boolean; value: string | null; onChange: (value: string | null) => void; help: ReactNode }) {
  if (isSet && value === null)
    return (
      <div className="secret">
        <strong>{label}</strong>
        <div className="row"><span>{t('Set')}</span><button type="button" onClick={() => onChange('')}>{t('Change or remove')}</button></div>
      </div>
    )
  return <Field label={label} optional help={help}><input className="code" value={value ?? ''} onChange={(e) => onChange(e.target.value)} autoComplete="off" spellCheck={false} maxLength={64} /></Field>
}

/** Loads again when the panel is done with this server, or the server or its plugin came or went. */
function useReloadAfterWork(reload: () => void) {
  const { server } = useServer()
  const now = `${server.busy} ${server.status} ${server.isLinked}`
  const before = useRef(now)
  useEffect(() => {
    if (before.current === now) return
    before.current = now
    reload()
  }, [now, reload])
}

type AddonState = { state: 'none' | 'old' | 'current'; version: string; running: string | null; problem: string | null }

/** The addon that comes with the panel. */
function Addon() {
  const { path, server } = useServer()
  const { open } = useFrame()
  const { data, error, reload } = useData<AddonState>(path + '/addon', 'servers')
  useReloadAfterWork(reload)
  if (!data) return <Panel title={t('Boxkeeper addon')}><Loading error={error} /></Panel>
  const running = data.running && t('Version {0} is running.', data.running) + ' '
  if (data.problem) return <Panel title={t('Boxkeeper addon')} note={<>{running}{data.problem}</>} />
  const install = () => open((close) => (
    <Ask title={data.state === 'none' ? t('Install the addon?') : t('Update the addon?')} action={data.state === 'none' ? t('Install') : t('Update')} run={() => post(path + '/addon')} onClose={close}>
      <p>{server.startedHere ? t('The server restarts.') : server.canPower ? t('It is used from the next start.') : t('The server has to be off. Stop it at your host first, and start it again afterwards.')}{server.players.length > 0 && <> {t('Everyone who is playing will be disconnected.')}</>}</p>
      {data.state === 'none' && <p>{t("If you added Boxkeeper from the Workshop, remove it there first. A server can't have both.")}</p>}
    </Ask>
  ))
  const text = { none: t('The panel can put version {0} on this server.', data.version), old: t('Version {0} is ready to install.', data.version), current: t('Version {0} is installed, the same as this panel.', data.version) }
  return (
    <Panel title={t('Boxkeeper addon')} note={<>{data.state !== 'current' && running}{text[data.state]}</>}
      action={data.state !== 'current' && <button className="primary" disabled={server.busy !== null} onClick={install}>{data.state === 'none' ? t('Install') : t('Update')}</button>} />
  )
}

type LiveState = { isAdded: boolean; isConnected: boolean; isOld: boolean; isUnfit: boolean; problem: string | null }

/** The plugin that makes the connection quick. Only added when someone asks for it here. */
function LiveConnection() {
  const { path, server } = useServer()
  const { open } = useFrame()
  const { data, error, reload } = useData<LiveState>(path + '/live-connection', 'servers')
  useReloadAfterWork(reload)
  if (!data) return <Panel title={t('Live connection')}><Loading error={error} /></Panel>
  const add = () => open((close) => (
    <Ask title={t('Add the live connection?')} action={t('Add')} run={() => post(path + '/live-connection')} onClose={close}>
      <p>{t('The panel puts a small program into the folder {0} on the server. It stays apart from the gamemode, and players download nothing.', <span className="code">mounts/boxkeeper</span>)}</p>
      <p>{server.startedHere ? t('The server restarts.') : server.canPower ? t('It is used from the next start.') : t('It starts working once you restart the server at your host.')}{server.startedHere && server.players.length > 0 && <> {t('Everyone who is playing will be disconnected.')}</>}</p>
    </Ask>
  ))
  const take = () => open((close) => (
    <Ask title={t('Remove the live connection?')} action={t('Remove')} danger run={() => remove(path + '/live-connection')} onClose={close}>
      <p>{t("The panel then uses only the server's files again. The server doesn't restart.")}</p>
    </Ask>
  ))
  const note = !data.isAdded ? data.problem ?? t("Bans and commands reach the server at once, and the panel sees at once what happens there. Without it, the panel looks at the server's files every now and then.")
    : data.isConnected ? t("Connected. If it ever drops, the panel goes on with the server's files.")
      : data.isUnfit ? t("It doesn't fit this version of the game, so the panel uses the server's files. The next version of Boxkeeper brings it back.")
        : data.problem ?? (server.status === 'online' ? t("Not connected, so the panel uses the server's files. If it was just added, restart the server.") : t('It connects when the server runs.'))
  return (
    <Panel title={t('Live connection')} note={note}
      action={data.isAdded ? <button disabled={server.busy !== null} onClick={take}>{t('Remove')}</button> : !data.problem && <button className="primary" disabled={server.busy !== null} onClick={add}>{t('Add')}</button>} />
  )
}

/** Opens a question about updating the game server, and does it. */
export function useServerUpdate() {
  const { path, server } = useServer()
  const { open } = useFrame()
  return () => open((close) => (
    <Ask title={t('Update the server?')} action={t('Update')} run={() => post(path + '/update')} onClose={close}>
      <p>{server.startedHere ? t('The server stops, updates and starts again.') : t('The panel downloads the newest version.')}{server.players.length > 0 && <> {t('Everyone who is playing will be disconnected.')}</>}</p>
    </Ask>
  ))
}

function Version() {
  const { path, server, can } = useServer()
  const { data, error, reload } = useData<{ managed: boolean; installed: string | null; latest: string | null }>(path + '/update', 'servers')
  useReloadAfterWork(reload)
  const update = useServerUpdate()
  const auto = useAct()
  if (!data) return <Panel title={t('Version')}><Loading error={error} /></Panel>
  if (!data.managed) return <Panel title={t('Version')} note={t("The panel didn't install this server, so it can't update it. If it is part of your Steam game, Steam keeps it up to date.")} />
  const isOld = data.latest !== null && data.latest !== data.installed
  return (
    <Panel title={t('Version')} action={<button className={isOld ? 'primary' : undefined} disabled={server.busy !== null} onClick={update}>{isOld ? t('Update') : t('Check the files again')}</button>}
      note={data.latest === null ? t("Version {0}. The newest version couldn't be looked up.", data.installed) : isOld ? t('Version {0} is out. This server has {1}.', data.latest, data.installed) : t('Version {0}, the newest there is.', data.installed)}>
      {can('panel.settings') && (
        <Check label={t('Install new versions by itself when nobody is playing')} help={t("Steam updates the game of every player. Until the server follows, they can't join.")}
          checked={server.autoUpdate} disabled={auto.busy} onChange={(on) => void auto.act(() => post(path + '/config', { autoUpdate: on }), t('Saved.'))} />
      )}
    </Panel>
  )
}

type Setting = { name: string; value: string; help: string | null; choices?: string[] | null; title?: string | null; group?: string | null; longest?: number | null }
type Lists = { settings: Setting[]; allowed: { steamId: string; name: string }[]; modules: { id: string; name: string | null }[] }

function AddonSettings() {
  const { path } = useServer()
  const { data, error } = useData<Lists>(path + '/settings', 'settings')
  const of = (id: string) => data?.settings.filter((s) => s.name.startsWith(id + '.')) ?? []
  const modules = data?.modules.filter((m) => of(m.id).length > 0) ?? []
  const own = data?.settings.filter((s) => !s.group && !modules.some((m) => s.name.startsWith(m.id + '.')))
  // The gamemode's own settings come with headings. There are many, so they start closed.
  const groups = [...new Set(data?.settings.flatMap((s) => s.group ?? []))]
  return (
    <>
      <Panel title={t('Rules in the game')}>
        {!own ? <Loading error={error} /> : own.length === 0 ? <Empty>{t('They appear here once the server has run with the Boxkeeper addon.')}</Empty> : <SettingList settings={own} />}
      </Panel>
      {groups.length > 0 && (
        <Panel title={t('Rules of the gamemode')} note={t("The gamemode's own settings. Boxkeeper sets the ones you change again after a restart.")}>
          {groups.map((g) => <details key={g}><summary>{t(g)}</summary><SettingList settings={data!.settings.filter((s) => s.group === g)} /></details>)}
        </Panel>
      )}
      {modules.map((m) => <Panel key={m.id} title={t('{0} (module)', maybe(m.name) ?? m.id)}><SettingList settings={of(m.id)} skip={m.id.length + 1} /></Panel>)}
    </>
  )
}

/** "skip" is how much of each name to leave out, when a heading says it already. */
const SettingList = ({ settings, skip = 0 }: { settings: Setting[]; skip?: number }) => (
  <ul className="settings">{settings.map((s) => <SettingRow key={s.name + s.value} setting={s} title={maybe(s.title) ?? names[s.name] ?? capital(s.name.slice(skip))} />)}</ul>
)

const capital = (text: string) => (text.startsWith('limit.') ? text : text.charAt(0).toUpperCase() + text.slice(1))

const names: Record<string, string> = { whitelist: t('Whitelist'), warnings: t('After warnings'), warningdays: t('Days a warning counts'), evaders: t('When a banned player may be back'), computerids: t('Recognise computers'), menukey: t('Menu key'), language: t('Language'),
  reasons: t('Usual reasons'), appeal: t('Where to appeal a ban'), pm: t('Private messages'), logs: t('What to write down'), logdays: t('Days to keep that'),
  'sandbox.protection': t('Prop protection'), 'sandbox.leftovers': t('Remove things of players who left'), 'sandbox.blocked': t('Blocked things'), 'sandbox.spawnspeed': t('New things in 10 seconds'), 'sandbox.lag': t("When the server can't keep up") }

const choiceNames: Record<string, Record<string, string>> = {
  evaders: { tell: t('Tell the staff'), kick: t('Kick them'), off: t('Do nothing') },
  pm: { everyone: t('Everyone'), staff: t('Only staff can start one'), off: t('Nobody') },
  language: languages,
  'sandbox.lag': { freeze: t('Freeze the busiest things'), tell: t('Tell the staff'), off: t('Do nothing') },
}

function SettingRow({ setting, title }: { setting: Setting; title: string }) {
  const { now, busy } = useCommands()
  const [value, setValue] = useState(setting.value)
  const save = (text: string) => now('settings.set', { name: setting.name, text })
  // An addon from before there were choices doesn't list them.
  const choices = setting.choices ?? (choiceNames[setting.name] ? Object.keys(choiceNames[setting.name]) : ['whitelist', 'computerids'].includes(setting.name) ? ['on', 'off'] : null)
  return (
    <li>
      <div><strong>{title}</strong>{setting.help && <small>{maybe(setting.help)}</small>}</div>
      {choices?.length === 2 && choices.includes('on') && choices.includes('off') ? (
        <button disabled={busy} onClick={() => void save(setting.value === 'on' ? 'off' : 'on')}>{setting.value === 'on' ? t('On. Turn off') : t('Off. Turn on')}</button>
      ) : choices ? (
        <select value={setting.value} disabled={busy} onChange={(e) => void save(e.target.value)} aria-label={title}>
          {choices.map((c) => <option key={c} value={c}>{choiceNames[setting.name]?.[c] ?? t(capital(c))}</option>)}
        </select>
      ) : (
        <form className="line" onSubmit={(e) => { e.preventDefault(); void save(value) }}>
          {setting.longest ? <textarea value={value} onChange={(e) => setValue(e.target.value)} aria-label={title} maxLength={setting.longest} rows={3} />
            : <input value={value} onChange={(e) => setValue(e.target.value)} aria-label={title} maxLength={500} />}
          <button disabled={busy || value === setting.value}>{t('Save')}</button>
        </form>
      )}
    </li>
  )
}

function Whitelist() {
  const { path } = useServer()
  const { ask, busy } = useCommands()
  const { data, error } = useData<Lists>(path + '/settings', 'settings')
  const { first, more } = useFirst(data?.allowed ?? [])
  return (
    <Panel title={t('Whitelist')} action={<button onClick={() => ask('whitelist.add')}>{t('Add by Steam ID')}</button>} note={t('These people can join while the whitelist is on. Staff can always join.')}>
      {!data ? <Loading error={error} /> : data.allowed.length === 0 ? <Empty>{t('Nobody is on the whitelist.')}</Empty> : (
        <><table>
          <tbody>
            {first.map((p) => (
              <tr key={p.steamId}>
                <td><PlayerLink {...p} /></td>
                <td className="actions"><button disabled={busy} onClick={() => ask('whitelist.remove', p)} aria-label={t('Remove {0}', p.name)}>{t('Remove')}</button></td>
              </tr>
            ))}
          </tbody>
        </table>{more}</>
      )}
    </Panel>
  )
}

