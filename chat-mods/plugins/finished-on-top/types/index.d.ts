/** True while this mod, and not the person, keeps the chat pinned. */
export type IsOnTop = boolean

declare module 'claude-code' {
  interface PluginState {
    'finished-on-top': { isOnTop: IsOnTop }
  }
}
