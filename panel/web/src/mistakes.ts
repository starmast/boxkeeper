import { ApiError, post } from './api'

const told = new Set<string>()

/** Has the panel write down a mistake in its pages, so that it is in the debug logs. Anything else would only show in this browser. */
export function tellPanel(error: unknown) {
  if (error instanceof ApiError) return // What the panel itself answered.
  const { message, stack } = error instanceof Error ? error : { message: String(error), stack: undefined }
  if (told.has(message) || told.size >= 10) return
  told.add(message)
  // Nobody can do anything if this fails too, such as before signing in.
  post('/page-error', { message, stack, page: location.hash }).catch(() => {})
}

export function listenForMistakes() {
  addEventListener('error', (e) => tellPanel(e.error ?? e.message))
  addEventListener('unhandledrejection', (e) => tellPanel(e.reason))
}
