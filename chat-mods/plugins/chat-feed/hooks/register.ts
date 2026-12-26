import type { EngineInterface, Register } from 'claude-code'

const SEND_EVERY = 3000
const LOOK_EVERY = 150
const LIMITS_EVERY = 60_000
const CLOUD_EVERY = 15_000
// Someone with no cloud chats needn't have the server asked four times a minute.
const NO_CLOUD_EVERY = 60_000
const CLOUD_RETRY = 45_000
const CLOUD_REST = 300_000
const CLOUD_PAGES = 3
// The app itself asks the same address for its own list. The answer has only this account's chats.
const CLOUD = 'https://api.anthropic.com/v1/code/sessions?limit=100&statuses=active&statuses=paused&statuses=failed'
// Where a chat really runs in the cloud. "bridge" is a chat on somebody's computer, seen through Remote Control.
const CLOUD_KINDS = ['anthropic_cloud', 'ccs', 'snap', 'byoc', 'self_hosted']
// Cowork tasks, ordinary conversations and chats tied to a computer share the address, but are no Code chats.
const OTHER_TAG = /^(cowork|bard-|rc-child|hearth-|config:(chat-at-ccr|claude-code-device-bind|hearth-|moved-from-remote-control|bridge-origin))/
// The app's answer about every chat outgrew what a call may return. The rest are long idle.
const CHATS = 60
// A call that never comes back must not stop the marks for good.
const STUCK_AFTER = 20_000
const ASK_FOR = 15_000
const CHAT_ID = /^local_[0-9a-f-]+$/

type Row = { sessionId: string; state?: string; isRunning?: boolean }
type CloudRow = {
  id?: string
  title?: string
  status?: string
  status_bucket?: string
  worker_status?: string
  environment_kind?: string
  bound_device_uuid?: string
  tags?: string[]
  unread?: boolean
  user_message_count?: string | number
  created_at?: string
  last_event_at?: string
  config?: { sources?: { type?: string; url?: string }[] }
}
type Asked = { action: string; at: number; id?: string; title?: string; on?: string }

let sendingSince = 0
let obeyingSince = 0
let step = ''
let me = ''
let hideLookedAt = 0
let inApp = false
// Hiding is nobody's press and may wait for hours, so it is not worth asking the app twice a second.
const HIDE_EVERY = 5000
// So long the chat that seems to be on screen is left to do it alone.
const OTHERS_AFTER = 2500
const WINDOW = ['hide', 'toggle', 'split']

async function ask(
  $: EngineInterface,
  server: string,
  tool: string,
  args: Record<string, unknown> = {},
): Promise<string> {
  const { content, isError } = await $.mcp.call(server, tool, args)
  const text = content.map(block => ('text' in block ? String(block.text) : '')).join('')
  if (isError) {
    throw new Error(text)
  }

  return text
}

/** Writes the app's own marks for the menu program: { "<chat id>": "working" }. */
async function send($: EngineInterface, isUrgent: boolean): Promise<void> {
  const now = await $.clock.now()
  if (now - sendingSince < STUCK_AFTER) {
    return
  }
  sendingSince = now
  const data = `${$.plugin.root}/../../../chat-menu/data`
  try {
    const path = `${data}/live.json`
    // Every chat runs this plugin, so one that finds a fresh file leaves it be.
    const written = await $.fs.stat(path).then(({ mtimeMs }) => mtimeMs, () => 0)
    if (!isUrgent && (await $.clock.now()) - written < SEND_EVERY - 500) {
      return
    }
    const [list, self] = await Promise.all([
      ask($, 'ccd_session_mgmt', 'list_sessions', { limit: CHATS }),
      ask($, 'ccd_session_mgmt', 'get_session', { session_id: 'self' }),
    ])
    const marks: Record<string, string> = {}
    for (const row of [...(JSON.parse(list) as Row[]), JSON.parse(self) as Row]) {
      const state = row.state ?? (row.isRunning ? 'working' : undefined)
      if (state !== undefined) marks[row.sessionId] = state
    }
    await $.fs.write(path, JSON.stringify(marks))
  } catch (error) {
    // Outside the desktop app there is nobody to ask; the menu then reads less.
    $.ui.log(`chat-feed: ${String(error)}`, { to: 'debug' })
    await $.fs.write(`${data}/feed-error.txt`, String(error).slice(0, 500)).catch(() => undefined)
  } finally {
    sendingSince = 0
  }
}

/** Writes the plan and its limits for the line at the bottom of the menu. */
async function sendLimits($: EngineInterface): Promise<void> {
  try {
    const path = `${$.plugin.root}/../../../chat-menu/data/account.json`
    const written = await $.fs.stat(path).then(({ mtimeMs }) => mtimeMs, () => 0)
    if ((await $.clock.now()) - written < LIMITS_EVERY - 5000) {
      return
    }
    const { plan } = JSON.parse(await ask($, 'ccd_session_mgmt', 'get_usage')) as { plan?: { status?: string } }
    if (plan?.status === 'ok') await $.fs.write(path, JSON.stringify(plan))
  } catch (error) {
    $.ui.log(`chat-feed: ${String(error)}`, { to: 'debug' })
  }
}

/** Opens the menu if it is missing. The program itself knows when not to: see Launch.cs. */
async function openMenu($: EngineInterface): Promise<void> {
  try {
    const app = `${$.plugin.root}/../../../chat-menu/app`
    // Not in the chat's own folder: that may be a downloaded project, and programs look for their parts there.
    await $.process.run([`${app}/ChatMenu.exe`, '--with-claude'], { cwd: app })
  } catch (error) {
    // Not built yet, or not on Windows.
    $.ui.log(`chat-feed: ${String(error)}`, { to: 'debug' })
  }
}

class CloudRefusal extends Error {
  constructor(readonly status: number) {
    super(`server said ${status}`)
  }
}

/** Only a chat of the desktop app has the app's tools. They connect a while after it starts, so a "no" may change. */
async function isInApp($: EngineInterface): Promise<boolean> {
  inApp ||= await ask($, 'ccd_session_mgmt', 'get_session', { session_id: 'self' }).then(() => true, () => false)

  return inApp
}

/** The state of a cloud chat in the words of live.json, by the same signs the app goes by. */
function cloudState(row: CloudRow): string {
  if (row.worker_status === 'requires_action') return 'needs_input'
  if (row.status === 'failed') return 'failed'
  const isActive = row.status === 'active'
  if (isActive && (row.worker_status === 'running' || row.status_bucket === 'working')) return 'working'
  if (row.status_bucket === 'failed') return 'failed'
  return row.unread === true ? 'unread' : 'idle'
}

/** What the menu needs of a cloud chat; undefined for a row that is something else. */
function cloudChat(row: CloudRow) {
  const kind = (row.environment_kind ?? '').toLowerCase().replace('environment_kind_', '')
  const id = /^(?:cse|session)_(\w+)$/.exec(row.id ?? '')?.[1]
  if (id === undefined || !CLOUD_KINDS.includes(kind) || row.bound_device_uuid || row.tags?.some(tag => OTHER_TAG.test(tag))) {
    return undefined
  }
  const url = row.config?.sources?.find(source => source.type === 'git_repository')?.url
  return {
    // Links to a chat are spelled this way, whatever the list calls it.
    id: `session_${id}`,
    title: row.title ?? '',
    repo: /([\w.-]+\/[\w.-]+?)(?:\.git)?\/?$/.exec(url ?? '')?.[1] ?? '',
    state: cloudState(row),
    isBlocked: row.status_bucket === 'blocked',
    asked: Number(row.user_message_count) || 0,
    created: Date.parse(row.created_at ?? '') || 0,
    last: Date.parse(row.last_event_at ?? '') || 0,
  }
}

/** All pages of the server's list: rows of other kinds take up places in it too. */
async function askCloud($: EngineInterface, auth: string): Promise<CloudRow[]> {
  const rows: CloudRow[] = []
  let cursor = ''
  for (let page = 0; page < CLOUD_PAGES; page++) {
    const { ok, status, text } = await $.http.fetch(cursor === '' ? CLOUD : `${CLOUD}&cursor=${encodeURIComponent(cursor)}`, {
      auth,
      headers: { 'anthropic-version': '2023-06-01' },
      redirect: 'manual',
      timeoutMs: 10_000,
    })
    if (!ok) throw new CloudRefusal(status)
    const { data, next_cursor } = JSON.parse(text) as { data: CloudRow[]; next_cursor?: string | null }
    rows.push(...data)
    if (!next_cursor) {
      break
    }
    cursor = next_cursor
  }

  return rows
}

/** Writes the cloud chats, which the app's tools don't list. The host adds the sign-in: this code never sees it. */
async function sendCloud($: EngineInterface): Promise<void> {
  const data = `${$.plugin.root}/../../../chat-menu/data`
  const now = await $.clock.now()
  // Shared by all the chats, each of which runs this plugin: until this time none of them asks.
  const restUntil = (until: number) => $.fs.write(`${data}/cloud.next`, String(until))
  try {
    // A chat in a plain terminal may be signed in to another account than the app.
    if (!(await isInApp($))) {
      return
    }
    const next = Number(await $.fs.read(`${data}/cloud.next`).catch(() => '0')) || 0
    // A time too far ahead was written before the computer's clock was set back.
    if (now < next && next - now <= CLOUD_REST) {
      return
    }
    await restUntil(now + CLOUD_EVERY)
    const auth = (await $.session.authorize())?.handle
    const chats = auth === undefined ? [] : (await askCloud($, auth)).map(cloudChat).filter(chat => chat !== undefined)
    await $.fs.write(`${data}/cloud.json`, JSON.stringify(chats))
    if (chats.length === 0) await restUntil(now + NO_CLOUD_EVERY)
  } catch (error) {
    // A refusal lasts; a lost connection or a stumbling server soon passes.
    const isRefused = error instanceof CloudRefusal && error.status < 500
    await restUntil(now + (isRefused ? CLOUD_REST : CLOUD_RETRY)).catch(() => undefined)
    $.ui.log(`chat-feed: ${String(error)}`, { to: 'debug' })
    await $.fs.write(`${data}/feed-error.txt`, `cloud: ${String(error).slice(0, 300)}`).catch(() => undefined)
  }
}

/** Does one thing the person pressed in the menu, through the app's own tools. */
async function act($: EngineInterface, asked: Asked, isHidden: boolean): Promise<void> {
  const session_id = asked.id ?? ''
  if (asked.action !== 'hide' && asked.action !== 'toggle' && !CHAT_ID.test(session_id)) {
    throw new Error('неизвестный чат')
  }
  switch (asked.action) {
    case 'hide':
      if (!isHidden) await ask($, 'ccd_window', 'set_sidebar_collapsed', { collapsed: true })
      return
    case 'toggle':
      await ask($, 'ccd_window', 'set_sidebar_collapsed', { collapsed: !isHidden })
      return
    case 'split':
      await ask($, 'ccd_window', 'open_session_in', { session_id, target: 'split' })
      return
    case 'archive':
      // The app refuses a pinned chat, and the finished-on-top plugin left some pinned.
      await ask($, 'ccd_sidebar', 'set_pinned', { session_id, pinned: false })
      await ask($, 'ccd_session_mgmt', 'archive_session', { session_id })
      return
    case 'unarchive':
      await ask($, 'ccd_session_mgmt', 'unarchive_session', { session_id })
      return
    case 'rename':
      await ask($, 'ccd_session_mgmt', 'set_session_title', { session_id, title: asked.title ?? '' })
      return
    case 'read':
      await ask($, 'ccd_sidebar', 'mark_completed', { session_id })
      return
    case 'unread':
      await ask($, 'ccd_sidebar', 'set_unread', { session_id, unread: true })
      return
    default:
      throw new Error(`неизвестное действие ${asked.action}`)
  }
}

/** Shows the app's sidebar, or hides it when it was there already. */
async function toggle($: EngineInterface): Promise<void> {
  const said = await ask($, 'ccd_window', 'set_sidebar_collapsed', { collapsed: false })
  if (!said.startsWith('Expanded')) await ask($, 'ccd_window', 'set_sidebar_collapsed', { collapsed: true })
}

/** Takes what the menu asked for: one small file for each press. */
async function obey($: EngineInterface): Promise<void> {
  const data = `${$.plugin.root}/../../../chat-menu/data`
  const now = await $.clock.now()
  if (obeyingSince > 0) {
    if (now - obeyingSince < STUCK_AFTER) {
      return
    }
    await $.fs.write(`${data}/feed-error.txt`, `stuck at ${step}`).catch(() => undefined)
  }
  obeyingSince = now
  try {
    const folder = `${data}/asks`
    step = 'list'
    const files = await $.fs.list(folder).then(
      all => all.map(one => one.name).filter(name => name.endsWith('.json')).sort(),
      () => [],
    )
    if (files.length === 0) {
      return
    }
    step = 'self'
    if (me === '') {
      me = (JSON.parse(await ask($, 'ccd_session_mgmt', 'get_session', { session_id: 'self' })) as Row).sessionId
    }
    let isHidden: boolean | undefined
    for (const name of files) {
      step = 'read'
      const text = await $.fs.read(`${folder}/${name}`).catch(() => undefined)
      // Another chat was quicker.
      if (text === undefined) {
        continue
      }
      const asked = JSON.parse(text) as Asked
      const age = (await $.clock.now()) - asked.at
      const isLate = asked.action !== 'hide' && age > ASK_FOR
      // A chat can't archive itself midway.
      if (isLate || (asked.action === 'archive' && asked.id === me)) {
        continue
      }
      if (WINDOW.includes(asked.action)) {
        if (asked.on !== undefined && asked.on !== me && age < OTHERS_AFTER) {
          continue
        }
        if (asked.action === 'hide') {
          if (now - hideLookedAt < HIDE_EVERY) {
            continue
          }
          hideLookedAt = now
        }
        // The person waits for this one, so no question first: the app itself says no if this chat isn't on screen.
        if (asked.action === 'toggle' && asked.on === me) {
          step = 'toggle'
          if (await toggle($).then(() => true, () => false)) {
            await $.fs.remove(`${folder}/${name}`)
          }
          continue
        }
        step = 'layout'
        const layout = JSON.parse(await ask($, 'ccd_window', 'get_window_layout')) as {
          main_window?: { sidebar_collapsed?: boolean }
          this_session?: { on_screen?: boolean }
        }
        // The app lets only the chat on screen touch the window.
        if (layout.this_session?.on_screen !== true) {
          continue
        }
        isHidden = layout.main_window?.sidebar_collapsed === true
      }
      // A move works once, so of all the chats looking here one alone gets it.
      const taken = `${folder}/${name}.taken`
      step = `take ${asked.action}`
      const isMine = await $.fs.rename(`${folder}/${name}`, taken).then(() => true, () => false)
      if (!isMine) {
        continue
      }
      step = `act ${asked.action}`
      try {
        await act($, asked, isHidden === true)
      } catch (error) {
        await $.fs.write(`${folder}/${name}.error`, error instanceof Error ? error.message : String(error))
      } finally {
        await $.fs.remove(taken)
      }
      await send($, true)
    }
  } catch (error) {
    $.ui.log(`chat-feed: ${String(error)}`, { to: 'debug' })
    await $.fs.write(`${data}/feed-error.txt`, `${step}: ${String(error).slice(0, 500)}`).catch(() => undefined)
  } finally {
    obeyingSince = 0
  }
}

export const register: Register = on => {
  on('session.start', async ($, e, next) => {
    $.clock.every(SEND_EVERY, () => send($, false))
    $.clock.every(LOOK_EVERY, () => obey($))
    $.clock.every(LIMITS_EVERY, () => sendLimits($))
    void sendLimits($)
    void openMenu($)
    // Each chat looks at a pace of its own, so that those started together don't all ask at once.
    $.clock.every(4000 + Math.random() * 3000, () => sendCloud($))
    void sendCloud($)

    return next(e)
  })

  on('turn.complete', async ($, e, next) => {
    const result = await next(e)
    if (e.agentId === undefined) {
      await send($, true)
    }

    return result
  })
}
