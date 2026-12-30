import { t } from './texts'

const notices: Record<string, string> = {
  'steam-failed': t("Steam couldn't confirm that sign-in. Please try again."),
  'claim-needs-recovery': t('Sign in with the recovery password first, then link your Steam account.'),
  'too-many': t('Too many tries. Wait a minute, then try again.'),
}

/** Reads the message Steam sign-in left in the address, then tidies the address. */
function takeNotice() {
  const key = new URLSearchParams(location.search).get('notice')
  if (!key) return null
  history.replaceState(null, '', location.pathname + location.hash)
  return notices[key] ?? null
}

export const firstNotice = takeNotice()
