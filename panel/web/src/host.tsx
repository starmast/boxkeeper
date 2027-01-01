import { save, type HostKind } from './api'
import { t } from './texts'
import { Check, Choices, Field, useRun } from './ui'

/** How to reach a server at a game host. The secret is an API key or a password. */
export type Host = {
  kind: HostKind
  address: string
  port: string
  user: string
  secret: string
  serverId: string
  folder: string
  fingerprint: string
  allowPlain: boolean
}

/** What a first look at a host found. */
export type Findings = {
  servers: { id: string; name: string; node: string | null }[]
  serverId: string
  name: string | null
  folder: string | null
  fingerprint: string
  hasAddon: boolean
}

export const newHost: Host = { kind: 'pterodactyl', address: '', port: '', user: '', secret: '', serverId: '', folder: '', fingerprint: '', allowPlain: false }

export const hostKinds: [string, HostKind][] = [[t('Host’s panel'), 'pterodactyl'], ['SFTP', 'sftp'], ['FTP', 'ftp'], [t('Plugin'), 'plugin']]

/** Hosts often show an address like sftp://node1.example.com:2022, so take that apart. */
export function toRequest(host: Host) {
  const parts = host.kind === 'pterodactyl' ? null : /^(?:s?ftps?:\/\/)?(?:[^@/]*@)?([^:/@]+)(?::(\d+))?\/?$/i.exec(host.address.trim())
  return { ...host, address: parts?.[1] ?? host.address, port: Number(parts?.[2] ?? host.port) }
}

export function HostKindChoice({ value, onChange }: { value: HostKind; onChange: (kind: HostKind) => void }) {
  return (
    <div>
      <Choices legend={t('How does your host let you in?')} options={hostKinds} value={value} onChange={onChange} />
      <small>{{
        pterodactyl: t('Best choice if you manage the server on a Pterodactyl or Pelican panel. Gives you the console, and buttons to start and stop.'),
        sftp: t('Works with nearly every host. Bans, ranks, reports and backups work, but the console and the start and stop buttons stay at your host.'),
        ftp: t('Like SFTP, but older and slower. Choose SFTP if your host has both.'),
        plugin: t('For when nothing else works. The server calls this panel by itself. You put a small program in its files.'),
      }[value]}</small>
    </div>
  )
}

/** What an owner has to do on the server. Each download has a new key in it, which ends the old one. */
export function PluginSteps({ server, game }: { server: string; game: string }) {
  const { busy, error, run } = useRun()
  return (
    <ol className="steps">
      <li>
        <p>{t('Download the plugin. The key of this server is in it, so keep it to yourself.')}</p>
        <button type="button" disabled={busy} onClick={() => void run(() => save(`/servers/${server}/plugin`, 'POST'))}>{t('Download the plugin')}</button>
        {error}
      </li>
      <li>
        <p>{t("Unpack it in the server's folder, the one with sbox-server in it. Its files go into the folders {0} and {1} there.", <span className="code">mounts</span>, <span className="code">data</span>)}</p>
        <small>{t('This one is for the gamemode {0}. If you change that later, download the plugin again.', <span className="code">{game}</span>)}</small>
      </li>
      <li><p>{t('Restart the server.')}</p></li>
    </ol>
  )
}

export function HostFields({ host, set, isSaved }: { host: Host; set: (change: Partial<Host>) => void; isSaved?: boolean }) {
  const secret = (
    <input className="code" type="password" value={host.secret} onChange={(e) => set({ secret: e.target.value })} autoComplete="off" spellCheck={false} maxLength={500}
      required={!isSaved} placeholder={isSaved ? t('Not changed') : undefined} />
  )
  if (host.kind === 'pterodactyl')
    return (
      <>
        <Field label={t("Address of the host's panel")} help={t('Where you manage the server in your browser.')}><input className="code" value={host.address} onChange={(e) => set({ address: e.target.value })} spellCheck={false} placeholder={'https://panel.example.com'} required /></Field>
        <Field label={t('API key')} help={t("In the host's panel, open your account, then API credentials, and make a key. It starts with ptlc_ or pacc_. Boxkeeper keeps it encrypted.")}>{secret}</Field>
      </>
    )
  return (
    <>
      <div className="columns">
        <Field label={t('Address')} help={t('Your host shows it with the file access details.')}><input className="code" value={host.address} onChange={(e) => set({ address: e.target.value })} spellCheck={false} placeholder={'node1.example.com'} required /></Field>
        <Field label={t('Port')} optional help={host.kind === 'sftp' ? t('Often 22 or 2022.') : t('Usually 21.')}><input type="number" min={1} max={65535} value={host.port} onChange={(e) => set({ port: e.target.value })} /></Field>
        <Field label={t('Username')}><input className="code" value={host.user} onChange={(e) => set({ user: e.target.value })} autoComplete="off" spellCheck={false} required /></Field>
        <Field label={t('Password')}>{secret}</Field>
      </div>
      {host.kind === 'ftp' && <Check label={t('Connect without encryption')} help={t('Only if nothing else works. Anyone on the way to the host can read the password and change what is sent, such as bans and ranks.')} checked={host.allowPlain} onChange={(allowPlain) => set({ allowPlain })} />}
    </>
  )
}
