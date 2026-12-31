import { useState } from 'react'
import { save } from './api'
import { useAct } from './frame'
import { useData } from './live'
import { t } from './texts'
import { Ask, Loading } from './ui'

/** All logs in one file, for a bug report. Only for the panel's owner. About one server, or all of them. */
export function DebugLogs({ server }: { server?: string }) {
  const { busy, act } = useAct()
  return (
    <button type="button" disabled={busy} title={t('One file for a bug report, with the logs of the panel, the server and the addon.')}
      onClick={() => void act(() => save('/panel/debug' + (server ? `?server=${server}` : '')), t('Saved. Please look through it before you post it.'))}>
      {busy ? t('Collecting the logs…') : t('Download debug logs')}
    </button>
  )
}

/** For a public report. Nothing is sent, so that the owner can read it first. */
export function Report({ onClose }: { onClose: () => void }) {
  const { data, error } = useData<{ text: string }>('/panel/report')
  const [isCopied, setIsCopied] = useState(false)
  return (
    <Ask title={t('Report details')} action={t('Close')} canCancel={false} wide onClose={onClose} run={async () => {}}>
      <p>{t("When you report a problem, add this. It says which versions you have and what went wrong lately. Names, Steam IDs and addresses are taken out, but please read it before you post it. The panel doesn't send it anywhere.")}</p>
      {!data ? <Loading error={error} /> : (
        <>
          <pre className="code report">{data.text}</pre>
          <div className="row">
            <button type="button" onClick={() => void navigator.clipboard.writeText(data.text).then(() => setIsCopied(true))}>{isCopied ? t('Copied.') : t('Copy')}</button>
            <DebugLogs />
          </div>
        </>
      )}
    </Ask>
  )
}
