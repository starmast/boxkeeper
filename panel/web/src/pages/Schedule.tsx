import { useState } from 'react'
import { post, remove } from '../api'
import { useServer } from '../commands'
import { useAct, useFrame } from '../frame'
import { duration, fullDate, when } from '../format'
import { useData } from '../live'
import { language, t } from '../texts'
import { Ask, Check, Choices, Empty, Field, Loading, Panel } from '../ui'
import { useNow } from '../useNow'

type Job = { id: string; kind: string; time: string; /** Minutes, or 0 for once a day. */ every: number; days: number[]; enabled: boolean; warnings: number[]; update: boolean; command: string; messages: string[] }

const kinds: Record<string, string> = { restart: t('Restart'), backup: t('Back up'), message: t('Message to everyone'), command: t('Console command') }
// 4 January 1970 was a Sunday.
const dayNames = (weekday: 'long' | 'short') => [4, 5, 6, 7, 8, 9, 10].map((d) => new Intl.DateTimeFormat(language, { weekday, timeZone: 'UTC' }).format(d * 86400000 - 86400000))
const [days, shortDays] = [dayNames('long'), dayNames('short')]

const details = (job: Job, isLocal: boolean) =>
  job.kind === 'restart'
    ? [isLocal && job.update && t('updates first'), job.warnings.length > 0 && t('warns players this many minutes before: {0}', job.warnings.join(', '))].filter(Boolean).join(', ')
    : job.kind === 'message' ? job.messages.join(' · ') : job.command

const timeOf = (job: Job) => (job.every === 0 ? job.time : job.every === 1 ? t('Every minute') : job.every === 60 ? t('Every hour') : t('Every {0}', duration(job.every)))

export function SchedulePage() {
  const { path, server } = useServer()
  const { open } = useFrame()
  const { busy, act } = useAct()
  const now = useNow()
  const { data, error } = useData<{ zone: string; jobs: { job: Job; next: number | null }[] }>(path + '/schedule', 'servers')
  const edit = (job?: Job) => open((close) => <JobForm job={job} onClose={close} />)
  return (
    <Panel title={t('Schedule')} action={<button className="primary" onClick={() => edit()}>{t('Add')}</button>} note={data && t("Times are in the panel's time zone: {0}.", data.zone)}>
      {!data ? <Loading error={error} /> : data.jobs.length === 0 ? <Empty>{server.kind === 'local' ? t('Nothing is planned. A daily restart with an update and a daily backup are a good start.') : t('Nothing is planned. A daily backup is a good start.')}</Empty> : (
        <table>
          <thead><tr><th>{t('What')}</th><th>{t('When')}</th><th>{t('Next')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
          <tbody>
            {data.jobs.map(({ job, next }) => (
              <tr key={job.id}>
                <td className="wrap"><strong>{kinds[job.kind] ?? job.kind}</strong><small>{details(job, server.kind === 'local')}</small></td>
                <td data-label={t('When')}>{timeOf(job)}, {job.days.length === 0 || job.days.length === 7 ? t('every day') : job.days.map((d) => shortDays[d]).join(', ')}</td>
                <td data-label={t('Next')}>{!job.enabled ? t('Turned off') : next ? <span title={fullDate(next)}>{when(next, now)}</span> : ''}</td>
                <td className="actions">
                  <button onClick={() => edit(job)} aria-label={t('Change: {0}, {1}', kinds[job.kind], timeOf(job))}>{t('Change')}</button>
                  <button disabled={busy} onClick={() => void act(() => remove(`${path}/schedule/${job.id}`))} aria-label={t('Remove: {0}, {1}', kinds[job.kind], timeOf(job))}>{t('Remove')}</button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Panel>
  )
}

function JobForm({ job, onClose }: { job?: Job; onClose: () => void }) {
  const { path, server, can } = useServer()
  const [form, setForm] = useState<Job>(job ?? { id: '', kind: server.canPower ? 'restart' : 'backup', time: '04:00', days: [], enabled: true, warnings: [10, 5, 1], update: true, command: '', every: 0, messages: [] })
  const [isRepeating, setRepeating] = useState(form.every > 0)
  const [every, setEvery] = useState(String(form.every || ''))
  const [messages, setMessages] = useState(form.messages.join('\n'))
  const [warnings, setWarnings] = useState(form.warnings.join(', '))
  const set = (change: Partial<Job>) => setForm({ ...form, ...change })
  const minutes = warnings.split(/[\s,]+/).filter(Boolean).map(Number)
  const least = form.kind === 'restart' || form.kind === 'backup' ? 60 : 1
  const step = every || String(least === 60 ? 60 : 10)
  const lines = messages.split('\n').map((m) => m.trim()).filter(Boolean)
  const tooLong = lines.some((m) => m.length > 200)
  const valid = (isRepeating ? Number(step) >= least && Number(step) <= 1440 : form.time !== '') && (form.kind !== 'message' || (lines.length > 0 && lines.length <= 20 && !tooLong)) && minutes.every(Number.isInteger) && (form.kind !== 'command' || form.command.trim() !== '')
  return (
    <Ask title={job ? t('Change the schedule') : t('Add to the schedule')} action={t('Save')} valid={valid} run={() => post(path + '/schedule', { ...form, every: isRepeating ? Number(step) : 0, warnings: form.kind === 'restart' ? minutes : [], messages: form.kind === 'message' ? lines : [] })} onClose={onClose}>
      <Field label={t('What')}>
        <select value={form.kind} onChange={(e) => {
          set({ kind: e.target.value })
          if (!job && e.target.value === 'message') setRepeating(true) // That is what most people want.
        }}>
          {Object.entries(kinds).filter(([kind]) => kind === 'backup' || kind === 'message' || (server.canPower && (kind !== 'command' || can('panel.console')))).map(([kind, title]) => <option key={kind} value={kind}>{title}</option>)}
        </select>
      </Field>
      {form.kind === 'message' && (
        <Field label={t('Messages')} help={tooLong ? t('A message can have up to 200 characters.') : t('One on each line. They take turns, and appear in the chat. Nothing is sent when nobody is playing.')}>
          <textarea rows={4} value={messages} onChange={(e) => setMessages(e.target.value)} required data-first aria-invalid={tooLong} />
        </Field>
      )}
      <Choices legend={t('How often')} options={[[t('Once a day'), 0], [t('Again and again'), 1]]} value={isRepeating ? 1 : 0} onChange={(v) => setRepeating(v === 1)} />
      {isRepeating
        ? <Field label={t('Every')} help={t('Minutes, from {0} to 1440. Counted from midnight.', least)}><input type="number" min={least} max={1440} value={step} onChange={(e) => setEvery(e.target.value)} required /></Field>
        : <Field label={t('Time')}><input type="time" value={form.time} onChange={(e) => set({ time: e.target.value })} required /></Field>}
      <fieldset>
        <legend>{t('Days')}</legend>
        <div className="choices days">
          {days.map((day, d) => (
            <label key={day}>
              <input type="checkbox" checked={form.days.length === 0 || form.days.includes(d)} onChange={() => {
                const old = form.days.length === 0 ? [0, 1, 2, 3, 4, 5, 6] : form.days
                const next = old.includes(d) ? old.filter((x) => x !== d) : [...old, d].sort()
                set({ days: next.length === 7 ? [] : next })
              }} />
              <span title={day}>{shortDays[d]}</span>
            </label>
          ))}
        </div>
      </fieldset>
      {form.kind === 'restart' && (
        <>
          <Field label={t('Warn players')} optional help={t('Minutes before the restart, such as 10, 5, 1.')}><input value={warnings} onChange={(e) => setWarnings(e.target.value)} /></Field>
          {server.kind === 'local' && <Check label={t('Update the server first')} help={t('If the panel installed it and there is a new version.')} checked={form.update} onChange={(update) => set({ update })} />}
        </>
      )}
      {form.kind === 'command' && <Field label={t('Command')}><input className="code" value={form.command} onChange={(e) => set({ command: e.target.value })} maxLength={500} spellCheck={false} required /></Field>}
      <Check label={t('Turned on')} checked={form.enabled} onChange={(enabled) => set({ enabled })} />
    </Ask>
  )
}
