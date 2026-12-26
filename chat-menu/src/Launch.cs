using System.Diagnostics;
using System.IO;

namespace ChatMenu;

/// <summary>Opens the menu together with Claude: the chat-feed plugin asks for it as each chat starts.</summary>
public static class Launch
{
    public const string Mutex = "ChatMenu.Single";

    /// <summary>Opens the menu, unless it is open already or the person closed it since this Claude started.</summary>
    public static void WithClaude()
    {
        if (System.Threading.Mutex.TryOpenExisting(Mutex, out var open))
        {
            open.Dispose();
            return;
        }

        // A chat may also run in a terminal, with no Claude window to stand beside.
        if (Current() is not { } claude || new Store().Value.ClosedWith == claude) return;

        // Through Explorer, or the menu would close together with the chat that asked. The path is full,
        // since a bare name is looked up in the current folder too, and that may be a downloaded project.
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        using var _ = Process.Start(new ProcessStartInfo(explorer, $"\"{Environment.ProcessPath}\"") { UseShellExecute = false });
    }

    /// <summary>Tells this run of Claude from any other; null if it isn't running.</summary>
    public static string? Current()
    {
        try
        {
            if (Links.ClaudeId() is not { } id) return null;
            using var claude = Process.GetProcessById((int)id);
            // Windows gives the numbers out again, so the time goes along.
            return $"{id} {claude.StartTime.ToUniversalTime().Ticks}";
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It quit this very moment.
            return null;
        }
    }
}
