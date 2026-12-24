import { atom, read, update } from 'claude-code'
import type { EngineInterface, Register } from 'claude-code'

import type { Chat, ChatStatus, Tab } from '../types'
import { hideMenu, isOnScreen, loadChats, openChat, rename, setMain, toggleMenu } from './chats'

const PANE = 'chats'
const TITLE = 'Чаты'
const PAGE = 20
const EVERY = 'Все проекты'

const chats = atom({ plugin: 'chat-panel', key: 'chats' } as const, null)
const tab = atom({ plugin: 'chat-panel', key: 'tab' } as const, 'main')
const query = atom({ plugin: 'chat-panel', key: 'query' } as const, '')
const project = atom({ plugin: 'chat-panel', key: 'project' } as const, EVERY)
const limit = atom({ plugin: 'chat-panel', key: 'limit' } as const, PAGE)
const editing = atom({ plugin: 'chat-panel', key: 'editing' } as const, null)
const problem = atom({ plugin: 'chat-panel', key: 'problem' } as const, null)

// Soft fills that sit on a light and a dark page alike.
const TINT = {
  warning: 'rgba(217, 145, 20, 0.16)',
  error: 'rgba(214, 69, 58, 0.16)',
  success: 'rgba(46, 160, 92, 0.16)',
  claude: 'rgba(217, 119, 87, 0.16)',
}
const SUNK = 'rgba(128, 128, 128, 0.10)'
const RAISED = 'rgba(128, 128, 128, 0.24)'

const TAG: Partial<Record<ChatStatus, { word: string; color: keyof typeof TINT }>> = {
  needs_input: { word: 'Ждёт тебя', color: 'warning' },
  failed: { word: 'Ошибка', color: 'error' },
  unread: { word: 'Закончил', color: 'success' },
  working: { word: 'Работает', color: 'claude' },
}

const needsYou = (chat: Chat): boolean =>
  chat.status === 'needs_input' || chat.status === 'failed' || chat.status === 'unread'

let isLoading = false
let isStale = false

const refresh = async ($: EngineInterface): Promise<void> => {
  // A load under way may have read the app before the change that asked for
  // this one, so it is followed by another.
  if (isLoading) {
    isStale = true
    return
  }
  isLoading = true
  try {
    const next = await loadChats($)
    if (JSON.stringify(next) !== JSON.stringify(await read($, chats))) {
      await update($, chats, () => next)
    }
    if ((await read($, problem)) !== null) await update($, problem, () => null)
  } catch (error) {
    const text = String(error)
    if ((await read($, problem)) !== text) await update($, problem, () => text)
  } finally {
    isLoading = false
  }
  if (isStale) {
    isStale = false
    await refresh($)
  }
}

// Every open chat runs this mod, so the one on screen asks the app each tick
// and the others only now and then.
let ticks = 0
let isOpened = false
let isMenuSettled = false

// The app's servers may connect after the session starts, and a terminal has
// none: the pane opens once there are chats to show, and never without.
const openWhenReady = async ($: EngineInterface): Promise<void> => {
  await refresh($)
  if ((await read($, problem)) === null && (await read($, chats)) !== null) {
    isOpened = true
    await $.ui.open({ id: PANE, title: TITLE })
  }
}

const tick = async ($: EngineInterface): Promise<void> => {
  try {
    if (!isOpened) {
      ticks += 1
      if (ticks <= 12) await openWhenReady($)
      return
    }
    const isShown = (await $.ui.panes()).some(pane => pane.id === PANE && pane.isShown)
    ticks += 1
    const isVisible = isShown && (await isOnScreen($))
    // Once a chat, and only with the pane in view, so a list is always there.
    if (isVisible && !isMenuSettled) {
      isMenuSettled = true
      await hideMenu($)
    }
    if (isVisible || (isShown && ticks % 12 === 0)) await refresh($)
  } catch (error) {
    $.ui.log(`chat-panel: ${String(error)}`, { to: 'debug' })
  }
}

const act = async ($: EngineInterface, what: string, run: () => Promise<unknown>) => {
  try {
    await run()
  } catch (error) {
    $.ui.toast(`${what}: ${String(error)}`)
  }
  await refresh($)
}

export const register: Register = on => {
  on('session.start', async ($, e, next) => {
    await $.command.register({ name: 'chats', description: 'Открыть панель чатов' })
    void openWhenReady($)
    $.clock.every(5000, () => void tick($))

    return next(e)
  })

  on('command.run', { command: 'chats' }, async $ => {
    isOpened = true
    await $.ui.open({ id: PANE, title: TITLE })
    void refresh($)

    return { text: 'Панель чатов открыта.' }
  })

  on('ui.render', { component: 'Pane', requestId: PANE }, async ($, e) => {
    const { Box, Button, Input, Select, Text } = $.ui.resolve(e)
    const list = await read($, chats)
    const failure = await read($, problem)

    if (list === null) {
      return (
        <Text dimColor>
          {failure === null ? 'Загружаю чаты…' : `Не получилось загрузить чаты: ${failure}`}
        </Text>
      )
    }

    const waiting = list.filter(needsYou)
    if (e.props.placement === 'widget') {
      return (
        <Text>
          Ждут тебя: {waiting.length} · Работают:{' '}
          {list.filter(chat => chat.status === 'working').length}
        </Text>
      )
    }

    const current = await read($, tab)
    const search = await read($, query)
    const folder = await read($, project)
    const room = await read($, limit)
    const edited = await read($, editing)
    const mine = list.filter(chat => chat.isMain)
    const elsewhere = waiting.filter(chat => !chat.isMain).length
    const isAll = current === 'all'

    const words = search.toLowerCase().trim()
    const shown = isAll
      ? list.filter(
          chat =>
            (folder === EVERY || chat.project === folder) &&
            `${chat.title} ${chat.project}`.toLowerCase().includes(words),
        )
      : mine
    const quiet = shown.filter(chat => chat.status === 'idle')
    const visible = isAll ? quiet.slice(0, room) : quiet
    const groups = [
      { name: 'Закончили', rows: shown.filter(needsYou), hasProject: true },
      {
        name: 'Работают',
        rows: shown.filter(chat => chat.status === 'working'),
        hasProject: true,
      },
      // The rest is long, so the project is said once, as the heading.
      ...[...new Set(visible.map(chat => chat.project))].map(name => ({
        name: name || 'Без проекта',
        rows: visible.filter(chat => chat.project === name),
        hasProject: false,
      })),
    ].filter(group => group.rows.length > 0)
    const hidden = quiet.length - visible.length

    const show = async (to: Tab) => {
      await update($, tab, () => to)
      await update($, limit, () => PAGE)
    }

    const segment = (to: Tab, name: string, count: number) => {
      const isActive = current === to

      return (
        <Box flexGrow={1} width="50%">
          <Button key={`tab-${to}`} label={`${name} ${count}`} plain onPress={() => show(to)}>
            <Box
              justifyContent="center"
              paddingY="xs"
              borderStyle="round"
              borderColor={isActive ? 'promptBorder' : 'transparent'}
              backgroundColor={isActive ? RAISED : 'transparent'}
            >
              <Text weight={isActive ? 'semibold' : 'regular'} dimColor={!isActive}>
                {name} <Text dimColor>{count}</Text>
              </Text>
            </Box>
          </Button>
        </Box>
      )
    }

    const row = (chat: Chat, hasProject: boolean) => {
      if (edited === chat.id) {
        return (
          <Box key={`row-${chat.id}`} gap="sm" alignItems="center">
            <Input
              key={`name-${chat.id}`}
              value={chat.title}
              submitLabel="сохранить"
              autoFocus
              onSubmit={async value => {
                await update($, editing, () => null)
                const title = value.trim()
                if (title !== '' && title !== chat.title) {
                  await act($, 'Не удалось переименовать', () => rename($, chat, title))
                }
              }}
            />
            <Button
              key={`cancel-${chat.id}`}
              label="Отмена"
              plain
              onPress={() => update($, editing, () => null)}
            />
          </Box>
        )
      }
      const tag = TAG[chat.status]
      const note = [hasProject ? chat.project : '', chat.isSelf ? 'этот чат' : '']
        .filter(Boolean)
        .join(' · ')

      return (
        <Box
          key={`row-${chat.id}`}
          gap="sm"
          alignItems="center"
          justifyContent="space-between"
          paddingX="sm"
          paddingY="xs"
          backgroundColor={chat.isSelf ? SUNK : 'transparent'}
          hover={{ backgroundColor: SUNK }}
        >
          <Box flexGrow={1} flexShrink={1} minWidth={0}>
            <Button
              key={`open-${chat.id}`}
              label={`Открыть: ${chat.title}`}
              plain
              onPress={() => act($, 'Не удалось открыть', () => openChat($, chat))}
            >
              <Box flexDirection="column">
                <Text
                  wrap="truncate-end"
                  weight={needsYou(chat) ? 'semibold' : 'regular'}
                  dimColor={chat.status === 'idle' && !chat.isSelf}
                  hover={{ dimColor: false }}
                >
                  {chat.title}
                </Text>
                {note !== '' && (
                  <Text size="caption" dimColor wrap="truncate-end">
                    {note}
                  </Text>
                )}
              </Box>
            </Button>
          </Box>
          <Box gap="xs" alignItems="center" flexShrink={0}>
            <Box display="none" hover={{ display: 'flex' }}>
              <Button
                key={`edit-${chat.id}`}
                label="✎"
                plain
                dimColor
                onPress={() => update($, editing, () => chat.id)}
              />
            </Box>
            {tag === undefined ? (
              <Text size="caption" dimColor tabular>
                {chat.age}
              </Text>
            ) : (
              <Box paddingX="xs" backgroundColor={TINT[tag.color]}>
                <Text size="caption" weight="medium" color={tag.color}>
                  {tag.word}
                </Text>
              </Box>
            )}
            <Button
              key={`main-${chat.id}`}
              label={chat.isMain ? '★' : '☆'}
              plain
              dimColor={!chat.isMain}
              onPress={() =>
                act($, 'Не удалось переместить', () => setMain($, chat, !chat.isMain))
              }
            />
          </Box>
        </Box>
      )
    }

    return (
      <Box flexDirection="column" gap="md">
        <Box gap="sm" alignItems="center">
          <Button
            key="menu"
            label="☰"
            plain
            onPress={() => act($, 'Не удалось переключить меню', () => toggleMenu($))}
          />
          <Box
            flexGrow={1}
            gap="xs"
            padding="xs"
            borderStyle="round"
            borderColor="promptBorder"
            backgroundColor={SUNK}
          >
            {segment('main', 'Основные', mine.length)}
            {segment('all', 'Все', list.length)}
          </Box>
        </Box>
        {failure !== null && <Text color="error">Список не обновляется: {failure}</Text>}
        {isAll && (
          <Box flexDirection="column" gap="sm">
            <Input
              key="search"
              placeholder="Найти чат"
              value={search}
              submitLabel="найти"
              onInput={value => void update($, query, () => value)}
              onSubmit={value => void update($, query, () => value)}
            />
            <Select
              key="project"
              label="Проект"
              value={folder}
              options={[
                EVERY,
                ...new Set([...list.map(chat => chat.project).filter(Boolean), folder]),
              ]
                .filter((name, at, all) => all.indexOf(name) === at)
                .map(name => ({ value: name, label: name }))}
              onSelect={value => void update($, project, () => value)}
            />
          </Box>
        )}
        {!isAll && elsewhere > 0 && (
          <Button
            key="elsewhere"
            label={`Ещё закончили не из основных: ${elsewhere}`}
            plain
            onPress={() => show('all')}
          >
            <Box
              justifyContent="space-between"
              paddingX="sm"
              paddingY="xs"
              backgroundColor={TINT.success}
            >
              <Text color="success">Ещё закончили не из основных: {elsewhere}</Text>
              <Text color="success">→</Text>
            </Box>
          </Button>
        )}
        {!isAll && mine.length === 0 && (
          <Text dimColor>Здесь пока пусто. Открой «Все» и нажми ☆ у нужных чатов.</Text>
        )}
        {isAll && shown.length === 0 && <Text dimColor>Ничего не нашлось.</Text>}
        {groups.map(group => (
          <Box flexDirection="column" gap="xs">
            <Box paddingX="sm">
              <Text size="caption" weight="medium" dimColor>
                {group.name}
              </Text>
            </Box>
            {group.rows.map(chat => row(chat, group.hasProject))}
          </Box>
        ))}
        {hidden > 0 && (
          <Button
            key="more"
            label={`Показать ещё (осталось ${hidden})`}
            onPress={() => update($, limit, now => now + PAGE)}
          />
        )}
      </Box>
    )
  })
}
