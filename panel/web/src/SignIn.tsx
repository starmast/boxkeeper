import { useState, type ReactNode } from 'react'
import { post } from './api'
import icon from './icon.svg'
import { t } from './texts'
import { LanguageChoice, useSubmit } from './ui'

type Done = { onDone: () => Promise<void> }

function Card({ title, children }: { title: string; children: ReactNode }) {
  return (
    <main className="center">
      <section className="card narrow">
        <img src={icon} alt="" width={40} height={40} />
        <h1>{title}</h1>
        {children}
      </section>
      <LanguageChoice />
    </main>
  )
}

const codeFromAddress = new URLSearchParams(location.hash.slice(1)).get('setup') ?? ''

export function Setup({ onDone }: Done) {
  const [code, setCode] = useState(codeFromAddress)
  const [checked, setChecked] = useState(false)
  const [password, setPassword] = useState('')
  const [again, setAgain] = useState('')

  const check = useSubmit(async () => {
    await post('/setup/check', { code })
    setChecked(true)
  })
  const finish = useSubmit(async () => {
    if (password !== again) throw new Error(t("The two passwords don't match."))
    await post('/setup', { code, password })
    history.replaceState(null, '', '/')
    await onDone()
  })

  if (!checked)
    return (
      <Card title={t('Set up Boxkeeper')}>
        <form key="code" onSubmit={check.submit}>
          <p>{t('Enter the setup code shown in the Boxkeeper window. It proves this is your panel.')}</p>
          <label>
            {t('Setup code')}
            <input value={code} onChange={(e) => setCode(e.target.value)} autoComplete="off" spellCheck={false} required autoFocus className="code" />
          </label>
          {check.error}
          <button className="primary" disabled={check.busy}>{t('Continue')}</button>
        </form>
      </Card>
    )

  return (
    <Card title={t('Choose a recovery password')}>
      <form key="password" onSubmit={finish.submit}>
        <p>{t("It gets you in when Steam sign-in isn't possible. Keep it somewhere safe.")}</p>
        <label>
          {t('Recovery password')}
          <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} minLength={10} autoComplete="new-password" required autoFocus />
          <small>{t('At least 10 characters.')}</small>
        </label>
        <label>
          {t('Recovery password again')}
          <input type="password" value={again} onChange={(e) => setAgain(e.target.value)} autoComplete="new-password" required />
        </label>
        {finish.error}
        <button className="primary" disabled={finish.busy}>{t('Continue')}</button>
      </form>
    </Card>
  )
}

const AppealLink = () => <p className="note">{t('Are you banned from a server here?')} <a href="/appeal">{t('Appeal the ban')}</a></p>

export function SignIn({ appeals, onDone }: Done & { appeals: boolean }) {
  const [password, setPassword] = useState('')
  const form = useSubmit(async () => {
    await post('/login', { password })
    await onDone()
  })
  return (
    <Card title={t('Sign in to Boxkeeper')}>
      <a className="button primary" href="/api/auth/steam">{t('Sign in with Steam')}</a>
      <details>
        <summary>{t('Use the recovery password')}</summary>
        <form onSubmit={form.submit}>
          <label>
            {t('Recovery password')}
            <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="current-password" required />
          </label>
          {form.error}
          <button disabled={form.busy}>{t('Sign in')}</button>
        </form>
      </details>
      {appeals && <AppealLink />}
    </Card>
  )
}

export function NoAccess({ steamId, appeals, onDone }: Done & { steamId: string; appeals: boolean }) {
  return (
    <Card title={t("You don't have access yet")}>
      <p>{t("Your Steam account isn't on the staff of any server here. Send this Steam ID to the owner and ask for a rank:")}</p>
      <p className="code">{steamId}</p>
      {appeals && <AppealLink />}
      <button onClick={() => void post('/logout').then(onDone)}>{t('Sign out')}</button>
    </Card>
  )
}
