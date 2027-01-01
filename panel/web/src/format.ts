import type { Activity, Actor, Rank } from './api'
import { count, language, maybe, t } from './texts'

// Whoever reads the language of their browser gets its way of writing dates as well.
const locale = navigator.language.startsWith(language) ? undefined : language

const relative = new Intl.RelativeTimeFormat(language, { numeric: 'auto' })
const day = new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeZone: 'UTC' })
const exact = new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short' })

const steps: [Intl.RelativeTimeFormatUnit, number][] = [
  ['day', 86400],
  ['hour', 3600],
  ['minute', 60],
]

export const fullDate = (seconds: number) => exact.format(seconds * 1000)

/** For a day without a time, which is stored as midnight in UTC. */
export const dateOnly = (seconds: number) => day.format(seconds * 1000)

/** "3 minutes ago" or "in 2 days". */
export function when(seconds: number, now: number) {
  const difference = seconds - now
  for (const [unit, size] of steps)
    if (Math.abs(difference) >= size) return relative.format(Math.round(difference / size), unit)
  return difference > 0 ? t('in a moment') : t('just now')
}

/** For something that already happened. This computer's clock can be a little behind the panel's. */
export const ago = (seconds: number, now: number) => when(Math.min(seconds, now), now)

/** "2h 5m", for how long something has lasted. */
export function lasting(seconds: number, short = t('less than a minute')) {
  const minutes = Math.max(0, Math.floor(seconds / 60))
  if (minutes < 1) return short
  return minutes < 60 ? t('{0}m', minutes) : t('{0}h {1}m', Math.floor(minutes / 60), minutes % 60)
}

/** "3 days", for the length of a ban. */
export function duration(minutes: number) {
  if (minutes === 0) return t('Permanent')
  if (minutes % 10080 === 0) return count(minutes / 10080, '1 week', '{0} weeks')
  if (minutes % 1440 === 0) return count(minutes / 1440, '1 day', '{0} days')
  if (minutes % 60 === 0) return count(minutes / 60, '1 hour', '{0} hours')
  return count(minutes, '1 minute', '{0} minutes')
}

export const size = (bytes: number) =>
  bytes >= 1e9 ? t('{0} GB', (bytes / 1e9).toFixed(1)) : bytes >= 1e6 ? t('{0} MB', (bytes / 1e6).toFixed(1)) : t('{0} KB', Math.max(1, Math.round(bytes / 1000)))

export const isSteamId = (text: string) => /^76561(19|20)\d{10}$/.test(text)

/** What someone without a Steam ID is called comes from Boxkeeper itself, such as "Recovery sign-in". */
export const actorName = (actor?: Actor | null) => (actor?.kind === 'console' ? maybe(actor.name) : actor?.kind === 'key' ? t('{0} (key)', actor.name ?? '') : actor?.name) || actor?.steamId || t('Someone')

/** What a list has in the place of a server's name when someone did it in the panel. */
export const thePanel = 'the panel'

/** When a punishment was given, and where if that wasn't on this server. */
export const givenAt = (p: { at: number; from?: string | null }, now: number) =>
  p.from === thePanel ? t('{0} in the panel', ago(p.at, now)) : p.from ? t('{0} on {1}', ago(p.at, now), p.from) : ago(p.at, now)

/** One line of the log in words. The addon and the panel write a sentence for almost everything. */
export function describe(a: Activity, ranks: Rank[]): { text: string; detail?: string | null } {
  const who = actorName(a.actor)
  const target = a.name || a.steamId || t('someone')
  switch (a.type) {
    case 'kick':
      return { text: t('{0} kicked {1}', who, target), detail: a.reason }
    case 'ban':
      return { text: a.until ? t('{0} banned {1} until {2}', who, target, fullDate(a.until)) : t('{0} banned {1} permanently', who, target), detail: a.reason }
    case 'gag':
      return { text: a.until ? t('{0} gagged {1} until {2}', who, target, fullDate(a.until)) : t('{0} gagged {1}', who, target), detail: a.reason }
    case 'mute':
      return { text: a.until ? t('{0} muted {1} until {2}', who, target, fullDate(a.until)) : t('{0} muted {1}', who, target), detail: a.reason }
    case 'jail':
      return { text: a.until ? t('{0} jailed {1} until {2}', who, target, fullDate(a.until)) : t('{0} jailed {1}', who, target), detail: a.reason }
    case 'warn':
      return { text: t('{0} warned {1}', who, target), detail: a.reason }
    case 'ban.refused':
      return { text: t('{0} tried to join but is banned', target), detail: a.reason }
    case 'rank.set': {
      const rank = ranks.find((r) => r.id === a.rank)?.name ?? a.rank
      return { text: a.until ? t('{0} made {1} {2} until {3}', who, target, rank, fullDate(a.until)) : t('{0} made {1} {2}', who, target, rank) }
    }
    case 'command.result':
      return { text: t("{0}'s request was refused", who), detail: a.message }
    case 'command.rejected':
      return { text: t("A request couldn't be read"), detail: a.message }
    default:
      return { text: a.message ?? a.type }
  }
}

const warnings = [
  'addon.damaged', 'addon.module', 'panel.unprotected', 'panel.outdated', 'panel.gap', 'panel.unreachable', 'panel.crash', 'panel.problem', 'panel.down', 'panel.sign-in-failed', 'command.rejected', 'command.result', 'ban.refused', 'whitelist.refused',
  'evader.found', 'evader.refused', 'evader.changed', 'player.account', 'lag',
]
export const isWarning = (type: string) => warnings.includes(type)
