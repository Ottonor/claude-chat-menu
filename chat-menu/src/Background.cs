using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FileTime = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace ChatMenu;

/// <summary>
/// Tells whether a chat that has answered still has a command running behind it, its own or one a helper left.
/// The app's marks say nothing of these, though its window shows them as running. A command's output goes to
/// a file: a finished one ends with the exit code, and one cut off is held open by nobody.
/// </summary>
public static class Background
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "claude");
    // Asking Windows takes a few hundredths of a second for each command.
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(30);

    private static readonly ConcurrentDictionary<string, (DateTime At, DateTime? Sign)> Looks = new();
    private static readonly ConcurrentDictionary<string, Folder> Folders = new();

    /// <summary>The commands of one folder that may still run. A folder's time changes as files come and go.</summary>
    private sealed record Folder(DateTime Time, List<string> Open);

    /// <summary>When a command still running last wrote something. Null when none is running.</summary>
    public static DateTime? LastSign(string session, long answered)
    {
        // The id becomes part of a path, so nothing but a plain id may pass. Old chats are not looked into.
        if (!Guid.TryParseExact(session, "D", out _)
            || DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - answered > TimeSpan.FromDays(1).TotalMilliseconds) return null;
        if (Looks.TryGetValue(session, out var look) && DateTime.UtcNow - look.At < LookEvery) return look.Sign;

        DateTime? sign = null;
        try
        {
            if (Directory.Exists(Root))
            {
                sign = Directory.EnumerateDirectories(Root)
                    .Select(folder => Path.Combine(folder, session, "tasks")).Where(Directory.Exists)
                    .SelectMany(RunningIn).Max(file => (DateTime?)File.GetLastWriteTimeUtc(file));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        Looks[session] = (DateTime.UtcNow, sign);
        return sign;
    }

    private static List<string> RunningIn(string path)
    {
        var time = Directory.GetLastWriteTimeUtc(path);
        var files = Folders.TryGetValue(path, out var known) && known.Time == time
            ? known.Open
            // "b" is a shell command. The files of subagents say nothing of their end.
            : [.. Directory.EnumerateFiles(path, "b*.output")];
        var running = files.Where(file => !HasExitCode(file) && IsHeld(file)).ToList();
        // A command just started may not have opened its file yet. The rest never come back.
        Folders[path] = new(time, [.. files.Where(file => running.Contains(file) || DateTime.UtcNow - File.GetCreationTimeUtc(file) < Settled)]);
        return running;
    }

    private static bool HasExitCode(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Seek(-Math.Min(200, stream.Length), SeekOrigin.End);
        var tail = new byte[200];
        var length = stream.ReadAtLeast(tail, tail.Length, false);
        var text = Encoding.UTF8.GetString(tail, 0, length);
        return text.Contains("[exited with code") || text.Contains("[killed");
    }

    /// <summary>
    /// Whether any program has the file open. Windows is asked, as trying to open the file for oneself could
    /// get in the way of the app writing to it.
    /// </summary>
    private static bool IsHeld(string file)
    {
        if (RmStartSession(out var session, 0, new StringBuilder(33)) != 0) return false;
        try
        {
            if (RmRegisterResources(session, 1, [file], 0, null, 0, null) != 0) return false;
            var count = 0u;
            // With no room for the answer it says how many there are.
            return RmGetList(session, out var needed, ref count, null, out _) is 0 or MoreData && needed > 0;
        }
        finally
        {
            _ = RmEndSession(session);
        }
    }

    private const int MoreData = 234;

    [StructLayout(LayoutKind.Sequential)]
    private struct UniqueProcess
    {
        public int Id;
        public FileTime Started;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint session, int flags, StringBuilder key);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint session);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(
        uint session, uint files, string[] names, uint programs, UniqueProcess[]? processes, uint services, string[]? serviceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint session, out uint needed, ref uint count, byte[]? list, out uint reasons);
}
