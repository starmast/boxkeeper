import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import type { Outcome } from './api'
import { useFrame } from './frame'
import { isChecked, language, languages, switchTo, t } from './texts'

export function Panel({ title, action, note, children }: { title: string; action?: ReactNode; note?: ReactNode; children?: ReactNode }) {
  return (
    <section className="card">
      <div className="title"><h2>{title}</h2>{action && <div className="row">{action}</div>}</div>
      {note && <p className="note">{note}</p>}
      {children}
    </section>
  )
}

export const Empty = ({ children }: { children: ReactNode }) => <p className="empty">{children}</p>

/** What a page shows until its data arrives. */
export const Loading = ({ error }: { error?: string }) => <Empty>{error ?? t('Loading…')}</Empty>

export function Field({ label, help, optional, children }: { label: string; help?: ReactNode; optional?: boolean; children: ReactNode }) {
  return (
    <label>
      <span>{label}{optional && <span className="optional"> {t('(optional)')}</span>}</span>
      {children}
      {help && <small>{help}</small>}
    </label>
  )
}

export function Check({ label, name, help, checked, onChange, disabled }: { label: ReactNode; /** For screen readers, when the label alone doesn't say enough. */ name?: string; help?: ReactNode; checked: boolean; onChange: (on: boolean) => void; disabled?: boolean }) {
  return (
    <label className="check">
      <input type="checkbox" aria-label={name} checked={checked} disabled={disabled} onChange={(e) => onChange(e.target.checked)} />
      <span>{label}{help && <small>{help}</small>}</span>
    </label>
  )
}

export function Choices<T extends string | number>({ legend, options, value, onChange }: { legend: string; options: [string, T][]; value: T; onChange: (value: T) => void }) {
  return (
    <fieldset>
      <legend>{legend}</legend>
      <div className="choices">
        {options.map(([label, option]) => (
          <label key={option}>
            <input type="radio" name={legend} checked={value === option} onChange={() => onChange(option)} />
            <span>{label}</span>
          </label>
        ))}
      </div>
    </fieldset>
  )
}

/** Everyone chooses this for themselves, on each of their devices. */
export const LanguageChoice = () => (
  <div className="language">
    <select aria-label={t('Language of these pages')} value={language} onChange={(e) => switchTo(e.target.value)}>
      {Object.entries(languages).map(([code, name]) => <option key={code} value={code} lang={code}>{name}</option>)}
    </select>
    {!isChecked && <small>{t('Nobody has checked this translation yet.')}</small>}
  </div>
)

/** The first rows of a long list, and a button for more. Thousands of rows at once make a page slow. */
export function useFirst<T>(rows: T[], atOnce = 100) {
  const [most, setMost] = useState(atOnce)
  const left = rows.length - most
  return { first: left > 0 ? rows.slice(0, most) : rows, more: left > 0 && <button className="more" onClick={() => setMost(most + atOnce * 5)}>{t('Show more ({0} left)', left)}</button> }
}

/** Buttons that switch between lists on one page. */
export function Switch<T extends string>({ label, options, value, onChange }: { label: string; options: [T, string][]; value: T; onChange: (value: T) => void }) {
  return (
    <div className="switch" role="group" aria-label={label}>
      {options.map(([option, text]) => (
        <button key={option} aria-pressed={option === value} onClick={() => onChange(option)}>{text}</button>
      ))}
    </div>
  )
}

/** Runs a form's request, and keeps its button and error message up to date. */
export function useSubmit(action: () => Promise<unknown>) {
  const { busy, error, run } = useRun()
  const submit = (e: FormEvent) => {
    e.preventDefault()
    return run(action)
  }
  return { busy, error, submit }
}

/** The same for something that isn't a form. */
export function useRun() {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const run = async (action: () => Promise<unknown>) => {
    setBusy(true)
    setError(null)
    try {
      await action()
    } catch (problem) {
      setError((problem as Error).message)
    } finally {
      setBusy(false)
    }
  }
  return { busy, error: error && <p className="error" role="alert">{error}</p>, run }
}

/** A pop-up form that does one thing. The browser handles focus and the Escape key. */
export function Ask({ title, action, danger, wide, valid = true, canCancel = true, run, onClose, children }: {
  title: string
  action: string
  danger?: boolean
  wide?: boolean
  valid?: boolean
  /** Off when it only shows something, and there is nothing left to cancel. */
  canCancel?: boolean
  run: () => Promise<Outcome | string | void>
  onClose: () => void
  children?: ReactNode
}) {
  const { say } = useFrame()
  const dialog = useRef<HTMLDialogElement>(null)
  useEffect(() => {
    dialog.current?.showModal()
    // The browser picks the first field by itself, but the one people type in is more useful.
    dialog.current?.querySelector<HTMLElement>('[data-first]')?.focus()
  }, [])
  const form = useSubmit(async () => {
    const outcome = await run()
    if (outcome) say(typeof outcome === 'string' ? { status: 'done', message: outcome } : outcome)
    onClose()
  })
  return (
    <dialog ref={dialog} onClose={onClose} aria-label={title} className={wide ? 'wide' : undefined}>
      <form onSubmit={form.submit}>
        <h2>{title}</h2>
        {children}
        {form.error}
        <div className="actions">
          {canCancel && <button type="button" onClick={onClose}>{t('Cancel')}</button>}
          <button className={danger ? 'danger' : 'primary'} disabled={form.busy || !valid}>{form.busy ? t('One moment…') : action}</button>
        </div>
      </form>
    </dialog>
  )
}
