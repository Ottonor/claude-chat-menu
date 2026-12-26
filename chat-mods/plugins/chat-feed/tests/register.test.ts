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
    cloud: undefined as any[] | undefined,
    cloudWrites: [] as any[],
    cloudNext: '0',
    status: 403,
    pages: 1,
    asked: [] as any[],
    isSignedIn: true,
    isDown,
    put: (name: string, asked: object) => {
      world.files[name] = JSON.stringify({ at: world.clock.now(), ...asked })
    },
  }
  const name = (path: string) => path.split(/[\\/]/).pop()!
  on('mcp.call', (_: unknown, { tool, args }: any) => {
    const text = (body: unknown, isError = world.isDown) => ({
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
  on('fs.read', (_: unknown, e: any) => ({
    value: e.path.endsWith('cloud.next') ? world.cloudNext : world.files[name(e.path)],
  }))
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
    else if (e.path.endsWith('cloud.next')) world.cloudNext = e.text
    else if (e.path.endsWith('cloud.json')) world.cloudWrites.push(JSON.parse(e.text))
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
  on('session.authorize', () => ({ value: world.isSignedIn ? { handle: 'h', kind: 'oauth' } : null }))
  on('http.fetch', (_: unknown, e: any) => {
    world.asked.push(e)
    const ok = world.cloud !== undefined
    const page = Number(/cursor=p(\d)/.exec(e.url)?.[1] ?? 1)
    const next_cursor = page < world.pages ? `p${page + 1}` : undefined
    return { value: { ok, status: ok ? 200 : world.status, headers: {}, text: JSON.stringify({ data: world.cloud, next_cursor }) } }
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

const ROW = {
  id: 'cse_01Ab', title: 'Чат', status: 'active', status_bucket: 'completed', worker_status: 'idle',
  environment_kind: 'anthropic_cloud', unread: false, user_message_count: '3', tags: [],
  created_at: '2026-12-26T10:00:00Z', last_event_at: '2026-12-26T11:00:00Z',
  config: { sources: [{ type: 'git_repository', url: 'https://github.com/one/two.git' }] },
}

test('writes the cloud chats, and only those', async ($: any, on) => {
  const world = app(on)
  world.cloud = [
    ROW,
    { ...ROW, id: 'cse_02', environment_kind: 'bridge' },
    { ...ROW, id: 'cse_03', tags: ['cowork-remote'] },
    { ...ROW, id: 'cse_04', tags: ['config:chat-at-ccr'] },
    { ...ROW, id: 'cse_05', bound_device_uuid: 'x' },
    { ...ROW, id: '../06' },
  ]
  await $.session.start(START)
  await world.clock.advance(10)
  expect(world.cloudWrites).toEqual([[{
    id: 'session_01Ab', title: 'Чат', repo: 'one/two', state: 'idle', isBlocked: false, asked: 3,
    created: Date.parse(ROW.created_at), last: Date.parse(ROW.last_event_at),
  }]])
  expect(world.asked.length).toBe(1)
  expect(world.asked[0].url.startsWith('https://api.anthropic.com/')).toBe(true)
})

test('tells the states of cloud chats apart', async ($: any, on) => {
  const world = app(on)
  world.cloud = [
    { ...ROW, worker_status: 'running' },
    { ...ROW, worker_status: 'requires_action', status_bucket: 'working' },
    { ...ROW, status_bucket: 'working' },
    { ...ROW, status_bucket: 'working', status: 'paused' },
    { ...ROW, status: 'failed' },
    { ...ROW, unread: true },
    { ...ROW, unread: true, status_bucket: 'blocked' },
  ]
  await $.session.start(START)
  await world.clock.advance(10)
  expect(world.cloudWrites[0].map((chat: any) => chat.state)).toEqual(
    ['working', 'needs_input', 'working', 'idle', 'failed', 'unread', 'unread'])
  expect(world.cloudWrites[0].map((chat: any) => chat.isBlocked).indexOf(true)).toBe(6)
})

test('after a refusal the server is left alone for a while', async ($: any, on) => {
  const world = app(on)
  await $.session.start(START)
  await world.clock.advance(290_000)
  expect(world.asked.length).toBe(1)
  await world.clock.advance(20_000)
  expect(world.asked.length).toBe(2)
  expect(world.cloudWrites).toEqual([])
})

test('a stumbling server is asked again within a minute', async ($: any, on) => {
  const world = app(on)
  world.status = 502
  await $.session.start(START)
  await world.clock.advance(40_000)
  expect(world.asked.length).toBe(1)
  await world.clock.advance(20_000)
  expect(world.asked.length).toBe(2)
})

test('without a claude.ai account nothing is asked, and no old list stays', async ($: any, on) => {
  const world = app(on)
  world.isSignedIn = false
  await $.session.start(START)
  await world.clock.advance(1000)
  expect(world.asked).toEqual([])
  expect(world.cloudWrites).toEqual([[]])
})

test('a chat outside the app asks nothing and leaves the list alone', async ($: any, on) => {
  const world = app(on, true)
  world.cloud = [ROW]
  await $.session.start(START)
  await world.clock.advance(60_000)
  expect(world.asked).toEqual([])
  expect(world.cloudWrites).toEqual([])
})

test('asks for the cloud chats once the tools of the app have connected', async ($: any, on) => {
  const world = app(on, true)
  world.cloud = [ROW]
  await $.session.start(START)
  await world.clock.advance(10_000)
  expect(world.asked).toEqual([])
  expect(world.cloudNext).toBe('0')
  world.isDown = false
  await world.clock.advance(8000)
  expect(world.cloudWrites.length).toBe(1)
})

test('while another chat has just asked, this one waits', async ($: any, on) => {
  const world = app(on)
  world.cloud = [ROW]
  world.cloudNext = String(world.clock.now() + 14_000)
  await $.session.start(START)
  await world.clock.advance(13_000)
  expect(world.asked).toEqual([])
  await world.clock.advance(9000)
  expect(world.asked.length).toBe(1)
})

test('takes the further pages too, but not without end', async ($: any, on) => {
  const world = app(on)
  world.cloud = [ROW]
  world.pages = 9
  await $.session.start(START)
  await world.clock.advance(10)
  expect(world.asked.length).toBe(3)
  expect(world.cloudWrites[0].length).toBe(3)
})

test('an empty list is asked for once a minute, a full one four times', async ($: any, on) => {
  const world = app(on)
  world.cloud = []
  await $.session.start(START)
  await world.clock.advance(59_000)
  expect(world.asked.length).toBe(1)
  await world.clock.advance(9000)
  expect(world.asked.length).toBe(2)
  world.cloud = [ROW]
  await world.clock.advance(140_000)
  expect(world.asked.length > 5).toBe(true)
})
