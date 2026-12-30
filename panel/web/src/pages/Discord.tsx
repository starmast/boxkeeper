import { useState } from 'react'
import { post, remove } from '../api'
import { useServer } from '../commands'
import { useAct, useFrame } from '../frame'
import { useData } from '../live'
import { t } from '../texts'
import { Ask, Check, Empty, Field, Loading, Panel } from '../ui'

type Webhook = { id: string; name: string; groups: string[] }

const groups: [string, string][] = [
  ['bans', t('Bans')],
  ['punishments', t('Kicks, warnings, gags, mutes and jail')],
  ['reports', t('Reports')],
  ['appeals', t('Ban appeals')],
  ['server', t('Server starting, stopping and problems')],
  ['staff', t('Staff chat and announcements')],
  ['changes', t('Changes to ranks and settings')],
  ['actions', t('Other staff actions')],
  ['players', t('Joining and leaving')],
  ['modules', t('Modules')],
]

export function DiscordPage() {
  const { path } = useServer()
  const { open } = useFrame()
  const { busy, act } = useAct()
  const { data, error } = useData<Webhook[]>(path + '/webhooks', 'servers')
  const edit = (webhook?: Webhook) => open((close) => <WebhookForm webhook={webhook} onClose={close} />)
  return (
    <Panel title={t('Discord')} action={<button className="primary" onClick={() => edit()}>{t('Add a channel')}</button>} note={t('Boxkeeper can write to your Discord channels when something happens on the server.')}>
      {!data ? <Loading error={error} /> : data.length === 0 ? <Empty>{t("No channels yet. In Discord, open a channel's settings, then Integrations, then Webhooks, and copy a webhook's address.")}</Empty> : (
        <table>
          <thead><tr><th>{t('Channel')}</th><th>{t('Gets')}</th><th><span className="hidden">{t('Actions')}</span></th></tr></thead>
          <tbody>
            {data.map((w) => (
              <tr key={w.id}>
                <td><strong>{w.name}</strong></td>
                <td className="wrap">{groups.filter(([id]) => w.groups.includes(id)).map(([, title]) => title).join('. ')}</td>
                <td className="actions">
                  <button disabled={busy} onClick={() => void act(() => post(`${path}/webhooks/${w.id}/test`), t('Sent. Look in the channel.'))} aria-label={t('Test {0}', w.name)}>{t('Test')}</button>
                  <button onClick={() => edit(w)} aria-label={t('Change {0}', w.name)}>{t('Change')}</button>
                  <button disabled={busy} onClick={() => void act(() => remove(`${path}/webhooks/${w.id}`))} aria-label={t('Remove {0}', w.name)}>{t('Remove')}</button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Panel>
  )
}

function WebhookForm({ webhook, onClose }: { webhook?: Webhook; onClose: () => void }) {
  const { path } = useServer()
  const [name, setName] = useState(webhook?.name ?? '')
  const [url, setUrl] = useState('')
  const [chosen, setChosen] = useState(webhook?.groups ?? ['bans', 'punishments', 'reports', 'appeals', 'server'])
  return (
    <Ask title={webhook ? t('Change {0}', webhook.name) : t('Add a Discord channel')} action={t('Save')} valid={chosen.length > 0 && (!!webhook || url.trim() !== '')}
      run={() => post(webhook ? `${path}/webhooks/${webhook.id}` : path + '/webhooks', { name, url: webhook ? undefined : url, groups: chosen })} onClose={onClose}>
      <Field label={t('Channel name')} help={t('Only for this list.')}><input value={name} onChange={(e) => setName(e.target.value)} maxLength={60} placeholder={'staff-log'} required data-first /></Field>
      {!webhook && <Field label={t('Webhook address')} help={t('Keep it secret. Anyone who has it can write in the channel.')}><input value={url} onChange={(e) => setUrl(e.target.value)} placeholder={'https://discord.com/api/webhooks/…'} autoComplete="off" spellCheck={false} required /></Field>}
      <fieldset>
        <legend>{t('What to send')}</legend>
        {groups.map(([id, title]) => <Check key={id} label={title} checked={chosen.includes(id)} onChange={(on) => setChosen(on ? [...chosen, id] : chosen.filter((g) => g !== id))} />)}
      </fieldset>
    </Ask>
  )
}
