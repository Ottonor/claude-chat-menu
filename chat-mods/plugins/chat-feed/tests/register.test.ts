import { expect, mock, test } from 'claude-code/testing'

const END = { answer: 'ok', durationMs: 1, turnId: 't', reason: 'answer', isAborted: false } as const
const START = { cwd: '/', surface: 'desktop', isInteractive: true } as const
const CHAT = 'local_0a'

const app = (on: any, isDown = false) => {
  const world = {
    clock: mock.clock(on, { now: 1_000_000 }),
    writes: [] as any[],
    mtimeMs: 0,
    files: {} as Record<string, string>,
    calls: [] as string[],
    runs: [] as { argv: string[]; cwd?: string }[],
    isUnbuilt: false,
    isHidden: false,
    isOnScreen: true,
    refuses: '',
    put: (name: string, asked: object) => {
      world.files[name] = JSON.stringify({ at: world.clock.now(), ...asked })
    },
  }
  const name = (path: string) => path.split(/[\\/]/).pop()!
  on('mcp.call', (_: unknown, { tool, args }: any) => {
    const text = (body: unknown, isError = isDown) => ({
      value: { content: [{ type: 'text', text: typeof body === 'string' ? body : JSON.stringify(body) }], isError },
    })
    if (tool === 'list_sessions') return text([{ sessionId: 'local_a', state: 'unread' }, { sessionId: 'local_b' }])
    if (tool === 'get_session') return text({ sessionId: 'local_me', isRunning: true })
    if (tool === 'get_usage') return text({ plan: { status: 'ok', plan: 'Ultra', windows: [] } })
    if (tool === 'get_window_layout')
      return text({
        main_window: { sidebar_collapsed: world.isHidden },
        this_session: { on_screen: world.isOnScreen, session_id: 'local_me' },
      })
    world.calls.push(`${tool} ${args.session_id ?? args.collapsed}`)
    if (tool === world.refuses) return text('нельзя', true)
    if (tool === 'set_sidebar_collapsed') {
      const isSame = world.isHidden === args.collapsed
      world.isHidden = args.collapsed
      return text(isSame ? 'The sidebar is already so.' : args.collapsed ? 'Collapsed the sidebar.' : 'Expanded the sidebar.')
    }
    return text('ok')
  })
  on('fs.stat', () => ({ value: { kind: 'file', size: 1, mtimeMs: world.mtimeMs, isLink: false, version: 1 } }))
  on('fs.list', () => ({
    value: Object.keys(world.files).map(one => ({ name: one, kind: 'file', size: 1, mtimeMs: 0, isLink: false })),
  }))
  on('fs.read', (_: unknown, e: any) => ({ value: world.files[name(e.path)] }))
  on('fs.rename', (_: unknown, e: any) => {
    world.files[name(e.to)] = world.files[name(e.from)]!
    delete world.files[name(e.from)]
    return { value: undefined }
  })
  on('fs.remove', (_: unknown, e: any) => {
    delete world.files[name(e.path)]
    return { value: undefined }
  })
  on('fs.write', (_: unknown, e: any) => {
    if (e.path.endsWith('.error')) world.files[name(e.path)] = e.text
    else if (e.path.endsWith('live.json')) {
      world.writes.push(JSON.parse(e.text))
      world.mtimeMs = world.clock.now()
    }
    return { value: undefined }
  })
  on('process.run', (_: unknown, { argv, init }: any) => {
    world.runs.push({ argv, cwd: init?.cwd })
    if (world.isUnbuilt) throw new Error('ENOENT')
    return { value: { exitCode: 0, stdout: '', stderr: '' } }
  })
  on('ui.log', () => ({ value: undefined }))
  on('session.start', () => ({ cwd: '/' }))
  on('turn.complete', (_: unknown, e: any) => ({ text: e.answer }))
  return world
}

test('writes the marks as a turn ends', async ($: any, on) => {
  const world = app(on)
  await $.turn.complete(END)
  expect(world.writes).toEqual([{ local_a: 'unread', local_me: 'working' }])
})

test('a starting chat opens the menu once, from its own folder', async ($: any, on) => {
  const world = app(on)
  await $.session.start(START)
  await world.clock.advance(10_000)
  expect(world.runs.length).toBe(1)
  const { argv, cwd } = world.runs[0]!
  expect(argv).toEqual([`${cwd}/ChatMenu.exe`, '--with-claude'])
  expect(cwd!.endsWith('/chat-menu/app')).toBe(true)
})

test('a chat starts and sends its marks without the menu built', async ($: any, on) => {
  const world = app(on)
  world.isUnbuilt = true
  await $.session.start(START)
  await world.clock.advance(3000)
  expect(world.writes.length).toBe(1)
})

test('a subagent ending sends nothing', async ($: any, on) => {
  const world = app(on)
  await $.turn.complete({ ...END, agentId: 'a1' })
  expect(world.writes.length).toBe(0)
})

test('outside the app the turn still ends', async ($: any, on) => {
  const world = app(on, true)
  expect((await $.turn.complete(END)).text).toBe('ok')
  expect(world.writes.length).toBe(0)
})

test('a fresh file from another chat is left alone, an old one is renewed', async ($: any, on) => {
  const world = app(on)
  world.mtimeMs = world.clock.now() + 2900
  await $.session.start(START)
  await world.clock.advance(3000)
  expect(world.writes.length).toBe(0)
  await world.clock.advance(3000)
  expect(world.writes.length).toBe(1)
})

test('hides the app sidebar once, then leaves it to the person', async ($: any, on) => {
  const world = app(on)
  world.put('1.json', { action: 'hide' })
  await $.session.start(START)
  await world.clock.advance(1000)
  expect(world.isHidden).toBe(true)
  expect(world.files).toEqual({})
  world.isHidden = false
  await world.clock.advance(5000)
  expect(world.isHidden).toBe(false)
})

test('a chat that is not on screen leaves window asks to the one that is', async ($: any, on) => {
  const world = app(on)
  world.isOnScreen = false
  world.put('1.json', { action: 'toggle' })
  world.put('2.json', { action: 'archive', id: CHAT })
  await $.session.start(START)
  await world.clock.advance(1000)
  expect(world.calls).toEqual([`set_pinned ${CHAT}`, `archive_session ${CHAT}`])
  expect(Object.keys(world.files)).toEqual(['1.json'])
})

test('a chat never archives itself, and a late ask is dropped', async ($: any, on) => {
  const world = app(on)
  world.put('1.json', { action: 'archive', id: 'local_me' })
  world.put('2.json', { action: 'unread', id: CHAT, at: 1 })
  await $.session.start(START)
  await world.clock.advance(1000)
  expect(world.calls).toEqual([])
})

test("the app's refusal comes back to the menu", async ($: any, on) => {
  const world = app(on)
  world.refuses = 'archive_session'
  world.put('1.json', { action: 'archive', id: CHAT })
  await $.session.start(START)
  await world.clock.advance(1000)
  expect(world.files).toEqual({ '1.json.error': 'нельзя' })
})

test('a wrong chat id reaches no tool', async ($: any, on) => {
  const world = app(on)
  world.put('1.json', { action: 'archive', id: 'self' })
  await $.session.start(START)
  await world.clock.advance(1000)
  expect(world.calls).toEqual([])
  expect(world.files['1.json.error']).toBe('неизвестный чат')
})

test('the chat named in a window ask does it, the others wait their turn', async ($: any, on) => {
  const world = app(on)
  await $.session.start(START)
  world.put('1.json', { action: 'toggle', on: 'local_other' })
  await world.clock.advance(1000)
  expect(world.calls).toEqual([])
  await world.clock.advance(2500)
  expect(world.calls).toEqual(['set_sidebar_collapsed true'])
})

test('the chat on screen shows the sidebar with one call, and hides it the next time', async ($: any, on) => {
  const world = app(on)
  world.isHidden = true
  await $.session.start(START)
  world.put('1.json', { action: 'toggle', on: 'local_me' })
  await world.clock.advance(450)
  expect(world.calls).toEqual(['set_sidebar_collapsed false'])
  expect(world.files).toEqual({})
  world.put('2.json', { action: 'toggle', on: 'local_me' })
  await world.clock.advance(450)
  expect(world.isHidden).toBe(true)
})
