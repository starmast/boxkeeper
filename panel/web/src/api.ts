import { language, t } from './texts'

export type Session =
  | { state: 'setup' }
  | { state: 'signed-out'; /** Whether banned players can appeal here. */ appeals: boolean }
  | { state: 'no-access'; steamId: string; appeals: boolean }
  | { state: 'signed-in'; recovery: boolean; steamId: string | null; name: string; panelOwner: boolean; hasOwner: boolean; /** A newer version of the panel, for its owners. */ update: string | null }

export type SignedIn = Extract<Session, { state: 'signed-in' }>

export type ServerLine = {
  id: string
  name: string
  status: Status
  players: number
  maxPlayers: number | null
  map: string | null
  /** Null for someone who doesn't handle reports there. */
  openReports: number | null
  problem: string | null
  busy: string | null
  newVersion: string | null
  lastHeard: number | null
  canPower: boolean
}
export type Status = 'online' | 'starting' | 'unprotected' | 'outdated' | 'unreachable' | 'offline'

/** Where a server is: on the panel's computer, or at a game host. */
export type Kind = 'local' | HostKind
export type HostKind = 'pterodactyl' | 'sftp' | 'ftp' | 'plugin'

export type Player = { steamId: string; name: string; rank: string; ping: number; joinedAt: number; flags: string[]; warnings: number }

/** Something the server's addon can do. "takes" lists what it needs, such as "player length reason". */
export type Command = { type: string; takes: string; title: string | null; help: string | null; online: boolean; hint?: string | null }

/** A reason that staff can pick, with the minutes that go with it, if any. */
export type Reason = { text: string; minutes?: number | null }

export type PanelPermission = 'panel.server' | 'panel.console' | 'panel.settings' | 'panel.backups'

export type Server = {
  id: string
  name: string
  status: Status
  map: string | null
  maxPlayers: number | null
  game: string | null
  addon: string | null
  players: Player[]
  lastHeard: number | null
  kind: Kind
  canPower: boolean
  hearsConsole: boolean
  /** The server's plugin is connected to the panel. */
  isLinked: boolean
  startedHere: boolean
  startedAt: number | null
  needsRestart: boolean
  busy: string | null
  /** Why the addon doesn't work although the server runs. */
  addonProblem: string | null
  /** A newer version of the game server than this one has. */
  newVersion: string | null
  autoUpdate: boolean
  addonIsOld: boolean
  problem: string | null
  openReports: number | null
  recovery: boolean
  immunity: number
  rank: string | null
  panel: PanelPermission[]
  commands: Command[]
  reasons: Reason[]
  canReadLog: boolean
  /** Whether this person may see what staff did. */
  canSeeWork: boolean
  inGame: boolean
  /** Where this server's bans, gags and mutes count, for those that count elsewhere too. */
  shares: Partial<Record<'bans' | 'gags' | 'mutes', { pool: string; name: string }>>
  /** False when shared punishments can't be given or changed on this server. */
  gives: boolean
}

/** A "key" is one of the owner's own programs. */
export type Actor = { kind: 'user' | 'console' | 'key'; steamId?: string | null; name?: string | null }
export type Punishment = { steamId: string; name: string; reason: string; by?: Actor | null; at: number; until: number; /** 0 for everything but bans, and for bans from before there were numbers. */ number: number; /** The server it was given on, when that is another one. */ from?: string | null; /** This server may not change it. */ locked?: boolean }
export type Rank = { id: string; name: string; immunity: number; inherits?: string | null; permissions: string[] }
export type RankedUser = { steamId: string; name: string; rank: string; until?: number }
/** "ranks" are all that count here. "users" are this server's own staff, and "shared" is what it has in common with others. */
export type Ranks = { ranks: Rank[]; users: RankedUser[]; shared?: { ranks: Rank[]; users: RankedUser[] } | null }

export type HistoryRecord = { number: number; type: string; reason?: string | null; by?: Actor | null; at: number; until: number }
export type KnownPlayer = { steamId: string; name: string; firstSeen: number; lastSeen: number; seconds: number; visits: number }
/** One time that someone was on a server, or tried to be. */
export type Visit = { id: number; name: string; joinedAt: number; leftAt: number | null; ending: string | null; owner: string | null; computer: string | null }

/** What Steam shows everyone about an account. "madeAt" is missing when the profile hides it. */
export type SteamAccount = { checkedAt: number; madeAt?: number | null; isVacBanned: boolean; tradeBan?: string | null; isLimited: boolean; isPrivate: boolean }

export type PlayerDetails = {
  steamId: string
  name: string
  known: KnownPlayer | null
  rank: string
  /** The rank they have for playing, also when a stronger one counts. */
  earned: string | null
  /** Staff decided that they get no rank for playing. */
  isExcluded: boolean
  ban: Punishment | null
  gag: Punishment | null
  mute: Punishment | null
  jail: Punishment | null
  allowed: boolean
  records: HistoryRecord[]
  /** Accounts that used the same computer. Null for someone who may not see it. */
  others: { steamId: string; name: string; lastSeen: number; isBanned: boolean }[] | null
  /** On other servers that recognise the same computers. */
  othersElsewhere: { steamId: string; name: string; lastSeen: number; isBanned: boolean; server: string; serverName: string }[] | null
  account: SteamAccount | null
}

/** What another server knows about a player. */
export type Elsewhere = {
  id: string
  name: string
  lastSeen: number | null
  seconds: number | null
  rank: string | null
  ban: Punishment | null
  gag: Punishment | null
  mute: Punishment | null
  warnings: number
  /** How many records there are. "records" only has the latest. */
  count: number
  records: HistoryRecord[]
}

export type Report = {
  number: number
  state: 'open' | 'claimed' | 'closed'
  from: Actor
  steamId: string
  name: string
  text: string
  at: number
  staff?: Actor | null
  answer?: string | null
}

export type Activity = {
  id: number
  at: number
  type: string
  actor?: Actor | null
  steamId?: string | null
  name?: string | null
  reason?: string | null
  until?: number | null
  rank?: string | null
  message?: string | null
}

/** Something that was asked for while the panel couldn't reach the server. */
export type Waiting = { id: string; at: number; what: string; by: Actor; reason?: string | null; canCancel: boolean }

export type Outcome = { status: 'done' | 'queued' | 'refused'; message: string }

/** A problem with a message that is fit to show. */
export class ApiError extends Error {
  readonly status: number
  constructor(status: number, message: string) {
    super(message)
    this.status = status
  }
}

/** Asks the panel for something. Only returns when it could do that. */
async function ask(method: string, path: string, body?: unknown): Promise<Response> {
  const isFile = body instanceof Blob
  let response: Response
  try {
    response = await fetch('/api' + path, {
      method,
      headers: { 'X-Boxkeeper': '1', 'Accept-Language': language, ...(body === undefined || isFile ? {} : { 'Content-Type': 'application/json' }) },
      body: body === undefined || isFile ? body : JSON.stringify(body),
    })
  } catch {
    throw new ApiError(0, t("The panel isn't answering. Is Boxkeeper still running?"))
  }
  if (!response.ok) {
    const message = ((await read(response)) as { message?: string } | undefined)?.message
    throw new ApiError(response.status, message ?? t('Something went wrong ({0}).', response.status))
  }
  return response
}

async function read(response: Response): Promise<unknown> {
  const text = await response.text()
  try {
    return text ? JSON.parse(text) : undefined
  } catch {
    return undefined
  }
}

const request = async <T>(method: string, path: string, body?: unknown) => (await read(await ask(method, path, body))) as T

export const get = <T>(path: string) => request<T>('GET', path)
export const post = <T = void>(path: string, body: unknown = {}) => request<T>('POST', path, body)
export const remove = <T = void>(path: string) => request<T>('DELETE', path)

/** Has the browser save a file. Unlike a link, this can take a while and says what went wrong. */
export async function save(path: string, method = 'GET') {
  const response = await ask(method, path)
  const link = document.createElement('a')
  link.download = /filename="?([^";]+)/.exec(response.headers.get('Content-Disposition') ?? '')?.[1] ?? 'boxkeeper.zip'
  link.href = URL.createObjectURL(await response.blob())
  link.click()
  setTimeout(() => URL.revokeObjectURL(link.href), 60_000)
}
