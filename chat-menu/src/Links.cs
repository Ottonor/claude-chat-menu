using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ChatMenu;

public static partial class Links
{
    [GeneratedRegex(@"^local_[0-9a-f-]+\z")]
    private static partial Regex ChatId();

    [GeneratedRegex(@"^session_\w+\z", RegexOptions.ECMAScript)]
    private static partial Regex CloudId();

    /// <summary>The id of a chat that runs on this computer.</summary>
    public static bool IsChatId(string id) => ChatId().IsMatch(id);

    public static bool IsCloudId(string id) => CloudId().IsMatch(id);

    public static string ToChat(string id) =>
        IsChatId(id) || IsCloudId(id) ? $"claude://claude.ai/epitaxy/{id}" : throw new ArgumentException("not a chat id", nameof(id));

    public static void OpenChat(string id) => Hand(ToChat(id));

    public const string Plans = "https://claude.com/pricing", Apps = "https://claude.com/download",
        Keys = "https://platform.claude.com/settings/keys", Help = "https://support.claude.com/";

    public static void OpenPage(string address) => Start(address);

    /// <summary>An empty new chat, in a folder if given. The link is described in Claude's help, article 14729294.</summary>
    public static void NewChat(string? folder) =>
        Hand("claude://code/new" + (folder is null ? "" : "?folder=" + Uri.EscapeDataString(folder)));

    /// <remarks>
    /// The slash at the end is a must: without it Windows would run "app.cmd" lying beside the folder "app",
    /// and a cloned project may bring such a file.
    /// </remarks>
    public static void OpenFolder(string folder)
    {
        if (Directory.Exists(folder)) Start(folder.TrimEnd('\\', '/') + "\\");
    }

    /// <summary>
    /// Gives the link to the Claude that is running. Opened the usual way, it starts a second Claude
    /// that only passes on this very message and quits, which takes over a second.
    /// </summary>
    private static void Hand(string link)
    {
        if (!TryHand(link)) Start(link);
    }

    private static string ClaudeFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude");

    // The invisible window by which a second Claude finds the first.
    private static nint FindClaude() => FindWindowEx(-3, 0, "Chrome_MessageWindow", ClaudeFolder);

    /// <summary>The main process of the running Claude, if any.</summary>
    public static uint? ClaudeId()
    {
        var claude = FindClaude();
        return claude != 0 && GetWindowThreadProcessId(claude, out var id) != 0 ? id : null;
    }

    private static bool TryHand(string link)
    {
        var claude = FindClaude();
        if (claude == 0) return false;

        var folder = ClaudeFolder;
        GetWindowThreadProcessId(claude, out var id);
        AllowSetForegroundWindow(id);
        var text = $"START\0{folder}\0\"Claude.exe\" -- \"{link}\"\0";
        var memory = Marshal.StringToHGlobalUni(text);
        try
        {
            var data = new CopyData { Size = (text.Length + 1) * 2, Text = memory };
            return SendMessageTimeout(claude, 0x4A, 0, ref data, 2, 2000, out var answer) != 0 && answer == 1;
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyData { public nint Kind; public int Size; public nint Text; }

    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string kind, string name);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint handle, out uint id);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint id);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(nint handle, uint message, nint from, ref CopyData data, uint flags, uint wait, out nint answer);

    private static void Start(string target) =>
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
}
