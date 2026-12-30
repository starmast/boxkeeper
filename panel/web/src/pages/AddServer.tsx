import { useState } from 'react'
import { post } from '../api'
import { HostFields, HostKindChoice, newHost, PluginSteps, toRequest, type Findings, type Host } from '../host'
import { useData } from '../live'
import { t } from '../texts'
import { Check, Field, Loading, useRun, useSubmit } from '../ui'

type Suggestion = { existing: string | null; fresh: string }

export function AddServer({ first, onAdded }: { first: boolean; onAdded: (id: string) => void }) {
  const { data, error } = useData<Suggestion>('/servers/suggest')
  const [kind, setKind] = useState<'existing' | 'new' | 'rented' | null>(null)
  return (
    <section className="card add">
      <h1>{first ? t('Welcome. Which server should Boxkeeper look after?') : t('Add a server')}</h1>
      <div className="options">
        <button aria-pressed={kind === 'existing'} onClick={() => setKind('existing')}><strong>{t('A server that is already on this computer')}</strong><small>{data?.existing ? t('Found one in {0}', data.existing) : t('Choose its folder.')}</small></button>
        <button aria-pressed={kind === 'new'} onClick={() => setKind('new')}><strong>{t('A new server')}</strong><small>{t('Boxkeeper downloads and sets it up. Needs about 10 GB.')}</small></button>
        <button aria-pressed={kind === 'rented'} onClick={() => setKind('rented')}><strong>{t('A rented server')}</strong><small>{t('At a game host, through its panel or its files.')}</small></button>
      </div>
      {kind === 'rented' && <RentedForm onAdded={onAdded} />}
      {kind && kind !== 'rented' && (data ? <ServerForm key={kind} install={kind === 'new'} folder={kind === 'new' ? data.fresh : (data.existing ?? '')} onAdded={onAdded} /> : <Loading error={error} />)}
    </section>
  )
}

/** First connects to the host, then asks about whatever couldn't be found out there. */
function RentedForm({ onAdded }: { onAdded: (id: string) => void }) {
  const [host, setHost] = useState<Host>(newHost)
  const [found, setFound] = useState<Findings | null>(null)
  const set = (change: Partial<Host>) => {
    setHost({ ...host, ...change })
    setFound(null)
  }
  const look = async (serverId: string) => setFound(await post<Findings>('/servers/look', { ...toRequest(host), serverId }))
  const connect = useSubmit(() => look(''))
  const choose = useRun()

  if (host.kind === 'plugin')
    return (
      <>
        <HostKindChoice value={host.kind} onChange={(kind) => set({ kind })} />
        <PluginForm onAdded={onAdded} />
      </>
    )
  return (
    <>
      <form onSubmit={connect.submit}>
        <HostKindChoice value={host.kind} onChange={(kind) => set({ kind })} />
        <HostFields key={host.kind} host={host} set={set} />
        {connect.error}
        {!found && <div className="row"><button className="primary" disabled={connect.busy}>{connect.busy ? t('Connecting…') : t('Connect')}</button></div>}
      </form>
      {found && found.servers.length > 0 && (
        <fieldset disabled={choose.busy}>
          <legend>{t('Which server?')}</legend>
          <div className="options">
            {found.servers.map((s) => <button key={s.id} type="button" onClick={() => void choose.run(() => look(s.id))}><strong>{s.name}</strong><small>{[s.node, s.id].filter(Boolean).join(' · ')}</small></button>)}
          </div>
          {choose.error}
        </fieldset>
      )}
      {found && found.servers.length === 0 && <FoundForm key={found.serverId} host={host} found={found} onAdded={onAdded} />}
    </>
  )
}

/** Nothing to connect to here: the server calls the panel, once its owner has set that up. */
function PluginForm({ onAdded }: { onAdded: (id: string) => void }) {
  const [name, setName] = useState('')
  const [game, setGame] = useState('facepunch.sandbox')
  const [added, setAdded] = useState<string | null>(null)
  const { busy, error, submit } = useSubmit(async () => setAdded((await post<{ id: string }>('/servers', { name, game, host: { kind: 'plugin' } })).id))
  if (added)
    return (
      <>
        <p role="status">{t("Added. Three steps on the server are left. You can also find them later in this server's settings.")}</p>
        <PluginSteps server={added} game={game} />
        <div className="row"><button className="primary" onClick={() => onAdded(added)}>{t('Go to the server')}</button></div>
      </>
    )
  return (
    <form onSubmit={submit}>
      <div className="columns">
        <Field label={t('Server name')} help={t('Only used in this panel.')}><input value={name} onChange={(e) => setName(e.target.value)} maxLength={100} placeholder={t('My rented server')} required /></Field>
        <Field label={t('Gamemode')} help={t('Sandbox, or a gamemode whose source you have.')}><input className="code" value={game} onChange={(e) => setGame(e.target.value)} spellCheck={false} required /></Field>
      </div>
      {error}
      <div className="row"><button className="primary" disabled={busy}>{t('Add server')}</button></div>
    </form>
  )
}

/** Only Sandbox's own files are on every server. Other gamemodes get the addon from the Workshop. */
const canBringAddon = (game: string) => game === 'facepunch.sandbox'

function AddonCheck({ on, onChange }: { on: boolean; onChange: (on: boolean) => void }) {
  return <Check label={t('Put the Boxkeeper addon on the server')} help={t("It goes into Sandbox's files there. If the server is running, stop it first.")} checked={on} onChange={onChange} />
}

function FoundForm({ host, found, onAdded }: { host: Host; found: Findings; onAdded: (id: string) => void }) {
  const [name, setName] = useState(found.name ?? '')
  const [game, setGame] = useState('facepunch.sandbox')
  const [folder, setFolder] = useState(found.folder ?? host.folder)
  const [addon, setAddon] = useState(!found.hasAddon)
  const { busy, error, submit } = useSubmit(async () => {
    const { id } = await post<{ id: string }>('/servers', { name, game, addon: addon && canBringAddon(game), host: { ...toRequest(host), serverId: found.serverId, fingerprint: found.fingerprint, folder } })
    onAdded(id)
  })
  return (
    <form onSubmit={submit}>
      <p role="status">
        {found.folder === null
          ? t('Connected, but there is no s&box server where Boxkeeper looked. Enter the folder that has sbox-server in it.')
          : found.hasAddon
            ? t('Connected. The Boxkeeper addon is already there.')
            : t("Connected. The Boxkeeper addon hasn't run on this server yet.")}
      </p>
      {found.fingerprint && <p className="note">{t("The file server's key is {0}. Boxkeeper stops if it is ever another one. If your host shows its key somewhere, compare them.", <span className="code">{found.fingerprint}</span>)}</p>}
      <div className="columns">
        <Field label={t('Server name')} help={t('Only used in this panel.')}><input value={name} onChange={(e) => setName(e.target.value)} maxLength={100} placeholder={t('My rented server')} autoFocus required /></Field>
        <Field label={t('Gamemode')}><input className="code" value={game} onChange={(e) => setGame(e.target.value)} spellCheck={false} required /></Field>
        <Field label={t('Folder')} optional help={t('Empty is the top folder.')}><input className="code" value={folder} onChange={(e) => setFolder(e.target.value)} spellCheck={false} /></Field>
      </div>
      {canBringAddon(game) && <AddonCheck on={addon} onChange={setAddon} />}
      {error}
      <div className="row"><button className="primary" disabled={busy}>{t('Add server')}</button></div>
    </form>
  )
}

function ServerForm({ install, folder: suggested, onAdded }: { install: boolean; folder: string; onAdded: (id: string) => void }) {
  const [folder, setFolder] = useState(suggested)
  const [name, setName] = useState('')
  const [game, setGame] = useState('facepunch.sandbox')
  const [map, setMap] = useState('facepunch.flatgrass')
  const [addon, setAddon] = useState(true)
  const { busy, error, submit } = useSubmit(async () => {
    const { id } = await post<{ id: string }>('/servers', { folder, install, name, game, map, addon: addon && canBringAddon(game) })
    onAdded(id)
  })
  return (
    <form onSubmit={submit}>
      <Field label={t('Server name')} help={t('Players see this in the server list.')}><input value={name} onChange={(e) => setName(e.target.value)} maxLength={100} placeholder={t('My Boxkeeper server')} autoFocus required /></Field>
      <Field label={t('Folder')} help={install ? t('A new or empty folder.') : t('The folder that contains sbox-server.')}><input className="code" value={folder} onChange={(e) => setFolder(e.target.value)} spellCheck={false} required /></Field>
      <div className="columns">
        <Field label={t('Gamemode')}><input className="code" value={game} onChange={(e) => setGame(e.target.value)} spellCheck={false} required /></Field>
        <Field label={t('Map')} optional><input className="code" value={map} onChange={(e) => setMap(e.target.value)} spellCheck={false} /></Field>
      </div>
      {!install && canBringAddon(game) && <AddonCheck on={addon} onChange={setAddon} />}
      {error}
      <div className="row"><button className="primary" disabled={busy}>{install ? t('Download and set up') : t('Add server')}</button></div>
    </form>
  )
}
