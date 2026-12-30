import { useState, type ReactNode } from 'react'
import { post, type Actor } from '../api'
import { useFrame } from '../frame'
import { actorName, ago, duration, fullDate, when } from '../format'
import { useData } from '../live'
import { count, t } from '../texts'
import { Ask, Choices, Empty, Field, Loading, Panel, Switch } from '../ui'
import { useNow } from '../useNow'
import { usePages } from '../usePages'

type Appeal = {
  id: number
  steamId: string
  name: string
  text: string
  at: number
  state: 'open' | 'lifted' | 'shortened' | 'refused' | 'over'
  by: Actor | null
  answer: string | null
  answeredAt: number | null
  until: number | null
  /** The server, or the servers that share the ban. */
  where: string
  /** A server whose pages show more about the player. */
  home: string | null
  ban: { reason: string; by?: Actor | null; at: number; until: number; number: number; from?: string | null }
  isBanned: boolean
  /** Whether the person who is looking gave the ban, and whether the one who answered did. */
  isOwnBan: boolean
  wasOwnBan: boolean
  canShorten: boolean
  warnings: number
  kicks: number
  bans: number
  seconds: number
  /** How often they appealed before. */
  earlier: number
}

const AtOnce = 50

/** What banned players wrote, for staff who can end those bans. */
export function AppealsPage() {
  const [show, setShow] = useState<'open' | 'answered'>('open')
  return (
    <Panel title={t('Ban appeals')} note={t('Players only see the answer, and never who gave the ban or who answered.')}>
      <div className="filters"><Switch label={t('Which appeals')} value={show} onChange={setShow} options={[['open', t('Waiting')], ['answered', t('Finished')]]} /></div>
      {show === 'open' ? <Waiting /> : <Finished />}
    </Panel>
  )
}

function Waiting() {
  const { open } = useFrame()
  const { data, error } = useData<Appeal[]>('/appeals', 'appeals', 'bans', 'shared', 'ranks', 'others')
  if (!data) return <Loading error={error} />
  if (data.length === 0) return <Empty>{t('No appeals are waiting.')}</Empty>
  return (
    <ul className="reports">
      {data.map((a) => <Item key={a.id} appeal={a} action={<button className="primary" onClick={() => open((close) => <AnswerForm appeal={a} onClose={close} />)} aria-label={t('Answer {0}', a.name)}>{t('Answer')}</button>} />)}
    </ul>
  )
}

function Finished() {
  const { rows, error, busy, showOlder } = usePages<Appeal>('/appeals?answered=true', AtOnce, 'appeals')
  if (!rows) return <Loading error={error} />
  if (rows.length === 0) return <Empty>{t('No finished appeals yet.')}</Empty>
  return (
    <>
      <ul className="reports">{rows.map((a) => <Item key={a.id} appeal={a} />)}</ul>
      {showOlder && <button className="more" disabled={busy} onClick={showOlder}>{t('Show older')}</button>}
    </>
  )
}

function Item({ appeal: a, action }: { appeal: Appeal; action?: ReactNode }) {
  const now = useNow()
  const record = [
    a.seconds >= 3600 && count(Math.floor(a.seconds / 3600), 'played 1 hour', 'played {0} hours'),
    a.warnings > 0 && count(a.warnings, '1 warning', '{0} warnings'),
    a.kicks > 0 && count(a.kicks, '1 kick', '{0} kicks'),
    a.bans > 0 && count(a.bans, '1 ban', '{0} bans'),
    a.earlier > 0 && count(a.earlier, 'appealed once before', 'appealed {0} times before'),
  ].filter(Boolean)
  const who = <><strong>{a.name}</strong><small className="code">{a.steamId}</small></>
  return (
    <li>
      <div>
        <p className="note">{t('{0} · written {1}', a.where, <span title={fullDate(a.at)}>{ago(a.at, now)}</span>)}</p>
        {a.home ? <a className="player" href={`#/${a.home}/players/${a.steamId}`}>{who}</a> : who}
        <p className="quote">{a.text}</p>
        <p className="wrap">
          {t('Banned by {0} {1}.', actorName(a.ban.by), <span title={fullDate(a.ban.at)}>{ago(a.ban.at, now)}</span>)} {t('Reason: {0}', a.ban.reason)}
          {a.ban.number > 0 && <span className="chip">#{a.ban.number}</span>}{a.isOwnBan && <span className="chip warn">{t('You gave this ban')}</span>}
        </p>
        <p className="note">
          {a.ban.until === 0 ? t('It is permanent.') : a.isBanned ? t('Ends {0}.', <span title={fullDate(a.ban.until)}>{when(a.ban.until, now)}</span>) : t('It is over.')}
          {record.length > 0 && <> {t('Record: {0}.', record.join(', '))}</>}
        </p>
        {a.state === 'over' && <p>{t('The ban ended before anyone answered.')}</p>}
        {a.by && (
          <p className="wrap">
            {a.state === 'lifted' ? t('{0} lifted the ban', actorName(a.by)) : a.state === 'shortened' ? t('{0} shortened the ban', actorName(a.by)) : t('{0} said no', actorName(a.by))}
            {a.answeredAt && <> <small className="inline" title={fullDate(a.answeredAt)}>{ago(a.answeredAt, now)}</small></>}{a.answer && <>: {a.answer}</>}
            {a.wasOwnBan && <span className="chip warn">{t('gave the ban too')}</span>}{a.state === 'lifted' && a.isBanned && <span className="chip warn">{t('not on every server yet')}</span>}
          </p>
        )}
      </div>
      {action && <div className="row">{action}</div>}
    </li>
  )
}

const lengths = [1440, 4320, 10080, 20160, 43200, 129600]

function AnswerForm({ appeal, onClose }: { appeal: Appeal; onClose: () => void }) {
  const now = useNow()
  const [action, setAction] = useState<'lift' | 'shorten' | 'refuse' | ''>('')
  const [text, setText] = useState('')
  const left = appeal.ban.until === 0 ? Infinity : (appeal.ban.until - now) / 60
  const options = lengths.filter((l) => l < left).map((l): [string, number] => [l % 43200 === 0 ? count(l / 1440, '1 day', '{0} days') : duration(l), l])
  const [minutes, setMinutes] = useState(options[0]?.[1] ?? 0)
  return (
    <Ask title={t('Answer {0}', appeal.name)} action={t('Answer')} valid={action !== ''} onClose={onClose}
      run={async () => (await post<{ message: string }>(`/appeals/${appeal.id}`, { action, minutes: action === 'shorten' ? minutes : null, text })).message}>
      {appeal.isOwnBan && <p className="notice">{t('You gave this ban yourself. It is fairer if someone else decides.')}</p>}
      <Choices legend={t('What happens to the ban')} value={action} onChange={setAction} options={[
        [t('Lift it'), 'lift'], ...(appeal.canShorten && options.length > 0 ? [[t('Shorten it'), 'shorten'] as [string, 'shorten']] : []), [t('Leave it'), 'refuse'],
      ]} />
      {action === 'shorten' && <Choices legend={t('From now, it lasts another')} options={options} value={minutes} onChange={setMinutes} />}
      <Field label={t('Answer')} optional help={t('{0} will see this, but not who wrote it.', appeal.name)}><textarea value={text} onChange={(e) => setText(e.target.value)} rows={4} maxLength={500} /></Field>
    </Ask>
  )
}
