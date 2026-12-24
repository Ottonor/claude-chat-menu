using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ChatMenu;

/// <summary>
/// Keys that work while another window has the keyboard. One brings the person to the menu at any time.
/// The others are taken only while the mouse is over the menu. Those that someone typing in Claude needs,
/// such as the arrows, are free again soon after it stops moving.
/// All go by the key's place, not by the letter on it, so the layout doesn't matter.
/// </summary>
public sealed class HotKeys(Window window, Action come, IReadOnlyList<HotKeys.Hover> hovers)
{
    /// <param name="IsTyping">Also used while typing: given back soon, and holding it counts as many presses.</param>
    public sealed record Hover(ModifierKeys Modifiers, Key Key, Action Act, bool IsTyping = false);

    private const int Message = 0x312, Come = 1, FirstHover = 10;
    private const uint NoRepeat = 0x4000;

    private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromSeconds(3) };
    private IntPtr _handle;
    private Point _pointer;
    private readonly HashSet<int> _taken = [];

    public void Attach()
    {
        _handle = new WindowInteropHelper(window).Handle;
        HwndSource.FromHwnd(_handle)!.AddHook(OnMessage);
        // Taken by another program already? Then the menu simply lives without it.
        Register(Come, ModifierKeys.Control | ModifierKeys.Alt, Key.M, false);
        window.PreviewMouseMove += OnMove;
        window.MouseLeave += (_, _) => Free();
        window.IsVisibleChanged += (_, _) => Free();
        // With the keyboard here the window gets its keys by itself.
        window.Activated += (_, _) => Free();
        _rest.Tick += (_, _) => Free(isTypingOnly: window.IsMouseOver);
        window.Closed += (_, _) =>
        {
            Free();
            UnregisterHotKey(_handle, Come);
        };
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        // This also comes when rows move under a still pointer.
        var pointer = e.GetPosition(window);
        if (pointer == _pointer || window.IsActive) return;
        _pointer = pointer;
        _rest.Stop();
        _rest.Start();
        for (var at = 0; at < hovers.Count; at++)
        {
            if (_taken.Add(at)) Register(FirstHover + at, hovers[at].Modifiers, hovers[at].Key, hovers[at].IsTyping);
        }
    }

    private void Free(bool isTypingOnly = false)
    {
        // While some are still held the timer goes on, in case the menu misses the mouse leaving.
        if (!isTypingOnly) _rest.Stop();
        foreach (var at in _taken.Where(at => !isTypingOnly || hovers[at].IsTyping).ToList())
        {
            _taken.Remove(at);
            UnregisterHotKey(_handle, FirstHover + at);
        }
    }

    private void Register(int id, ModifierKeys modifiers, Key key, bool canRepeat) =>
        RegisterHotKey(_handle, id, (uint)modifiers | (canRepeat ? 0 : NoRepeat), (uint)KeyInterop.VirtualKeyFromKey(key));

    private IntPtr OnMessage(IntPtr handle, int message, IntPtr id, IntPtr value, ref bool isHandled)
    {
        if (message != Message) return IntPtr.Zero;
        isHandled = true;
        if ((int)id == Come) come();
        else if ((int)id - FirstHover is >= 0 and var at && at < hovers.Count) hovers[at].Act();
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr handle, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr handle, int id);
}
