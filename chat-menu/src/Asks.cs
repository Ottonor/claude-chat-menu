using System.IO;
using System.Text.Json;

namespace ChatMenu;

/// <summary>
/// Passes the person's presses to the chat-feed plugin, which does them with the Claude app's own tools.
/// One press is one file; the plugin takes it, and leaves an .error file if the app said no.
/// </summary>
public sealed class Asks
{
    public const string Hide = "hide", Split = "split", Archive = "archive",
        Unarchive = "unarchive", Rename = "rename", Read = "read", Unread = "unread";

    private static readonly string Folder = Path.Combine(Store.Folder, "asks");
    private static readonly TimeSpan WaitFor = TimeSpan.FromSeconds(8);
    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private const string HideFile = "0-hide.json";

    private readonly Dictionary<string, (DateTime Until, bool IsWindow)> _waiting = [];
    private DateTime? _hideAgain;

    public Asks()
    {
        Directory.CreateDirectory(Folder);
        foreach (var old in Directory.EnumerateFiles(Folder)) File.Delete(old);
    }

    /// <param name="on">The chat that seems to be on screen. It looks first, so the others needn't all ask the app.</param>
    public void Send(string action, string? id = null, string? title = null, string? on = null)
    {
        var at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var file = Path.Combine(Folder, action == Hide ? HideFile : $"{at}-{Guid.NewGuid():N}.json");
        // Moved into place whole, so the plugin never reads half of it.
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(new { action, at, id, title, on }, Options));
        File.Move(file + ".new", file, true);
        // Hiding is this program's own wish, not a press, so it waits quietly for a chat to appear.
        if (action == Hide) return;
        // Claude lets only the chat on screen touch the window; everything else any chat can do.
        var isWindow = action == Split;
        _waiting[file] = (DateTime.UtcNow + WaitFor, isWindow);
    }

    /// <summary>The person opened Claude's own list: a hiding still on its way must not close it again.</summary>
    public void ForgetHide()
    {
        _hideAgain = null;
        File.Delete(Path.Combine(Folder, HideFile));
    }

    // The app answers other programs in English and at length; these are the answers a person really gets.
    private static string Explain(string text) =>
        text.Contains("was not archived") && text.Contains("pinned or in use")
            ? "Чат остался: он открыт в Claude, закреплён или выполняет команду. Открой другой чат и отправь этот в архив ещё раз."
            : text.Contains("still working")
                ? "Чат остался: он ещё работает. Дождись конца и отправь его в архив ещё раз."
                : "Claude не разрешил: " + text;

    /// <summary>What went wrong since the last look, in words for the person.</summary>
    public string? TakeProblem()
    {
        foreach (var error in Directory.EnumerateFiles(Folder, "*.error"))
        {
            var text = File.ReadAllText(error);
            File.Delete(error);
            if (Path.GetFileName(error).StartsWith(HideFile))
            {
                // Refused while a dialog is open there. Nobody pressed anything, so just try again a little later.
                _hideAgain = DateTime.UtcNow + WaitFor;
                continue;
            }

            return Explain(text);
        }

        if (_hideAgain is { } time && DateTime.UtcNow > time)
        {
            _hideAgain = null;
            Send(Hide);
        }

        foreach (var (file, (until, isWindow)) in _waiting.ToList())
        {
            if (File.Exists(file) && DateTime.UtcNow < until) continue;
            _waiting.Remove(file);
            if (!File.Exists(file)) continue;
            File.Delete(file);
            return isWindow
                ? "Чат на экране сейчас спит, а трогать окно Claude разрешает только ему. Открой чат, который работает, и повтори."
                : "Claude не ответил: сейчас не запущен ни один чат, который слышит меню. Напиши в любой чат и повтори.";
        }

        return null;
    }
}
