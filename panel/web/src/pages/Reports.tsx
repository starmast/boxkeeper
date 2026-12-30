import { useState } from 'react'
import type { Report } from '../api'
import { useCommands, useServer } from '../commands'
import { useFrame } from '../frame'
import { actorName, ago, fullDate } from '../format'
import { useData } from '../live'
import { t } from '../texts'
import { Ask, Empty, Field, Loading, Panel, Switch, useFirst } from '../ui'
import { useNow } from '../useNow'
import { PlayerLink } from './Players'

export function ReportsPage() {
  const { path } = useServer()
  const { now: send, busy, send: post } = useCommands()
  const { open } = useFrame()
  const now = useNow()
  const [show, setShow] = useState<'open' | 'closed'>('open')
  const { data, error } = useData<Report[]>(path + '/reports', 'reports')
  const shown = (data ?? []).filter((r) => (r.state === 'closed') === (show === 'closed'))
  const { first, more } = useFirst(shown)
  return (
    <Panel title={t('Reports')}>
      <div className="filters"><Switch label={t('Which reports')} value={show} onChange={setShow} options={[['open', t('Waiting')], ['closed', t('Finished')]]} /></div>
      {!data ? <Loading error={error} /> : shown.length === 0 ? <Empty>{show === 'open' ? t('No reports are waiting.') : t('No finished reports yet.')}</Empty> : (
        <><ul className="reports">
          {first.map((r) => (
            <li key={r.number}>
              <div>
                <p className="note">{t('#{0} · {1} reported {2}', r.number, actorName(r.from), <span title={fullDate(r.at)}>{ago(r.at, now)}</span>)}</p>
                <PlayerLink steamId={r.steamId} name={r.name} />
                <p className="wrap">{r.text}</p>
                {r.staff && <p className="note">{r.state === 'closed' ? t('Finished') : t('Being handled')} {t('by {0}', actorName(r.staff))}{r.answer && <>: {r.answer}</>}</p>}
              </div>
              {r.state !== 'closed' && (
                <div className="row">
                  {r.state === 'open' && <button disabled={busy} onClick={() => void send('report.claim', { number: r.number })}>{t("I'll handle it")}</button>}
                  <button className="primary" disabled={busy} onClick={() => open((close) => <Finish report={r} send={(text) => post('report.close', { number: r.number, text })} onClose={close} />)}>{t('Finish')}</button>
                </div>
              )}
            </li>
          ))}
        </ul>{more}</>
      )}
    </Panel>
  )
}

function Finish({ report, send, onClose }: { report: Report; send: (text: string) => ReturnType<ReturnType<typeof useCommands>['send']>; onClose: () => void }) {
  const [text, setText] = useState('')
  return (
    <Ask title={t('Finish report #{0}', report.number)} action={t('Finish')} run={() => send(text)} onClose={onClose}>
      <Field label={t('Answer')} optional help={t('{0} will see this.', actorName(report.from))}><input value={text} onChange={(e) => setText(e.target.value)} maxLength={200} data-first /></Field>
    </Ask>
  )
}
