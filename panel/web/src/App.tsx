import { useCallback, useEffect, useState } from 'react'
import { ApiError, get, type Session } from './api'
import { Broken, FrameProvider } from './frame'
import { firstNotice } from './notice'
import { Shell } from './Shell'
import { NoAccess, Setup, SignIn } from './SignIn'
import { t } from './texts'

export function App() {
  const [session, setSession] = useState<Session | null>(null)
  const [problem, setProblem] = useState<string | null>(null)
  const [notice, setNotice] = useState(firstNotice)

  const reload = useCallback(async () => {
    try {
      setSession(await get<Session>('/session'))
      setProblem(null)
    } catch (e) {
      setProblem(e instanceof ApiError ? e.message : t('Something went wrong.'))
    }
  }, [])

  // oxlint-disable-next-line react/set-state-in-effect -- it only sets state once the panel has answered
  useEffect(() => void reload(), [reload])

  return (
    <>
      {problem && (
        <div className="banner danger" role="alert">
          <span>{problem}</span>
          <button onClick={() => void reload()}>{t('Try again')}</button>
        </div>
      )}
      {notice && (
        <div className="banner" role="status">
          <span>{notice}</span>
          <button onClick={() => setNotice(null)}>{t('Close')}</button>
        </div>
      )}
      {session?.state === 'setup' && <Setup onDone={reload} />}
      {session?.state === 'signed-out' && <SignIn appeals={session.appeals} onDone={reload} />}
      {session?.state === 'no-access' && <NoAccess steamId={session.steamId} appeals={session.appeals} onDone={reload} />}
      {session?.state === 'signed-in' && <Broken><FrameProvider><Shell session={session} onSessionChange={reload} /></FrameProvider></Broken>}
    </>
  )
}
