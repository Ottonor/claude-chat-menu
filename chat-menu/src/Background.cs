using System.IO;
using System.Text;

namespace ChatMenu;

/// <summary>
/// Tells whether a chat that has answered still has a command running behind it. Only for when the app's own
/// marks don't come: it reads the commands' output files, where a finished one ends with its exit code.
/// </summary>
public static class Background
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "claude");
    private static readonly TimeSpan Recent = TimeSpan.FromHours(2);

    public static bool IsRunning(string session, long answered)
    {
        // A command cut off with the app leaves no exit code, so an old one doesn't count.
        if (session == "" || DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(answered) > Recent) return false;
        try
        {
            return Directory.Exists(Root) && Directory.EnumerateDirectories(Root)
                .Select(folder => new DirectoryInfo(Path.Combine(folder, session, "tasks")))
                .Where(folder => folder.Exists)
                // "b" is a shell command. The files of subagents say nothing of their end.
                .SelectMany(folder => folder.EnumerateFiles("b*.output"))
                .Any(file => DateTime.UtcNow - file.LastWriteTimeUtc < Recent && !HasEnded(file));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool HasEnded(FileInfo file)
    {
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Seek(-Math.Min(200, stream.Length), SeekOrigin.End);
        var tail = new byte[200];
        var length = stream.ReadAtLeast(tail, tail.Length, false);
        var text = Encoding.UTF8.GetString(tail, 0, length);
        return text.Contains("[exited with code") || text.Contains("[killed");
    }
}
