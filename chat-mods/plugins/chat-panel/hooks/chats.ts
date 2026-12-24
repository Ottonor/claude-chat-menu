import type { EngineInterface } from 'claude-code'

import type { Chat, ChatStatus } from '../types'

// The sidebar section that holds the person's picks. It is the one record of
// them, so a chat dragged there in the sidebar shows up here and vice versa.
const MAIN_NAMES = ['Основные', 'Мои чаты']
const STATUSES: readonly string[] = ['needs_input', 'failed', 'unread', 'working', 'idle']

type Row = {
  sessionId: string
  title?: string
  cwd?: string
  state?: string
  lastActivityAt?: string
  isArchived?: boolean
  group?: { id: string; name: string } | null
}

type Section = { id: string; kind: string; name: string }

export async function call(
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

const ago = (then: string | undefined, now: number): string => {
  const minutes = Math.floor((now - Date.parse(then ?? '')) / 60_000)
  if (Number.isNaN(minutes)) return ''
  if (minutes < 1) return 'только что'
  if (minutes < 60) return `${minutes} мин`
  if (minutes < 60 * 24) return `${Math.floor(minutes / 60)} ч`

  return `${Math.floor(minutes / 60 / 24)} дн`
}

const toChat = (row: Row, mainId: string | undefined, now: number, isSelf: boolean): Chat => ({
  id: row.sessionId,
  title: row.title || 'Без названия',
  project: (row.cwd ?? '').split(/[\\/]/).filter(Boolean).pop() ?? '',
  status: (STATUSES.includes(row.state ?? '') ? row.state : 'idle') as ChatStatus,
  age: ago(row.lastActivityAt, now),
  isMain: mainId !== undefined && row.group?.id === mainId,
  isSelf,
})

async function findMain($: EngineInterface): Promise<string | undefined> {
  const sections = JSON.parse(await call($, 'ccd_sidebar', 'list_sections')) as Section[]
  for (const name of MAIN_NAMES) {
    const found = sections.find(one => one.kind === 'manual' && one.name === name)
    if (found) return found.id
  }

  return undefined
}

export async function loadChats($: EngineInterface): Promise<Chat[]> {
  const [mainId, list, self, now] = await Promise.all([
    findMain($),
    call($, 'ccd_session_mgmt', 'list_sessions', { limit: 500 }),
    call($, 'ccd_session_mgmt', 'get_session', { session_id: 'self' }),
    $.clock.now(),
  ])
  const me = JSON.parse(self) as Row
  const others = (JSON.parse(list) as Row[]).filter(row => row.sessionId !== me.sessionId)

  return [
    toChat(me, mainId, now, true),
    ...others.map(row => toChat(row, mainId, now, false)),
  ]
}

/** Whether the person has this chat open in some window right now. */
export async function isOnScreen($: EngineInterface): Promise<boolean> {
  return !/"views":\s*\[\s*\]/.test(await call($, 'ccd_view', 'get_layout'))
}

export async function setMain($: EngineInterface, chat: Chat, isMain: boolean): Promise<void> {
  let section = 'sessions'
  if (isMain) {
    section =
      (await findMain($)) ??
      (JSON.parse(
        await call($, 'ccd_sidebar', 'create_section', { name: MAIN_NAMES[0] }),
      ) as Section).id
  }
  await call($, 'ccd_sidebar', 'move_sessions', { session_ids: [chat.id], section_id: section })
}

export async function rename($: EngineInterface, chat: Chat, title: string): Promise<void> {
  await call($, 'ccd_session_mgmt', 'set_session_title', { session_id: chat.id, title })
}

// What the person last chose with the menu button, kept across chats.
const MENU = 'isMenuWanted'

/** Hides the app's own sidebar where the person hid it with the button before. */
export async function hideMenu($: EngineInterface): Promise<void> {
  if ((await $.store.get(MENU)) === false) {
    await call($, 'ccd_window', 'set_sidebar_collapsed', { collapsed: true })
  }
}

/** Hides the app's own sidebar, or brings it back, and remembers which. */
export async function toggleMenu($: EngineInterface): Promise<void> {
  const layout = JSON.parse(await call($, 'ccd_window', 'get_window_layout')) as {
    main_window?: { sidebar_collapsed?: boolean }
  }
  const collapsed = layout.main_window?.sidebar_collapsed !== true
  await call($, 'ccd_window', 'set_sidebar_collapsed', { collapsed })
  await $.store.set(MENU, !collapsed)
}

/** Opens a chat through the app's own link, as a click on one elsewhere does. */
export async function openChat($: EngineInterface, chat: Chat): Promise<void> {
  if (!/^local_[0-9a-f-]+$/.test(chat.id)) {
    throw new Error('неизвестный адрес чата')
  }
  const link = `claude://claude.ai/epitaxy/${chat.id}`
  const { exitCode, stderr } = await $.process.run([
    // By its full path, so a file of the same name in a project is never taken instead.
    'C:\\Windows\\System32\\rundll32.exe',
    'url.dll,FileProtocolHandler',
    link,
  ])
  if (exitCode !== 0) {
    throw new Error(stderr || `код ${exitCode}`)
  }
}
