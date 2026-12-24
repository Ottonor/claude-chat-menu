import { atom, read, update } from 'claude-code'
import type { EngineInterface, Register } from 'claude-code'

const isOnTop = atom({ plugin: 'finished-on-top', key: 'isOnTop' } as const, false)

// These servers exist only in sessions the desktop app hosts. Elsewhere the
// call rejects, and the chat simply stays where it is.
const isPinned = async ($: EngineInterface): Promise<boolean> => {
  const { content, isError } = await $.mcp.call('ccd_session_mgmt', 'get_session', {
    session_id: 'self',
  })
  const text = content.map(block => ('text' in block ? String(block.text) : '')).join('')
  if (isError) {
    throw new Error(text)
  }

  return (JSON.parse(text) as { pinned?: boolean }).pinned === true
}

const setPinned = async ($: EngineInterface, pinned: boolean): Promise<void> => {
  const { content, isError } = await $.mcp.call('ccd_sidebar', 'set_pinned', {
    session_id: 'self',
    pinned,
  })
  if (isError) {
    throw new Error(content.map(block => ('text' in block ? String(block.text) : '')).join(''))
  }
}

const raise = async ($: EngineInterface): Promise<void> => {
  try {
    // A chat the person pinned stays theirs: never marked, so never unpinned.
    if ((await read($, isOnTop)) || (await isPinned($))) {
      return
    }
    await setPinned($, true)
    await update($, isOnTop, () => true, { lasts: 'transcript' })
  } catch (error) {
    $.ui.log(`finished-on-top: could not pin: ${String(error)}`, { to: 'debug' })
  }
}

const lower = async ($: EngineInterface): Promise<void> => {
  try {
    if (!(await read($, isOnTop))) {
      return
    }
    await setPinned($, false)
    await update($, isOnTop, () => false, { lasts: 'transcript' })
  } catch (error) {
    $.ui.log(`finished-on-top: could not unpin: ${String(error)}`, { to: 'debug' })
  }
}

export const register: Register = on => {
  on('turn.start', async ($, e, next) => {
    if (e.agentId === undefined) {
      await lower($)
    }

    return next(e)
  })

  on('turn.complete', async ($, e, next) => {
    // Stopping a chat yourself means you are already looking at it.
    if (e.agentId === undefined && !e.isAborted) {
      await raise($)
    }

    return next(e)
  })

  on('ui.render', { component: 'AbovePrompt' }, async ($, e, next) => {
    if (e.props.hasSurvey || !(await read($, isOnTop))) {
      return next(e)
    }

    const { Box, Button, Text } = $.ui.resolve(e)

    return (
      <Box gap="sm" justifyContent="space-between">
        <Text dimColor>Чат закончил и поднят наверх</Text>
        <Button key="lower" label="Убрать сверху" onPress={() => lower($)} />
      </Box>
    )
  })
}
