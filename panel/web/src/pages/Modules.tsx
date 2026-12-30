import { useRef } from 'react'
import { post, remove, type Outcome } from '../api'
import { useServer } from '../commands'
import { useAct, useFrame } from '../frame'
import { useData } from '../live'
import { t } from '../texts'
import { Ask, Empty, Loading, Panel } from '../ui'

type Module = {
  id: string
  name: string
  version: string | null
  author: string | null
  about: string | null
  isIncluded: boolean
  isOn: boolean
  /** The version that comes with this panel, if the server has another one. */
  newVersion: string | null
  /** How it is doing in the game. Null when the server hasn't started it yet. */
  state: 'on' | 'failed' | 'stopped' | null
  problem: string | null
}

const states = { on: t('On'), failed: t("Couldn't start"), stopped: t('Turned off after mistakes') }

/** Optional parts of the addon: the ones that come with Boxkeeper, and the ones that the owner added. */
export function ModulesPage() {
  const { path, server, command } = useServer()
  const { open } = useFrame()
  const { busy, act } = useAct()
  const { data, error, reload } = useData<{ modules: Module[]; canAdd: boolean }>(path + '/modules', 'settings', 'server')
  const place = path + '/modules'
  const change = (action: () => Promise<Outcome>) => void act(action).then(reload)
  const added = data?.modules.filter((m) => !m.isIncluded) ?? []

  const stateOf = (m: Module) => (m.state ? states[m.state] : server.status === 'online' ? t('Not loaded yet') : t('Starts with the server'))

  const list = (modules: Module[]) => (
    <ul className="settings">
      {modules.map((m) => (
        <li key={m.id}>
          <div>
            <strong>{t(m.name)}</strong> {m.isOn && !(m.isIncluded && m.state === 'on') && <span className={m.state === 'failed' || m.state === 'stopped' ? 'chip warn' : 'chip'}>{stateOf(m)}</span>}
            {m.about && <small>{t(m.about)}</small>}
            {!m.isIncluded && <small>{[m.version && t('Version {0}', m.version), m.author && t('by {0}', m.author)].filter(Boolean).join(', ')}</small>}
            {m.problem && <small className="error">{m.problem}</small>}
          </div>
          <div className="row">
            {m.newVersion && <button disabled={busy} onClick={() => change(() => post(`${place}/${m.id}`))} aria-label={t('Update {0}', m.name)}>{t('Update to {0}', m.newVersion)}</button>}
            {m.isIncluded ? (
              <button disabled={busy} onClick={() => change(() => (m.isOn ? remove(`${place}/${m.id}`) : post(`${place}/${m.id}`)))} aria-label={m.isOn ? t('Turn off {0}', t(m.name)) : t('Turn on {0}', t(m.name))}>{m.isOn ? t('On. Turn off') : t('Off. Turn on')}</button>
            ) : data?.canAdd && (
              <button disabled={busy} aria-label={t('Remove {0}', m.name)} onClick={() => open((close) => (
                <Ask title={t('Remove {0}?', m.name)} action={t('Remove')} danger run={() => remove<Outcome>(`${place}/${m.id}`).finally(reload)} onClose={close}><p>{t('Its settings and data stay on the server, in case you add it again.')}</p></Ask>
              ))}>{t('Remove')}</button>
            )}
          </div>
        </li>
      ))}
    </ul>
  )

  if (!data) return <Panel title={t('Modules')}><Loading error={error} /></Panel>
  return (
    <>
      <Panel title={t('Included modules')} note={<>{t('Extra features that you can turn on.')}{command('settings.set') && <> {t('Their settings appear on the {0}.', <a href={`#/${server.id}/settings`}>{t('Settings page')}</a>)}</>}</>}>
        {list(data.modules.filter((m) => m.isIncluded))}
      </Panel>
      <Panel title={t('Added modules')} action={data.canAdd && <button onClick={() => open((close) => <AddModule place={place} onDone={reload} onClose={close} />)}>{t('Add a module')}</button>}
        note={data.canAdd ? undefined : t("Only the panel's owner can add or remove these.")}>
        {added.length === 0 ? <Empty>{t('None yet. The guide "docs/modules.md" shows how to make one.')}</Empty> : list(added)}
      </Panel>
    </>
  )
}

/** The panel takes no more. It would cut the connection, which doesn't tell anyone why. */
const largest = 1024 * 1024

function AddModule({ place, onDone, onClose }: { place: string; onDone: () => void; onClose: () => void }) {
  const input = useRef<HTMLInputElement>(null)
  const add = async () => {
    const file = input.current!.files![0]
    if (file.size > largest) throw new Error(t('That file is too large for a module.'))
    return await post<Outcome>(place, file).finally(onDone)
  }
  return (
    <Ask title={t('Add a module')} action={t('Add')} run={add} onClose={onClose}>
      <p className="notice"><strong>{t('Only add modules from people you trust.')}</strong> {t('A module can do anything that Boxkeeper can: ban people, make someone an owner, and read private messages. Nothing holds it back.')}</p>
      <label>
        <span>{t('Zip file')}</span>
        <input ref={input} type="file" accept=".zip,application/zip" required data-first />
        <small>{t('With a module.json and a module.csx in it. It replaces an older version of the same module.')}</small>
      </label>
    </Ask>
  )
}
