import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { post, type Ranks, type Server, type ServerLine, type SignedIn } from './api'
import { ServerContext } from './commands'
import { PopupPlace, useAct } from './frame'
import icon from './icon.svg'
import { LiveContext, useData, useLiveConnection } from './live'
import { ActivityPage } from './pages/Activity'
import { AddServer } from './pages/AddServer'
import { AllServers } from './pages/AllServers'
import { AppealsPage } from './pages/Appeals'
import { BackupsPage } from './pages/Backups'
import { ChatPage } from './pages/Chat'
import { ConsolePage } from './pages/Console'
import { DiscordPage } from './pages/Discord'
import { ModulesPage } from './pages/Modules'
import { Overview } from './pages/Overview'
import { PanelPage } from './pages/PanelSettings'
import { PlayerPage, PlayersPage } from './pages/Players'
import { PunishmentsPage } from './pages/Punishments'
import { ReportsPage } from './pages/Reports'
import { SchedulePage } from './pages/Schedule'
import { SettingsPage } from './pages/Settings'
import { SharedBansPage, type SharedLists } from './pages/SharedBans'
import { SharingPage } from './pages/Sharing'
import { StaffPage } from './pages/Staff'
import { UpdateBanner } from './pages/Updates'
import { WorkshopPage } from './pages/Workshop'
import { maybe, t } from './texts'
import { LanguageChoice, Loading } from './ui'

type Page = { id: string; title: string; show: (part?: string) => ReactNode; allowed?: (server: Server) => boolean; badge?: (server: Server) => number | null }
const has = (type: string) => (s: Server) => s.commands.some((c) => c.type === type)
const may = (permission: Server['panel'][number]) => (s: Server) => s.panel.includes(permission)

const groups: { title: string; pages: Page[] }[] = [
  {
    title: t('Server'),
    pages: [
      { id: 'overview', title: t('Overview'), show: () => <Overview /> },
      { id: 'activity', title: t('Activity'), show: (steamId) => <ActivityPage key={steamId} steamId={steamId} />, allowed: (s) => s.canReadLog },
      { id: 'console', title: t('Console'), show: (log) => <ConsolePage log={log} />, allowed: (s) => s.kind !== 'plugin' && may('panel.console')(s) },
    ],
  },
  {
    title: t('Players'),
    pages: [
      { id: 'players', title: t('Players'), show: (id) => (id ? <PlayerPage key={id} steamId={id} /> : <PlayersPage />) },
      { id: 'bans', title: t('Bans and mutes'), show: () => <PunishmentsPage /> },
      { id: 'reports', title: t('Reports'), show: () => <ReportsPage />, allowed: has('report.claim'), badge: (s) => s.openReports },
      { id: 'chat', title: t('Staff chat'), show: () => <ChatPage />, allowed: has('staff.say') },
      { id: 'staff', title: t('Staff and ranks'), show: () => <StaffPage /> },
    ],
  },
  {
    title: t('Manage'),
    pages: [
      { id: 'settings', title: t('Settings'), show: () => <SettingsPage />, allowed: (s) => may('panel.settings')(s) || has('settings.set')(s) || has('whitelist.add')(s) },
      { id: 'modules', title: t('Modules'), show: () => <ModulesPage />, allowed: may('panel.settings') },
      { id: 'workshop', title: t('Workshop'), show: () => <WorkshopPage />, allowed: (s) => s.kind !== 'plugin' && may('panel.settings')(s) },
      { id: 'schedule', title: t('Schedule'), show: () => <SchedulePage />, allowed: may('panel.settings') },
      { id: 'backups', title: t('Backups'), show: () => <BackupsPage />, allowed: may('panel.backups') },
      { id: 'discord', title: t('Discord'), show: () => <DiscordPage />, allowed: may('panel.settings') },
    ],
  },
]

/** The pages that aren't about one server, by the first part of their address. */
const panelPages: Record<string, string> = { all: t('All servers'), shared: t('Shared bans'), appeals: t('Ban appeals'), sharing: t('Sharing'), add: t('Add a server'), panel: t('Panel settings') }

/** The address looks like #/s001/players/7656…, or #/panel and #/add for the panel's own pages. */
function useAddress() {
  const read = () => location.hash.replace(/^#\/?/, '').split('/')
  const [address, setAddress] = useState(read)
  useEffect(() => {
    const follow = () => {
      setAddress(read())
      scrollTo(0, 0)
    }
    addEventListener('hashchange', follow)
    return () => removeEventListener('hashchange', follow)
  }, [])
  return address
}

const chosenKey = 'boxkeeper-server'

export function Shell({ session, onSessionChange }: { session: SignedIn; onSessionChange: () => Promise<void> }) {
  const [first, page, part] = useAddress()
  // The panel's own pages have no server in their address. The page also loads again after an update of the panel.
  const [last, setLast] = useState(() => sessionStorage.getItem(chosenKey))
  useEffect(() => (last ? sessionStorage.setItem(chosenKey, last) : sessionStorage.removeItem(chosenKey)), [last])
  const isPanelPage = first in panelPages
  const wanted = isPanelPage ? last : first || last
  if (!isPanelPage && first && first !== last) setLast(first)

  const live = useLiveConnection(wanted, () => void onSessionChange())
  return (
    <LiveContext value={live}>
      <Inside session={session} onSessionChange={onSessionChange} onGone={() => setLast(null)} wanted={wanted} panelPage={isPanelPage ? first : null} isStart={!first} page={isPanelPage ? page : page || 'overview'} part={part} connected={live.connected} />
    </LiveContext>
  )
}

/** "isShown" is for people who can answer some, and "waiting" is how many they can. */
type WaitingAppeals = { isShown: boolean; waiting: number }

const nobody: Ranks = { ranks: [], users: [] }

function Inside({ session, onSessionChange, onGone, wanted, panelPage, isStart, page, part, connected }: {
  session: SignedIn
  onSessionChange: () => Promise<void>
  /** The server that was open before isn't on the list any more. */
  onGone: () => void
  wanted: string | null
  panelPage: string | null
  /** The address doesn't say what to open. */
  isStart: boolean
  page: string
  part?: string
  connected: boolean
}) {
  const servers = useData<ServerLine[]>('/servers', 'servers', 'ranks', 'shared')
  const { data: shared } = useData<SharedLists>('/shared', 'shared', 'servers', 'ranks')
  const { data: appeals } = useData<WaitingAppeals>('/appeals/waiting', 'appeals', 'shared', 'servers', 'ranks', 'bans', 'others')
  const id = servers.data?.some((s) => s.id === wanted) ? wanted : null
  const { data: server, error } = useData<Server>(id && `/servers/${id}`, 'server', 'servers', 'ranks', 'reports', 'settings', 'shared')
  const { data: ranks = nobody } = useData<Ranks>(id && `/servers/${id}/ranks`, 'ranks', 'shared')

  // Ranks decide who can open the panel at all, so ask again when they change.
  useEffect(() => void onSessionChange(), [ranks, onSessionChange])

  const isGone = !!servers.data && !!panelPage && !!wanted && !id
  useEffect(() => {
    if (isGone) onGone()
  })

  // Without a server in the address, or with one that is gone, open the only one or the page for all of them.
  const start = servers.data?.[0]?.id
  const hasMany = (servers.data?.length ?? 0) > 1
  useEffect(() => {
    if (!servers.data || panelPage || (id && !(isStart && hasMany))) return
    location.replace(hasMany ? '#/all' : start ? `#/${start}/overview` : session.panelOwner ? '#/add' : '#/')
  }, [servers.data, panelPage, id, start, isStart, hasMany, session.panelOwner])

  const context = useMemo(() => {
    if (!server) return null
    // The addon and its modules describe these in English.
    const commands = server.commands.map((c) => ({ ...c, title: maybe(c.title) ?? null, help: maybe(c.help) ?? null, hint: maybe(c.hint) }))
    return { server: { ...server, commands }, ranks, session }
  }, [server, ranks, session])
  const reloadServers = servers.reload
  const [added, setAdded] = useState<string | null>(null)
  const onAdded = useCallback((id: string) => {
    setAdded(id)
    reloadServers()
  }, [reloadServers])

  // A new server can only be opened once it is on the list. Before that, the rule above would lead away from it.
  const isListed = servers.data?.some((s) => s.id === added)
  useEffect(() => {
    if (isListed) location.hash = `#/${added}/overview`
  }, [isListed, added])

  const open = groups.flatMap((g) => g.pages).find((p) => p.id === page)
  useEffect(() => {
    const title = panelPage ? panelPages[panelPage] : open?.title
    document.title = [title, !panelPage && server?.name, 'Boxkeeper'].filter(Boolean).join(' · ')
  }, [panelPage, open, server?.name])

  return (
    <div className="shell">
      <Menu session={session} servers={servers.data ?? []} shared={shared} appeals={appeals} server={server} current={panelPage ?? page} id={id} onSignOut={onSessionChange} />
      <div className="content">
        {!connected && <div className="banner" role="status"><span>{t('Lost touch with the panel. What you see may be out of date. Reconnecting…')}</span></div>}
        {server?.status === 'unprotected' && (
          <div className="banner danger" role="alert">
            <span><strong>{t('Bans are not being enforced.')}</strong> {server.addonProblem ?? t("The server is running, but the Boxkeeper addon isn't answering. If it was never installed, do that in the settings. Otherwise the console may show what is wrong.")}</span>
            {may('panel.server')(server) && <a className="button" href={`#/${server.id}/settings`}>{t('Settings')}</a>}
          </div>
        )}
        {server?.status === 'outdated' && <div className="banner danger" role="alert"><span>{server.addonProblem}</span></div>}
        {session.update && panelPage !== 'panel' && <UpdateBanner version={session.update} />}
        {session.recovery && !session.hasOwner && (
          <div className="banner" role="status">
            <span>{t('Link your Steam account to become the owner, here and in the game.')}</span>
            <a className="button" href="/api/auth/steam?claim=true">{t('Link Steam account')}</a>
          </div>
        )}
        {server && !panelPage && session.panelOwner && !session.recovery && !server.inGame && <ClaimBanner server={server} />}
        <main>
          {panelPage === 'all' && <AllServers />}
          {panelPage === 'shared' && <SharedBansPage lists={shared} pool={page} kind={part} home={id ?? start ?? null} />}
          {panelPage === 'appeals' && <AppealsPage />}
          {panelPage === 'sharing' && (session.panelOwner || shared?.canGiveRanks ? <SharingPage isOwner={session.panelOwner} /> : <Loading error={shared && t("You can't open this page.")} />)}
          {panelPage === 'add' && session.panelOwner && <AddServer first={servers.data?.length === 0} onAdded={onAdded} />}
          {panelPage === 'panel' && session.panelOwner && <PanelPage session={session} servers={servers.data ?? []} onServersChange={servers.reload} onSessionChange={onSessionChange} />}
          {panelPage && <PopupPlace />}
          {!panelPage && (context ? (
            <ServerContext value={context} key={context.server.id}>
              {open && (open.allowed?.(context.server) ?? true) ? open.show(part) : <Loading error={t("You can't open this page.")} />}
              <PopupPlace />
            </ServerContext>
          ) : <Loading error={error ?? servers.error} />)}
        </main>
      </div>
    </div>
  )
}

function ClaimBanner({ server }: { server: Server }) {
  const { busy, act } = useAct()
  return (
    <div className="banner" role="status">
      <span>{t('You own this panel, but have no rank on this server yet.')}</span>
      <button disabled={busy} onClick={() => void act(() => post(`/servers/${server.id}/claim`))}>{t('Become Owner in the game')}</button>
    </div>
  )
}

function Menu({ session, servers, shared, appeals, server, current, id, onSignOut }: {
  session: SignedIn
  servers: ServerLine[]
  shared?: SharedLists
  appeals?: WaitingAppeals
  server?: Server
  current: string
  id: string | null
  onSignOut: () => Promise<void>
}) {
  // On small screens the menu is folded away, and closes again when a page is chosen.
  const [open, setOpen] = useState(false)
  const menu = useRef<HTMLElement>(null)
  const link = (address: string, title: string, isCurrent: boolean, badge?: number | null) => (
    <a key={address} href={address} aria-current={isCurrent ? 'page' : undefined} onClick={() => setOpen(false)}>
      {title}{badge ? <span className="badge" aria-label={t('{0} waiting', badge)}>{badge}</span> : null}
    </a>
  )
  return (
    <header className={open ? 'open' : undefined}>
      <div className="brand">
        <img src={icon} alt="" width={26} height={26} />
        <strong>{'Boxkeeper'}</strong>
        <button className="menu-button" aria-expanded={open} onClick={() => setOpen(!open)}>{t('Menu')}</button>
      </div>
      <nav ref={menu} aria-label={t('Pages')}>
        {(servers.length > 1 || !!shared?.lists.length || appeals?.isShown) && (
          <div>
            {servers.length > 1 && link('#/all', t('All servers'), current === 'all')}
            {!!shared?.lists.length && link('#/shared', t('Shared bans'), current === 'shared')}
            {appeals?.isShown && link('#/appeals', t('Ban appeals'), current === 'appeals', appeals.waiting)}
          </div>
        )}
        {servers.length > 0 && (
          <select aria-label={t('Server')} value={id ?? ''} onChange={(e) => (location.hash = `#/${e.target.value}/${groups.some((g) => g.pages.some((p) => p.id === current)) ? current : 'overview'}`)}>
            {!id && <option value="">{t('Choose a server')}</option>}
            {servers.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </select>
        )}
        {server && groups.map((group) => {
          const pages = group.pages.filter((p) => p.allowed?.(server) ?? true)
          return pages.length > 0 && (
            <div key={group.title}>
              <h2>{group.title}</h2>
              {pages.map((p) => link(`#/${server.id}/${p.id}`, p.title, current === p.id, p.badge?.(server)))}
            </div>
          )
        })}
        {(session.panelOwner || shared?.canGiveRanks) && (
          <div>
            <h2>{t('Panel')}</h2>
            {link('#/sharing', session.panelOwner ? t('Sharing') : t('Shared staff'), current === 'sharing')}
            {session.panelOwner && link('#/add', t('Add a server'), current === 'add')}
            {session.panelOwner && link('#/panel', t('Panel settings'), current === 'panel')}
          </div>
        )}
        <div className="who">
          <span>{session.recovery ? t('Recovery sign-in') : session.name}{server?.rank && <small>{server.rank}</small>}</span>
          <button className="quiet" onClick={() => void post('/logout').then(onSignOut)}>{t('Sign out')}</button>
        </div>
        <LanguageChoice />
      </nav>
    </header>
  )
}
