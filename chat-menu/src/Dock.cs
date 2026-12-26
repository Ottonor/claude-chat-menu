using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace ChatMenu;

/// <summary>
/// Keeps the window at the left side of Claude's own window, as if it were a part of it: it moves,
/// hides and goes under other programs together with Claude, and takes no room from anything else.
/// </summary>
public sealed class Dock(Window window)
{
    private const uint NoSize = 1, NoMove = 2, NoZOrder = 4, NoActivate = 0x10, Async = 0x4000, NoAsking = 0x400;
    private const uint Foreground = 3, MoveStart = 0xA, MoveEnd = 0xB, MinimizeStart = 0x16, MinimizeEnd = 0x17,
        Shown = 0x8002, Hidden = 0x8003, Moved = 0x800B;
    private const int MaxTries = 3;
    private static readonly IntPtr Topmost = -1, NotTopmost = -2;

    // Kept in a field: Windows calls it for as long as the hooks live.
    private EventProc? _onEvent;
    private readonly List<IntPtr> _hooks = [];
    private IntPtr _handle, _claude, _claudeHook;
    private double _width;
    private bool _isMoving;
    private (Rect Area, int Tries) _asked;

    public void Attach()
    {
        _handle = new WindowInteropHelper(window).Handle;
        // A tool window stays out of Alt+Tab.
        SetWindowLongPtr(_handle, -20, GetWindowLongPtr(_handle, -20) | 0x80);
        _onEvent = OnEvent;
        _hooks.Add(SetWinEventHook(Foreground, Foreground, IntPtr.Zero, _onEvent, 0, 0, 0));
        _hooks.Add(SetWinEventHook(MoveStart, MoveEnd, IntPtr.Zero, _onEvent, 0, 0, 0));
        _hooks.Add(SetWinEventHook(MinimizeStart, MinimizeEnd, IntPtr.Zero, _onEvent, 0, 0, 0));
    }

    /// <summary>Stands beside this Claude window, or hides if there is none.</summary>
    /// <returns>The Claude process, if any.</returns>
    public uint? Follow(IntPtr claude, double width)
    {
        _width = width;
        if (claude != _claude) Take(claude);
        if (claude == IntPtr.Zero)
        {
            window.Hide();
            return null;
        }

        // Whatever was refused before may work by now.
        if (_asked.Tries >= MaxTries) _asked = default;
        Fit();
        GetWindowThreadProcessId(claude, out var id);
        return id;
    }

    /// <summary>Gives Claude its room back.</summary>
    public void Release()
    {
        foreach (var hook in _hooks) UnhookWinEvent(hook);
        _hooks.Clear();
        if (_claudeHook != IntPtr.Zero) UnhookWinEvent(_claudeHook);
        _claudeHook = IntPtr.Zero;
        if (IsWindow(_claude) && IsZoomed(_claude)) Move(_claude, Grown(WorkOf(_claude), EdgeOf(_claude)));
        _claude = IntPtr.Zero;
    }

    /// <summary>Hands the keyboard back to Claude.</summary>
    public void GiveBack()
    {
        if (_claude != IntPtr.Zero) SetForegroundWindow(_claude);
    }

    /// <summary>The keys Claude itself has, pressed with Ctrl: its settings and its own list of chats.</summary>
    public const ushort SettingsKey = 0xBC, PanelKey = 0x42;

    /// <summary>Its zoom, on the number pad: there the keys are the same in every layout.</summary>
    public const ushort LargerKey = 0x6B, SmallerKey = 0x6D, UsualSizeKey = 0x60;

    /// <summary>Whether Ctrl is down now, whichever window has the keyboard.</summary>
    public static bool IsControlDown => GetAsyncKeyState(Control) < 0;

    /// <summary>Presses one of Claude's own keys in Claude.</summary>
    /// <returns>False if Claude didn't come to the front: the keys must never go to another program.</returns>
    public async Task<bool> Press(ushort letter)
    {
        var isThere = GetForegroundWindow() == _claude;
        if (!isThere) GiveBack();
        for (var wait = 0; GetForegroundWindow() != _claude; wait++)
        {
            if (_claude == IntPtr.Zero || wait == 50) return false;
            await Task.Delay(10);
        }

        // The page inside gets the keyboard a moment after the window does.
        if (!isThere) await Task.Delay(60);
        if (GetForegroundWindow() != _claude) return false;
        Input[] keys = [Key(letter, false), Key(letter, true)];
        // Held by the person already, it must stay held: letting it go here would let it go for them.
        if (!IsControlDown) keys = [Key(Control, false), .. keys, Key(Control, true)];
        return SendInput((uint)keys.Length, keys, Marshal.SizeOf<Input>()) == keys.Length;

        static Input Key(ushort key, bool isUp) => new()
        {
            Type = 1,
            Key = key,
            Scan = (ushort)MapVirtualKey(key, 0),
            Flags = isUp ? 2u : 0,
        };
    }

    // As Windows lays it out on 64 bits; the tail is room for the larger mouse variant.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
    }

    private const ushort Control = 0x11;

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] keys, int size);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint key, uint kind);

    /// <summary>Moves only this window's own edge, while the person still drags it.</summary>
    public void Stretch(double width)
    {
        if (_claude == IntPtr.Zero || !GetWindowRect(_handle, out var area)) return;
        SetWindowPos(_handle, IntPtr.Zero, 0, 0, Pixels(width, WorkOf(_claude)), area.Bottom - area.Top, NoActivate | NoMove | NoZOrder);
    }

    /// <summary>The window to stand beside: the one already taken while it lives, so Claude's pop-outs never pull the menu over.</summary>
    /// <remarks>Looks through all windows, so it belongs off the window's thread.</remarks>
    public IntPtr FindClaude()
    {
        var taken = _claude;
        if (IsWindow(taken)) return taken;

        var ids = Process.GetProcessesByName("claude").Select(one => { using (one) return (uint)one.Id; }).ToHashSet();
        var (found, largest) = (IntPtr.Zero, 0L);
        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out var id);
            if (!ids.Contains(id) || !IsWindowVisible(handle) || IsIconic(handle)) return true;
            var name = new StringBuilder(64);
            GetClassName(handle, name, name.Capacity);
            GetWindowRect(handle, out var area);
            if (name.ToString() != "Chrome_WidgetWin_1" || area.Right - area.Left < 500) return true;
            var size = (long)(area.Right - area.Left) * (area.Bottom - area.Top);
            if (size > largest) (found, largest) = (handle, size);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>How tall Claude's own window buttons are, apart from the screen's scale; 0 if they can't be seen now.</summary>
    /// <remarks>Asks Claude what lies at a point, as Windows does under the mouse. It may be busy, so not on the window's thread.</remarks>
    public static double ButtonHeight(IntPtr claude)
    {
        const int close = 20;
        if (claude == IntPtr.Zero || !IsWindowVisible(claude) || IsIconic(claude) || !GetWindowRect(claude, out var rect)) return 0;
        var scale = GetDpiForWindow(claude) / 96.0;
        // What hangs over the screen's edge, or is an invisible frame, is no part of the button.
        var edge = IsZoomed(claude) ? EdgeOf(claude) : FrameOf(claude, rect);
        var (x, top) = (rect.Right - edge.Right - (int)(12 * scale), rect.Top + edge.Top);
        // The first few pixels can belong to the window's edge.
        var (isIn, isOut) = (top + (int)(12 * scale), top + (int)(240 * scale));
        var isSilent = false;
        if (At(isIn) != close || At(isOut) == close) return 0;
        while (isOut - isIn > 1)
        {
            var middle = (isIn + isOut) / 2;
            if (At(middle) == close) isIn = middle;
            else isOut = middle;
        }

        // One question left without an answer, and the height found is not to be trusted.
        return isSilent ? 0 : (isOut - top) / scale;

        int At(int y)
        {
            if (!isSilent && SendMessageTimeout(claude, 0x84, 0, (nint)((y << 16) | (x & 0xFFFF)), 2, 100, out var place) != 0) return (int)place;
            isSilent = true;
            return 0;
        }
    }

    private void Take(IntPtr claude)
    {
        if (_claudeHook != IntPtr.Zero) UnhookWinEvent(_claudeHook);
        _claudeHook = IntPtr.Zero;
        _claude = claude;
        _asked = default;
        _isMoving = false;
        if (claude == IntPtr.Zero) return;
        GetWindowThreadProcessId(claude, out var id);
        _claudeHook = SetWinEventHook(Shown, Moved, IntPtr.Zero, _onEvent!, id, 0, 0);
    }

    private void OnEvent(IntPtr hook, uint kind, IntPtr handle, int item, int child, uint thread, uint time)
    {
        if (_claude == IntPtr.Zero || item != 0) return;
        if (kind == Foreground)
        {
            // Any switch may have put a window between the two.
            Fit();
            return;
        }

        if (handle != _claude) return;
        if (kind == MoveStart) _isMoving = true;
        if (kind == MoveEnd) _isMoving = false;
        if (kind is MoveStart or MoveEnd or MinimizeStart or MinimizeEnd or Shown or Hidden or Moved) Fit();
    }

    private void Fit()
    {
        var info = MonitorOf(_claude);
        if (!IsWindowVisible(_claude) || IsIconic(_claude) || IsOnOtherDesktop() || !GetWindowRect(_claude, out var rect))
        {
            window.Hide();
            return;
        }

        var isZoomed = IsZoomed(_claude);
        if (!isZoomed && Covers(rect, info.Monitor))
        {
            // Full screen: the person wants nothing but it.
            window.Hide();
            return;
        }

        var width = Pixels(_width, info.Work);
        // A window is a little larger than it looks: a maximized one hangs over the edges of the screen,
        // any other has an invisible frame.
        var edge = isZoomed ? EdgeOf(_claude) : FrameOf(_claude, rect);
        var seen = new Rect
        {
            Left = rect.Left + edge.Left, Top = rect.Top + edge.Top, Right = rect.Right - edge.Right, Bottom = rect.Bottom - edge.Bottom,
        };
        var wanted = isZoomed ? info.Work with { Left = info.Work.Left + width } : seen;
        if (!isZoomed && seen.Left < info.Work.Left + width)
        {
            // Snapped to a side it only gives some width; a loose window steps aside whole.
            var isSnapped = seen.Top == info.Work.Top && seen.Bottom == info.Work.Bottom;
            wanted.Left = info.Work.Left + width;
            wanted.Right = isSnapped ? seen.Right : Math.Min(info.Work.Right, wanted.Left + seen.Right - seen.Left);
        }
        if (!_isMoving && wanted != seen)
        {
            var target = Grown(wanted, edge);
            var tries = _asked.Area == target ? _asked.Tries : 0;
            // Claude has a smallest size and may refuse, so this never turns into a tug of war.
            if (tries < MaxTries && wanted.Right - wanted.Left >= Math.Min(width, Pixels(400, info.Work)))
            {
                _asked = (target, tries + 1);
                Move(_claude, target);
            }
        }
        else if (wanted == seen) _asked = default;

        var place = _isMoving ? seen : wanted;
        if (!window.IsVisible) window.Show();
        Stand(new Rect { Left = place.Left - width, Top = place.Top, Right = place.Left, Bottom = place.Bottom });
    }

    /// <summary>Puts the menu in its place, right above Claude among the windows.</summary>
    private void Stand(Rect place)
    {
        if (!GetWindowRect(_handle, out var now) || now != place)
        {
            SetWindowPos(_handle, IntPtr.Zero, place.Left, place.Top, place.Right - place.Left, place.Bottom - place.Top, NoActivate | NoZOrder);
        }

        if (GetForegroundWindow() == _handle)
        {
            // The person is in the menu: Claude comes along.
            if (GetWindow(_claude, 3) != _handle) SetWindowPos(_claude, _handle, 0, 0, 0, 0, NoActivate | NoMove | NoSize | Async);
            return;
        }

        var above = GetWindow(_claude, 3);
        if (above == _handle) return;
        const uint order = NoActivate | NoMove | NoSize;
        if (above != IntPtr.Zero && (GetWindowLongPtr(above, -20) & 8) == 0)
        {
            SetWindowPos(_handle, above, 0, 0, 0, 0, order);
            return;
        }

        // Claude is in front. Windows lets no other program put a window on top directly, but this way it does.
        SetWindowPos(_handle, Topmost, 0, 0, 0, 0, order);
        SetWindowPos(_handle, NotTopmost, 0, 0, 0, 0, order);
    }

    // A maximized Claude turns any size down when asked, so it is not asked, only told.
    private static void Move(IntPtr handle, Rect to) => SetWindowPos(
        handle, IntPtr.Zero, to.Left, to.Top, to.Right - to.Left, to.Bottom - to.Top, NoActivate | NoZOrder | Async | NoAsking);

    private static bool Covers(Rect one, Rect other) =>
        one.Left <= other.Left && one.Top <= other.Top && one.Right >= other.Right && one.Bottom >= other.Bottom;

    private static Rect Grown(Rect area, Rect edge) => new()
    {
        Left = area.Left - edge.Left, Top = area.Top - edge.Top, Right = area.Right + edge.Right, Bottom = area.Bottom + edge.Bottom,
    };

    private static Rect EdgeOf(IntPtr claude)
    {
        var dpi = GetDpiForWindow(claude);
        var side = GetSystemMetricsForDpi(32, dpi) + GetSystemMetricsForDpi(92, dpi);
        return new Rect { Left = side, Top = side, Right = side, Bottom = side };
    }

    private static Rect FrameOf(IntPtr claude, Rect rect) =>
        DwmGetWindowAttribute(claude, 9, out Rect seen, Marshal.SizeOf<Rect>()) != 0 ? default : new Rect
        {
            Left = seen.Left - rect.Left, Top = seen.Top - rect.Top, Right = rect.Right - seen.Right, Bottom = rect.Bottom - seen.Bottom,
        };

    private bool IsOnOtherDesktop() => DwmGetWindowAttribute(_claude, 14, out int cloaked, 4) == 0 && cloaked != 0;

    /// <remarks>However large the menu is shown, Claude keeps at least half of the screen.</remarks>
    private int Pixels(double width, Rect work) =>
        Math.Min((int)Math.Round(width * GetDpiForWindow(_claude) / 96.0), (work.Right - work.Left) / 2);

    private static Rect WorkOf(IntPtr handle) => MonitorOf(handle).Work;

    private static MonitorInfo MonitorOf(IntPtr handle)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(MonitorFromWindow(handle, 2), ref info);
        return info;
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    private delegate bool EnumProc(IntPtr handle, IntPtr value);
    private delegate void EventProc(IntPtr hook, uint kind, IntPtr handle, int item, int child, uint thread, uint time);

    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint from, uint to, IntPtr module, EventProc proc, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr handle, uint which);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr handle, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr handle, int what, out Rect value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr handle, int what, out int value, int size);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr value);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint id);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")] private static extern nint SendMessageTimeout(IntPtr handle, uint message, nint wide, nint value, uint flags, uint wait, out nint answer);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr handle, out Rect area);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr handle, StringBuilder name, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(IntPtr handle, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(IntPtr handle, int index, nint value);
}
