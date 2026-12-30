import { useEffect, useState } from 'react'

/** The time in seconds, kept fresh so that "3 minutes ago" stays true while the page is open. */
export function useNow(every = 15) {
  const [now, setNow] = useState(() => Date.now() / 1000)
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now() / 1000), every * 1000)
    return () => clearInterval(timer)
  }, [every])
  return now
}
