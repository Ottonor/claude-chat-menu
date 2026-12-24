export type ChatStatus = 'needs_input' | 'failed' | 'unread' | 'working' | 'idle'

export type Chat = {
  id: string
  title: string
  project: string
  status: ChatStatus
  age: string
  isMain: boolean
  isSelf: boolean
}

export type Tab = 'main' | 'all'

declare module 'claude-code' {
  interface PluginState {
    'chat-panel': {
      chats: Chat[] | null
      tab: Tab
      query: string
      project: string
      limit: number
      editing: string | null
      problem: string | null
    }
  }
}
