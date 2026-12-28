import type { EngineInterface, Register } from 'claude-code'

const SEND_EVERY = 3000
const LOOK_EVERY = 150
const LIMITS_EVERY = 60_000
// The app's answer about every chat outgrew what a call may return. The rest are long idle.
const CHATS = 60
// A call that never comes back must not stop the marks for good.
const STUCK_AFTER = 20_000
const ASK_FOR = 15_000
const CHAT_ID = /^local_[0-9a-f-]+$/

type Row = { sessionId: string; state?: string; isRunning?: boolean }
type Asked = { action: string; at: number; id?: string; title?: string; on?: string }

let sendingSince = 0
let obeyingSince = 0
let step = ''
let me = ''
let hideLookedAt = 0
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
