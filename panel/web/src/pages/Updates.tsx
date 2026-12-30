import { useEffect, useRef, useState } from 'react'
import { post } from '../api'
import { useAct, useFrame } from '../frame'
import { ago } from '../format'
import { useData } from '../live'
import { count, t } from '../texts'
import { Ask, Field, Loading, Panel } from '../ui'
import { useNow } from '../useNow'

type Mode = 'tell' | 'install' | 'off'
type State = {
  version: string
  newest: string | null
  isNew: boolean
  mode: Mode
  busy: string | null
  problem: string | null
  checkedAt: number | null
  /** Why this panel can't update itself. */
  unavailable: string | null
  notes: string | null
  /** The servers that restart along with the panel, and how many people are playing there. */
  servers: string[]
  players: number
}

/** The panel's own version. The addon comes with it. */
export function Updates({ onDone }: { onDone: () => void }) {
  const { open } = useFrame()
  const { busy, act } = useAct()
  const now = useNow()
  const { data, error, reload } = useData<State>('/panel/update')
  const isWorking = !!data?.busy

  // While it restarts there are no answers, so keep asking.
  useEffect(() => {
    if (!isWorking) return
    const timer = setInterval(reload, 1000)
    return () => clearInterval(timer)
  }, [isWorking, reload])

  // These pages belong to the old version.
  const first = useRef<string | null>(null)
  useEffect(() => {
    if (!data) return
    first.current ??= data.version
    if (first.current !== data.version) location.reload()
  }, [data])

  if (!data) return <Panel title={t('Updates')}><Loading error={error} /></Panel>
  if (data.unavailable) return <Panel title={t('Updates')} note={t('Version {0}. {1}', data.version, data.unavailable)} />
  if (data.busy) return <Panel title={t('Updates')} note={<span role="status">{t('{0}… This page comes back by itself.', error ? t('Restarting') : data.busy)}</span>} />

  const look = () => act(() => post('/panel/update/look')).then(() => {
    reload()
    onDone()
  })
  const choose = (mode: Mode) => act(() => post('/panel/update/mode', { mode }), t('Saved.')).then(() => {
    reload()
    onDone()
  })
  const update = () => open((close) => (
    <Ask title={t('Update Boxkeeper to {0}?', data.newest)} action={t('Update')} onClose={close} run={async () => {
      await post('/panel/update')
      reload()
    }}>
      {data.servers.length > 0
        ? <p>{t('The panel restarts, and with it the servers it runs: {0}.', data.servers.join(', '))} {data.players > 0 && <strong>{count(data.players, '1 player will be disconnected.', '{0} players will be disconnected.')} </strong>}{t('They start again by themselves, with the new addon.')}</p>
        : <p>{t('The panel restarts, which takes a few seconds.')}</p>}
      <p>{t("If the new version doesn't start, this one comes back.")}</p>
    </Ask>
  ))

  return (
    <Panel title={t('Updates')}
      note={data.isNew
        ? <>{t('Version {0} is out. This panel has {1}.', data.newest, data.version)} {data.notes && <a href={data.notes} target="_blank" rel="noreferrer">{t('What is new')}</a>}</>
        : <>{data.newest ? t('Version {0}, the newest there is.', data.version) : t('Version {0}.', data.version)}{data.checkedAt && <> {t('Last looked {0}.', ago(data.checkedAt, now))}</>}</>}
      action={<>
        <button disabled={busy} onClick={() => void look()}>{t('Look now')}</button>
        {data.isNew && <button className="primary" disabled={busy} onClick={update}>{t('Update')}</button>}
      </>}>
      {data.problem && <p className="error">{data.problem}</p>}
      <Field label={t('When there is a new version')} help={data.mode === 'install' ? t('It waits until nobody has played for five minutes on the servers that the panel runs.') : undefined}>
        <select value={data.mode} disabled={busy} onChange={(e) => void choose(e.target.value as Mode)}>
          <option value="tell">{t('Tell me')}</option>
          <option value="install">{t('Install it when nobody is playing')}</option>
          <option value="off">{t("Don't look for new versions")}</option>
        </select>
      </Field>
    </Panel>
  )
}

const hiddenKey = 'boxkeeper-hidden-update'

/** Tells an owner about a new version, until they have seen it. */
export function UpdateBanner({ version }: { version: string }) {
  const [hidden, setHidden] = useState(() => localStorage.getItem(hiddenKey))
  if (hidden === version) return null
  return (
    <div className="banner" role="status">
      <span>{t('Boxkeeper {0} is out.', version)}</span>
      <div className="row">
        <button className="quiet" onClick={() => {
          localStorage.setItem(hiddenKey, version)
          setHidden(version)
        }}>{t('Later')}</button>
        <a className="button" href="#/panel">{t('Update')}</a>
      </div>
    </div>
  )
}
