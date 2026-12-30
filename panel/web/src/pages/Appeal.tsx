import { useCallback, useEffect, useState } from 'react'
import { get, post } from '../api'
import { ago, fullDate, when } from '../format'
import icon from '../icon.svg'
import { firstNotice } from '../notice'
import { count, listed, t } from '../texts'
import { Empty, Field, LanguageChoice, Loading, useSubmit } from '../ui'
import { useNow } from '../useNow'

type Written = { text: string; at: number; state: 'open' | 'lifted' | 'shortened' | 'refused' | 'over'; answer: string | null; answeredAt: number | null; until: number | null }
type Ban = { place: string; at: number; servers: string[]; reason: string; until: number; number: number; appeal: Written | null; /** Null while the last one has no answer. */ nextAt: number | null; canWrite: boolean }
type Own = {
  isOn: boolean
  /** Null for someone who isn't signed in with Steam. */
  steamId?: string | null
  /** How long a text can be. */
  most: number
  bans: Ban[]
  /** Answers about bans that are over. */
  past: { servers: string[]; reason: string; number: number; appeal: Written }[]
}

/** The page for banned players, at /appeal. It is all that someone without a rank can use here. */
export function AppealPage() {
  const now = useNow()
  const [own, setOwn] = useState<Own>()
  const [error, setError] = useState<string>()
  const load = useCallback(() => get<Own>('/appeal').then((data) => {
    setOwn(data)
    setError(undefined)
  }, (e: Error) => setError(e.message)), [])
  useEffect(() => void load(), [load])
  useEffect(() => {
    document.title = t('Appeal a ban')
  }, [])

  const isSignedIn = !!own?.steamId
  return (
    <>
      {firstNotice && <div className="banner" role="status"><span>{firstNotice}</span></div>}
      <main className="public">
        <div className="title">
          <div className="row"><img src={icon} alt="" width={32} height={32} /><h1>{t('Appeal a ban')}</h1></div>
          {isSignedIn && <button onClick={() => void post('/logout').then(load)}>{t('Sign out')}</button>}
        </div>
        {!own || error ? <section className="card"><Loading error={error} /></section>
          : !own.isOn ? <section className="card"><Empty>{t("Bans can't be appealed here.")}</Empty></section>
          : !isSignedIn ? (
            <section className="card add">
              <p>{t('Sign in with the Steam account that is banned. You can then see your bans, and write to the staff.')}</p>
              <div><a className="button primary" href="/api/auth/steam?appeal=true">{t('Sign in with Steam')}</a></div>
              <small>{t('The sign-in happens at Steam. This page only learns your Steam ID.')}</small>
            </section>
          ) : (
            <>
              {own.bans.length === 0 && <section className="card"><Empty>{t('This Steam account has no ban here.')}</Empty><p className="note code">{own.steamId}</p></section>}
              {own.bans.map((ban) => <OwnBan key={`${ban.place}/${ban.at}`} ban={ban} most={own.most} onDone={load} />)}
              {own.past.map((p) => (
                <section key={`${p.number}/${p.appeal.at}`} className="card add">
                  <h2>{t('Your ban on {0} is over', listed(p.servers))}</h2>
                  <p className="note">{t('Reason: {0}', p.reason)}</p>
                  <Answered written={p.appeal} now={now} isOver />
                </section>
              ))}
            </>
          )}
      </main>
      <footer className="public"><LanguageChoice /></footer>
    </>
  )
}

function OwnBan({ ban, most, onDone }: { ban: Ban; most: number; onDone: () => Promise<void> }) {
  const now = useNow()
  const [text, setText] = useState('')
  const { busy, error, submit } = useSubmit(async () => {
    await post('/appeal', { place: ban.place, at: ban.at, text })
    setText('')
    await onDone()
  })
  return (
    <section className="card add">
      <div>
        <h2>{t('Banned on {0}', listed(ban.servers))}{ban.number > 0 && <span className="chip">#{ban.number}</span>}</h2>
        <p className="wrap">{t('Reason: {0}', ban.reason)}</p>
        <p className="note">{t('Since {0}.', fullDate(ban.at))} {ban.until === 0 ? t('It is permanent.') : t('It ends on {0}.', fullDate(ban.until))}</p>
      </div>
      {ban.appeal && <Answered written={ban.appeal} now={now} />}
      {ban.canWrite ? (
        <form onSubmit={submit}>
          <Field label={ban.appeal ? t('Write again') : t('Why should this ban end?')} help={t('Say what happened, honestly. You can write once, and then wait for the answer.')}>
            <textarea value={text} onChange={(e) => setText(e.target.value)} rows={7} maxLength={most} required />
          </Field>
          {error}
          <div className="row">
            <button className="primary" disabled={busy || !text.trim()}>{busy ? t('One moment…') : t('Send')}</button>
            <small>{count(most - text.length, '1 character left', '{0} characters left')}</small>
          </div>
        </form>
      ) : ban.nextAt && <p className="note">{t('You can write again {0}.', <span title={fullDate(ban.nextAt)}>{when(ban.nextAt, now)}</span>)}</p>}
    </section>
  )
}

function Answered({ written, now, isOver }: { written: Written; now: number; isOver?: boolean }) {
  const { state, answeredAt, until } = written
  return (
    <div>
      <p className="note">{t('You wrote {0}:', <span title={fullDate(written.at)}>{ago(written.at, now)}</span>)}</p>
      <p className="quote">{written.text}</p>
      <p>
        <strong>
          {state === 'open' ? t('Staff have not answered yet.')
            : state === 'lifted' ? (isOver ? t('Staff lifted the ban.') : t('Staff lifted the ban. It can take a while until every server knows.'))
            : state === 'shortened' && until ? t('Staff shortened the ban. It ends on {0}.', fullDate(until))
            : state === 'refused' ? t('Staff said no.') : t('The ban ended before anyone answered.')}
        </strong>
        {answeredAt && <small title={fullDate(answeredAt)}>{ago(answeredAt, now)}</small>}
      </p>
      {written.answer && <p className="quote">{written.answer}</p>}
    </div>
  )
}
