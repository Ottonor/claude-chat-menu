import { expect, test } from 'claude-code/testing'

const BAND = {
  plugin: 'finished-on-top',
  component: 'AbovePrompt',
  surface: 'desktop',
  props: { hasSurvey: false },
} as const

const END = { answer: 'ok', durationMs: 1, turnId: 't' } as const

const app = (on: any, pinned = false, isDown = false) => {
  const world = { pinned, calls: 0 }
  on('mcp.call', (_: unknown, e: any) => {
    if (isDown) return { value: { content: [{ type: 'text', text: 'no server' }], isError: true } }
    if (e.tool === 'set_pinned') {
      world.pinned = e.args.pinned
      world.calls += 1
    }
    return { value: { content: [{ type: 'text', text: JSON.stringify({ pinned: world.pinned }) }], isError: false } }
  })
  on('ui.log', () => ({ value: undefined }))
  on('turn.start', (_: unknown, e: any) => ({ turnId: e.turnId }))
  on('turn.complete', (_: unknown, e: any) => ({ text: e.answer }))
  return world
}

test('pins when finished, unpins on the next message', async ($: any, on) => {
  const world = app(on)
  await $.turn.complete({ ...END, reason: 'answer', isAborted: false })
  expect(world.pinned).toBe(true)
  await $.turn.start({ text: 'hi', turnId: 't2' })
  expect(world.pinned).toBe(false)
})

test('a failed turn is raised too', async ($: any, on) => {
  const world = app(on)
  await $.turn.complete({ ...END, reason: 'error', isAborted: false })
  expect(world.pinned).toBe(true)
})

test("the person's own pin is left alone", async ($: any, on) => {
  const world = app(on, true)
  await $.turn.complete({ ...END, reason: 'answer', isAborted: false })
  await $.turn.start({ text: 'hi', turnId: 't2' })
  expect(world.pinned).toBe(true)
  expect(world.calls).toBe(0)
})

test('an interrupted turn and a subagent do not raise the chat', async ($: any, on) => {
  const world = app(on)
  await $.turn.complete({ ...END, reason: 'aborted', isAborted: true })
  await $.turn.complete({ ...END, reason: 'answer', isAborted: false, agentId: 'a1' })
  expect(world.calls).toBe(0)
})

test('without the desktop app the turn still ends', async ($: any, on) => {
  app(on, false, true)
  const done = await $.turn.complete({ ...END, reason: 'answer', isAborted: false })
  expect(done.text).toBe('ok')
})

test('the button takes the chat off the top', async ($: any, on) => {
  const world = app(on)
  await $.turn.complete({ ...END, reason: 'answer', isAborted: false })
  const ui = await $.ui.mount(BAND)
  await ui.press({ key: 'lower' })
  expect(world.pinned).toBe(false)
  await ui.unmount()
})
