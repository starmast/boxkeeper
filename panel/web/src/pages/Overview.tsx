import { useState } from 'react'
import { post, remove, type Activity, type Waiting } from '../api'
import { Charts } from '../charts'
import { useCommands, useServer } from '../commands'
import { DebugLogs } from '../debug'
import { useAct, useFrame } from '../frame'
import { actorName, ago, fullDate, lasting } from '../format'
import { useData } from '../live'
import { count, t } from '../texts'
import { Ask, Empty, Panel } from '../ui'
import { useNow } from '../useNow'
import { ActivityList } from './Activity'
import { OnlineTable } from './Players'
import { useServerUpdate } from './Settings'

export const statusText = { online: t('Online'), starting: t('Starting'), unprotected: t('Addon not working'), outdated: t('Needs an update'), unreachable: t("Can't be reached"), offline: t('Offline') }

export function Overview() {
  const { server, path, command } = useServer()
  const { data: activity = [] } = useData<Activity[]>(server.canReadLog ? path + '/activity' : null, 'activity')
  return (
    <>
      <ServerCard />
      <WaitingList />
      <Panel title={t('Playing now')} action={<a href={`#/${server.id}/players`}>{t('All players')}</a>}><OnlineTable /></Panel>
      {command('announce') && server.status === 'online' && <Announce />}
      <FromModules />
      <Charts />
      {server.canReadLog && (
        <Panel title={t('Latest activity')} action={<a href={`#/${server.id}/activity`}>{t('See all')}</a>}>
          {activity.length === 0 ? <Empty>{t('Nothing has happened yet.')}</Empty> : <ActivityList activity={activity.slice(0, 8)} />}
        </Panel>
      )}
    </>
  )
}

function ServerCard() {
  const { server, path, can, session } = useServer()
  const { open } = useFrame()
  const { busy, act } = useAct()
  const now = useNow()
  const playing = server.players.length
  const locked = busy || server.busy !== null
  const update = useServerUpdate()

  const leave = (action: 'stop' | 'restart') => {
    const run = () => post(`${path}/${action}`)
    if (playing === 0) return void act(run)
    open((close) => (
      <Ask title={action === 'stop' ? t('Stop the server?') : t('Restart the server?')} action={action === 'stop' ? t('Stop') : t('Restart')} danger run={run} onClose={close}>
        <p>{count(playing, '1 player will be disconnected.', '{0} players will be disconnected.')}</p>
      </Ask>
    ))
  }

  const facts = [
    server.map,
    server.status === 'online' && (server.maxPlayers ? count(server.maxPlayers, '{1} of 1 player', '{1} of {0} players', playing) : t('Getting ready')),
    server.startedAt && t('running for {0}', lasting(now - server.startedAt)),
    (server.status === 'offline' || server.status === 'unreachable') && server.lastHeard && t('last seen {0}', ago(server.lastHeard, now)),
  ].filter(Boolean)

  return (
    <section className="card server">
      <div>
        <h1>{server.name}</h1>
        <p><span className={`status ${server.status}`}>{server.status === 'offline' && !server.canPower ? t('Not answering') : statusText[server.status]}</span> {facts.join(' · ')}</p>
        {server.busy && <p role="status">{server.busy}…</p>}
        {server.problem && <p className="error">{server.problem}</p>}
        {server.problem && session.panelOwner && <DebugLogs server={server.id} />}
        {server.needsRestart && !server.busy && <p>{t('Some settings changed. They start working after a restart.')}</p>}
        {server.newVersion && !server.busy && <p>{t("There is a new version of the game server. Until it is installed, players with the newest game can't join.")}{server.autoUpdate && <> {t('The panel installs it when nobody is playing.')}</>}</p>}
        {server.addonIsOld && !server.busy && can('panel.server') && <p>{t('The Boxkeeper addon on this server is older than the panel. {0}.', <a href={`#/${server.id}/settings`}>{t('Update it in the settings')}</a>)}</p>}
      </div>
      {can('panel.server') && server.canPower && (
        <div className="row">
          {server.newVersion && <button className="primary" disabled={locked} onClick={update}>{t('Update')}</button>}
          {server.startedHere && <button disabled={locked} onClick={() => leave('restart')}>{t('Restart')}</button>}
          {server.startedHere && <button disabled={locked} onClick={() => leave('stop')}>{t('Stop')}</button>}
          {!server.startedHere && server.status === 'offline' && <button className="primary" disabled={locked} onClick={() => void act(() => post(path + '/start'))}>{t('Start server')}</button>}
        </div>
      )}
    </section>
  )
}

/** What people asked for while the panel couldn't reach the server. There is nothing to show most of the time. */
function WaitingList() {
  const { path } = useServer()
  const { busy, act } = useAct()
  const now = useNow()
  const { data: waiting = [] } = useData<Waiting[]>(path + '/waiting', 'waiting', 'ranks')
  if (waiting.length === 0) return null
  return (
    <Panel title={t('Waiting to be sent')} note={t('The panel saved these and sends them as soon as it can reach the server. They are dropped after a week.')}>
      <ul className="reports">
        {waiting.map((w) => (
          <li key={w.id}>
            <div>
              <strong>{w.what}</strong>
              {w.reason && <p className="wrap">{w.reason}</p>}
              <p className="note">{actorName(w.by)}, <span title={fullDate(w.at)}>{ago(w.at, now)}</span></p>
            </div>
            {w.canCancel && <button disabled={busy} onClick={() => void act(() => remove(`${path}/waiting/${w.id}`), t('Cancelled.'))} aria-label={t('Cancel: {0}', w.what)}>{t('Cancel')}</button>}
          </li>
        ))}
      </ul>
    </Panel>
  )
}

/** What modules let staff do that isn't about one player. That has its place on the player's page. */
function FromModules() {
  const { server } = useServer()
  const { ask } = useCommands()
  const commands = server.commands.filter((c) => c.type.startsWith('module.') && !c.takes.startsWith('player'))
  if (commands.length === 0 || server.status !== 'online') return null
  const nameOf = (type: string) => type.split('.').at(-1)!.replace(/^./, (c) => c.toUpperCase())
  return (
    <Panel title={t('From modules')}>
      <div className="row wrap-row">{commands.map((c) => <button key={c.type} title={c.help ?? undefined} onClick={() => ask(c.type)}>{c.title ?? nameOf(c.type)}</button>)}</div>
    </Panel>
  )
}

function Announce() {
  const { now, busy } = useCommands()
  const [text, setText] = useState('')
  return (
    <Panel title={t('Tell everyone')}>
      <form className="line" onSubmit={(e) => { e.preventDefault(); void now('announce', { text }).then((ok) => ok && setText('')) }}>
        <input value={text} onChange={(e) => setText(e.target.value)} maxLength={200} aria-label={t('Message')} placeholder={t("Appears on every player's screen")} required />
        <button disabled={busy || !text.trim()}>{t('Send')}</button>
      </form>
    </Panel>
  )
}
