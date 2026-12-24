import { expect, mock, test } from 'claude-code/testing'

const PANE = {
  plugin: 'chat-panel',
  component: 'Pane',
  requestId: 'chats',
  surface: 'desktop',
  props: {
    title: 'Чаты',
    isFocused: false,
    bodyColumns: 50,
    placement: 'dock',
    scroll: { offset: 0, bodyRows: 40 },
    view: {},
  },
} as const

const id = (n: number) => `local_00000000-0000-0000-0000-${String(n).padStart(12, '0')}`
const NOW = Date.parse('2026-12-24T12:00:00Z')

const app = (on: any, { sections = true, isDown = false } = {}) => {
  const world = {
    clock: mock.clock(on, { now: NOW }),
    sections: sections ? [{ id: 'cg-1', kind: 'manual', name: 'Мои чаты' }] : ([] as any[]),
    rows: [
      { sessionId: id(1), title: 'Музыка', cwd: 'D:\\P\\Music', state: 'unread', group: { id: 'cg-1' } },
      { sessionId: id(2), title: 'Сеть', cwd: 'D:\\P\\Game', state: 'working', group: null },
      { sessionId: id(3), title: 'Лаги', cwd: 'D:\\P\\Game', state: 'failed', group: null },
      ...Array.from({ length: 25 }, (_, n) => ({
        sessionId: id(100 + n), title: `Старый ${n}`, cwd: 'D:\\P\\Music', state: 'idle', group: null,
      })),
    ].map(row => ({ ...row, lastActivityAt: '2026-12-24T11:30:00Z' })) as any[],
    ran: [] as any[],
    toasts: [] as string[],
    opened: 0,
    isCollapsed: false,
  }
  const self = { sessionId: id(9), title: 'Этот', cwd: 'D:\\P\\X', state: 'working', group: null, lastActivityAt: '2026-12-24T12:00:00Z' }
  const text = (value: unknown, isError = false) => ({
    value: { content: [{ type: 'text', text: typeof value === 'string' ? value : JSON.stringify(value) }], isError },
  })
  on('mcp.call', (_: unknown, { tool, args }: any) => {
    if (isDown) return text('нет сервера', true)
    if (tool === 'list_sections') return text(world.sections)
    if (tool === 'list_sessions') return text(world.rows)
    if (tool === 'get_session') return text(self)
    if (tool === 'get_layout') return text('{"views":[{}]}')
    if (tool === 'get_window_layout') return text({ main_window: { sidebar_collapsed: world.isCollapsed } })
    if (tool === 'set_sidebar_collapsed') {
      world.isCollapsed = args.collapsed
      return text('ok')
    }
    if (tool === 'create_section') {
      const made = { id: 'cg-9', kind: 'manual', name: args.name }
      world.sections.push(made)
      return text(made)
    }
    if (tool === 'move_sessions') {
      for (const row of world.rows)
        if (args.session_ids.includes(row.sessionId))
          row.group = args.section_id === 'sessions' ? null : { id: args.section_id }
      return text('ok')
    }
    if (tool === 'set_session_title') {
      world.rows.find(row => row.sessionId === args.session_id).title = args.title
      return text('ok')
    }
    return text(`unexpected ${tool}`, true)
  })
  mock.store(on)
  on('ui.panes', () => ({ value: [{ id: 'chats', title: 'Чаты', isShown: true, isFocused: false, isPlaced: true }] }))
  on('process.run', (_: unknown, e: any) => {
    world.ran.push(e.argv ?? e)
    return { value: { exitCode: 0, stdout: '', stderr: '' } }
  })
  on('command.register', () => ({ value: { command: 'chats' } }))
  on('ui.open', () => { world.opened += 1; return { value: { isPlaced: true } } })
  on('ui.toast', (_: unknown, e: any) => { world.toasts.push(e.text); return { value: undefined } })
  on('session.start', (_: unknown, e: any) => ({ cwd: e.cwd }))
  return world
}

const start = async ($: any) => {
  await $.session.start({ cwd: '/', surface: 'desktop', isInteractive: true })
  await $.command.run({ command: 'chats', args: '' })
  await new Promise<void>(done => { let n = 0; const go = (): unknown => (n++ < 200 ? Promise.resolve().then(go) : done()); go() })
  return $.ui.mount(PANE)
}
const has = async (ui: any, text: RegExp) => (await ui.find({ type: 'Text', text })) !== undefined

test('Main shows only my picks and says others finished', async ($: any, on) => {
  app(on)
  const ui = await start($)
  expect(await has(ui, /Музыка/)).toBe(true)
  expect(await has(ui, /Сеть/)).toBe(false)
  expect((await ui.find({ key: 'elsewhere' }))?.text).toContain('1')
  expect((await ui.find({ key: 'tab-main' }))?.text).toContain('Основные 1')
  await ui.unmount()
})

test('All shows every chat, a page of old ones at a time', async ($: any, on) => {
  app(on)
  const ui = await start($)
  await ui.press({ key: 'tab-all' })
  expect(await has(ui, /Сеть/)).toBe(true)
  expect(await has(ui, /Старый 24/)).toBe(false)
  await ui.press({ key: 'more' })
  expect(await has(ui, /Старый 24/)).toBe(true)
  await ui.unmount()
})

test('search narrows All', async ($: any, on) => {
  app(on)
  const ui = await start($)
  await ui.press({ key: 'tab-all' })
  await ui.input({ key: 'search', text: 'лаги', kind: 'change' })
  expect(await has(ui, /Лаги/)).toBe(true)
  expect(await has(ui, /Сеть/)).toBe(false)
  await ui.unmount()
})

test('the star adds a chat to Main and takes it out', async ($: any, on) => {
  const world = app(on, { sections: false })
  const ui = await start($)
  await ui.press({ key: 'tab-all' })
  await ui.press({ key: `main-${id(2)}` })
  expect(world.rows[1].group).toEqual({ id: 'cg-9' })
  expect(world.sections[0].name).toBe('Основные')
  await ui.press({ key: `main-${id(2)}` })
  expect(world.rows[1].group).toBe(null)
  await ui.unmount()
})

test('a press opens the chat by its link', async ($: any, on) => {
  const world = app(on)
  const ui = await start($)
  await ui.press({ key: `open-${id(1)}` })
  expect(JSON.stringify(world.ran)).toContain(`claude://claude.ai/epitaxy/${id(1)}`)
  expect(world.toasts).toEqual([])
  await ui.unmount()
})

test('the menu button hides the app sidebar and brings it back', async ($: any, on) => {
  const world = app(on)
  const ui = await start($)
  await ui.press({ key: 'menu' })
  expect(world.isCollapsed).toBe(true)
  await ui.press({ key: 'menu' })
  expect(world.isCollapsed).toBe(false)
  await ui.unmount()
})

test('a chat can be renamed', async ($: any, on) => {
  const world = app(on)
  const ui = await start($)
  await ui.press({ key: `edit-${id(1)}` })
  await ui.input({ key: `name-${id(1)}`, text: 'Песни', kind: 'submit' })
  expect(world.rows[0].title).toBe('Песни')
  await ui.unmount()
})

test('outside the app the pane says why it is empty', async ($: any, on) => {
  app(on, { isDown: true })
  const ui = await start($)
  expect(await has(ui, /Не получилось загрузить/)).toBe(true)
  await ui.unmount()
})

test('each status wears its tag, and the rest are grouped by project', async ($: any, on) => {
  app(on)
  const ui = await start($)
  await ui.press({ key: 'tab-all' })
  for (const word of [/^Закончил$/, /^Ошибка$/, /^Работает$/, /^Music$/]) {
    expect(await has(ui, word)).toBe(true)
  }
  await ui.unmount()
})

const settle = () =>
  new Promise<void>(done => {
    let n = 0
    const go = (): unknown => (n++ < 200 ? Promise.resolve().then(go) : done())
    go()
  })

test('the pane opens by itself where there are chats', async ($: any, on) => {
  const world = app(on)
  await $.session.start({ cwd: '/', surface: 'desktop', isInteractive: true })
  await settle()
  expect(world.opened).toBe(1)
})

test('the pane stays closed in a plain terminal', async ($: any, on) => {
  const world = app(on, { isDown: true })
  await $.session.start({ cwd: '/', surface: 'terminal', isInteractive: true })
  await settle()
  expect(world.opened).toBe(0)
})

test('the app sidebar is left alone unless the button hid it', async ($: any, on) => {
  const world = app(on)
  const ui = await start($)
  await world.clock.advance(20_000)
  expect(world.isCollapsed).toBe(false)
  await ui.unmount()
})
