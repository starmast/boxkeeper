import { Component, createContext, Fragment, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import type { Outcome } from './api'
import { tellPanel } from './mistakes'
import { t } from './texts'

type Popup = (close: () => void) => ReactNode
type Frame = { say: (outcome: Outcome) => void; open: (popup: Popup) => void }

const FrameContext = createContext<Frame>({ say: () => {}, open: () => {} })
export const useFrame = () => useContext(FrameContext)

const PopupContext = createContext<{ address: string; content: ReactNode } | null>(null)

/** Where the open pop-up is drawn. It sits inside the page, so that pop-ups know which server they are about. */
export function PopupPlace() {
  // Going back or forward can draw the next page before the pop-up is closed, and that page may have no server.
  const popup = useContext(PopupContext)
  return popup?.address === location.hash ? popup.content : null
}

/** Shows short messages at the bottom of the page, and one pop-up at a time. */
export function FrameProvider({ children }: { children: ReactNode }) {
  const [message, setMessage] = useState<Outcome | null>(null)
  const [popup, setPopup] = useState<{ show: Popup; number: number; address: string } | null>(null)
  const count = useRef(0)

  useEffect(() => {
    if (!message) return
    const timer = setTimeout(() => setMessage(null), 6000)
    return () => clearTimeout(timer)
  }, [message])

  // Going back or forward leaves the page that the pop-up belongs to.
  useEffect(() => {
    const close = () => setPopup(null)
    addEventListener('hashchange', close)
    return () => removeEventListener('hashchange', close)
  }, [])

  // The browser reports a closed dialog a moment later, when the next one may be open already.
  const close = (number: number) => setPopup((now) => (now?.number === number ? null : now))

  const content = popup && { address: popup.address, content: <Fragment key={popup.number}>{popup.show(() => close(popup.number))}</Fragment> }

  const frame = useMemo(() => ({ say: setMessage, open: (show: Popup) => setPopup({ show, number: ++count.current, address: location.hash }) }), [])
  return (
    <FrameContext value={frame}>
      <PopupContext value={content}>{children}</PopupContext>
      <div className="toast-area" role="status">
        {message && <div className={`toast ${message.status}`}>{message.message}</div>}
      </div>
    </FrameContext>
  )
}

/** Runs something for a button: keeps track of whether it is busy, and says what went wrong. */
export function useAct() {
  const { say } = useFrame()
  const [busy, setBusy] = useState(false)
  const act = useCallback(async (action: () => Promise<unknown>, done?: string) => {
    setBusy(true)
    try {
      const outcome = await action()
      if (done) say({ status: 'done', message: done })
      else if (outcome && typeof outcome === 'object' && 'status' in outcome && 'message' in outcome) say(outcome as Outcome)
      return true
    } catch (e) {
      say({ status: 'refused', message: (e as Error).message })
      return false
    } finally {
      setBusy(false)
    }
  }, [say])
  return { busy, act }
}

/** Says so when a page breaks, instead of leaving it empty. */
export class Broken extends Component<{ children: ReactNode }, { broken: boolean }> {
  state = { broken: false }
  static getDerivedStateFromError = () => ({ broken: true })
  componentDidCatch(error: unknown) {
    tellPanel(error)
  }
  render() {
    if (!this.state.broken) return this.props.children
    return (
      <div className="banner danger" role="alert">
        <span>{t('This page stopped working because of a mistake in Boxkeeper. Nothing on your server changed.')}</span>
        <button onClick={() => location.reload()}>{t('Load the page again')}</button>
      </div>
    )
  }
}
