using System.IO;
using System.Text.Json;

namespace ChatMenu;

/// <summary>Asks is a question the person hasn't seen yet, Waiting is one they saw and left without an answer.</summary>
public enum Status { Asks, Failed, Finished, Working, Waiting, Idle }

/// <param name="Order">When the person last wrote there. A chat's own work never moves it in the list.</param>
/// <param name="IsBlocked">The chat ended its turn with something only the person can answer or do.</param>
/// <param name="IsInTurn">The app's record has a turn open, whatever the status says.</param>
/// <param name="LastEnd">When the latest turn began or ended, whichever came last.</param>
public sealed record Chat(
    string Id, string Title, string OwnTitle, string Project, string Folder, string? Parent,
    Status Status, bool IsBlocked, bool IsInTurn, bool IsMain, bool IsArchived, bool HasWorktree, long Order, long Created, long LastEnd, long LastSeen);

/// <summary>Reads the chats from the records the Claude app keeps. Never writes to them.</summary>
public sealed class ChatSource
{
    private sealed record Row(
        string Id, string Title, string Folder, string? Parent, long Asked, long Created, long Focused, long Edge,
        bool IsWorking, bool IsBlocked, string Session, bool IsArchived, bool HasWorktree, bool IsSideChat);

    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude-code-sessions");
    private static readonly string Live = Path.Combine(Store.Folder, "live.json");
    private static readonly TimeSpan LiveFor = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan NewsFor = TimeSpan.FromDays(7);
    private static readonly TimeSpan QuietFor = TimeSpan.FromHours(2);
    // Older talks are not opened: reading them all would slow the start.
    private static readonly TimeSpan QuestionFor = TimeSpan.FromDays(30);

    private readonly Dictionary<string, (DateTime Time, Row? Row)> _cache = [];

    /// <summary>The chats as the app has them. Slow enough to belong off the window's thread.</summary>
    /// <param name="isArchive">The archived chats instead of the live ones.</param>
    public List<Chat> Load(bool isArchive = false)
    {
        var live = ReadLive();
        var chats = new List<Chat>();
        var rows = CurrentFiles().Select(ReadCached).OfType<Row>().ToList();
        // What a side chat waits for is marked on the chat it belongs to.
        var withSide = rows.Where(row => row.IsSideChat && !row.IsArchived).Select(row => row.Parent).ToHashSet();
        foreach (var row in rows)
        {
            if (row.IsSideChat || row.IsArchived != isArchive) continue;
            chats.Add(new Chat(
                row.Id, row.Title, row.Title, ProjectOf(row.Folder), row.Folder, row.Parent,
                isArchive ? Status.Idle : StatusOf(row, live, withSide.Contains(row.Id)),
                row.IsBlocked, row.IsWorking, false, row.IsArchived, row.HasWorktree, row.Asked, row.Created, row.Edge, row.Focused));
        }

        return [.. chats.OrderByDescending(chat => chat.Order)];
    }

    /// <summary>Lays the person's own marks over the chats. Needs no disk, so a press shows at once.</summary>
    public static List<Chat> Personal(IEnumerable<Chat> chats, Store.Data my)
    {
        var main = my.Main.ToHashSet();
        return [.. chats.Select(chat =>
        {
            var pressed = my.Seen.GetValueOrDefault(chat.Id);
            return chat with
            {
                Title = my.Names.GetValueOrDefault(chat.Id) ?? chat.OwnTitle,
                IsMain = main.Contains(chat.Id),
                LastSeen = Math.Max(chat.LastSeen, pressed),
                Status = StatusFor(chat, my, pressed),
            };
        })];
    }

    private static Status StatusFor(Chat chat, Store.Data my, long pressed)
    {
        // The app's own mark is a few seconds behind a press made here.
        var isSeen = pressed > chat.LastEnd;
        var isEnded = my.Ended.TryGetValue(chat.Id, out var ended) && ended == chat.LastEnd;
        var status = chat.Status switch
        {
            Status.Finished when isSeen => Status.Idle,
            // The app takes a turn that ended in the chat on screen as read, though nobody may have looked.
            Status.Idle when isEnded && !isSeen => Status.Finished,
            // A question in the middle of a turn stays news until the person leaves the chat.
            Status.Asks when (chat.IsBlocked ? isSeen : my.Left.Contains(chat.Id)) => Status.Waiting,
            var other => other,
        };
        var isDropped = chat.IsBlocked && chat.LastEnd < my.WaitingFrom || my.Dropped.GetValueOrDefault(chat.Id) > chat.LastEnd;
        return status == Status.Waiting && isDropped ? Status.Idle : status;
    }

    /// <summary>Notes the chats the person left without answering their question.</summary>
    /// <param name="chats">As read from the app, without the person's own marks.</param>
    /// <param name="open">The chat that was open at the last look, and the one that is open now.</param>
    /// <returns>Whether anything changed.</returns>
    public static bool NoteLeft(IEnumerable<Chat> chats, Store.Data my, (string? Before, string? Now) open)
    {
        var isChanged = false;
        foreach (var chat in chats)
        {
            var isAsking = chat.Status == Status.Asks && !chat.IsBlocked;
            if (!isAsking) isChanged |= my.Left.Remove(chat.Id);
            else if (chat.Id == open.Before && chat.Id != open.Now) isChanged |= Leave(chat.Id, my);
        }

        return isChanged;
    }

    /// <summary>
    /// Notes the turns that ended since the last look, so a chat that finished on screen is news too.
    /// It stays news until the person answers, presses it or goes to another chat.
    /// </summary>
    /// <param name="chats">As read from the app, without the person's own marks.</param>
    /// <param name="last">How each chat stood at the last look; before the first one, see <see cref="LastBusy"/>.</param>
    /// <param name="open">The chat that was open at the last look, and the one that is open now.</param>
    /// <returns>Whether anything changed.</returns>
    public static bool NoteEnded(
        IReadOnlyList<Chat> chats, Store.Data my, Dictionary<string, (long Edge, bool IsBusy)> last, (string? Before, string? Now) open)
    {
        var isChanged = false;
        var isMoved = open.Before is not null && open.Before != open.Now;
        foreach (var chat in chats)
        {
            var isBusy = chat.IsInTurn || chat.Status == Status.Working;
            // Coming to a chat or leaving it means the person has had it before their eyes.
            var isVisited = isMoved && (chat.Id == open.Before || chat.Id == open.Now);
            if (my.Ended.TryGetValue(chat.Id, out var ended) && (ended != chat.LastEnd || isBusy || isVisited))
            {
                isChanged |= my.Ended.Remove(chat.Id);
            }

            // A command left behind may end long after the turn, and a short turn may pass between two looks.
            var hasEnded = last.TryGetValue(chat.Id, out var was) && (was.IsBusy || chat.LastEnd > was.Edge);
            if (hasEnded && !isBusy && chat.Status is Status.Idle or Status.Finished)
            {
                my.Ended[chat.Id] = chat.LastEnd;
                isChanged = true;
            }

            last[chat.Id] = (chat.LastEnd, isBusy);
        }

        var known = chats.Select(chat => chat.Id).ToHashSet();
        foreach (var gone in my.Ended.Keys.Where(id => !known.Contains(id)).ToList()) isChanged |= my.Ended.Remove(gone);

        // Windows shutting down takes the menu along with Claude, and the app's records don't say whose turn was cut.
        var busy = chats.Where(chat => last[chat.Id].IsBusy).Select(chat => chat.Id).ToHashSet();
        if (!busy.SetEquals(my.Busy))
        {
            my.Busy = busy;
            isChanged = true;
        }

        return isChanged;
    }

    /// <summary>The chats that were at work when the menu last ran, as the first look needs them.</summary>
    public static Dictionary<string, (long Edge, bool IsBusy)> LastBusy(Store.Data my) =>
        my.Busy.ToDictionary(id => id, _ => (0L, true));

    /// <summary>A turn may ask more than once, so what was dropped before says nothing of this question.</summary>
    public static bool Leave(string id, Store.Data my)
    {
        if (!my.Left.Add(id)) return false;
        my.Dropped.Remove(id);
        return true;
    }

    private static Status StatusOf(Row row, Dictionary<string, string>? live, bool hasSide) => MarkOf(row, live, hasSide) switch
    {
        Status.Finished when row.IsBlocked => Status.Asks,
        Status.Idle when row.IsBlocked => Status.Waiting,
        var other => other,
    };

    private static Status MarkOf(Row row, Dictionary<string, string>? live, bool hasSide)
    {
        // The app drops old marks by itself, so a chat unread for weeks doesn't count as news.
        var isRecent = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - row.Edge < NewsFor.TotalMilliseconds;
        var isUnread = row.Edge > row.Focused && isRecent;
        return live?.GetValueOrDefault(row.Id) switch
        {
            "needs_input" when hasSide || Talk.HasHangingCall(row.Session) => Status.Asks,
            // The app sometimes keeps this mark on a chat that waits for nobody.
            "needs_input" => row.IsWorking ? Status.Working : AtRest(row, isUnread),
            "failed" => Status.Failed,
            "working" => Status.Working,
            "unread" => AtRest(row, true),
            "idle" => AtRest(row, false),
            // The marks cover the latest chats, so one without a mark is an old one, or was made a second ago.
            _ when live is not null => row.IsWorking ? Status.Working : Status.Idle,
            _ => row.IsWorking ? Status.Working : AtRest(row, isUnread),
        };
    }

    /// <summary>The turn is over, but a command may still run behind it. A question to the person comes first.</summary>
    private static Status AtRest(Row row, bool isUnread)
    {
        var sign = row.IsBlocked ? null : Background.LastSign(row.Session, row.Edge);
        // A server or a stuck command can stay for hours, and must not keep a finished turn out of the news.
        if (sign is not null && (!isUnread || DateTime.UtcNow - sign < QuietFor)) return Status.Working;
        return isUnread ? Status.Finished : Status.Idle;
    }

    /// <summary>One folder per account: the one written last is the account in use.</summary>
    private string[] CurrentFiles()
    {
        if (!Directory.Exists(Root)) return [];

        return Directory.EnumerateFiles(Root, "local_*.json", SearchOption.AllDirectories)
            .GroupBy(file => Path.GetDirectoryName(file))
            .Select(group => group.ToArray())
            .OrderByDescending(files => files.Max(File.GetLastWriteTimeUtc))
            // A folder with nothing real in it came by for a moment once, and took the whole list away.
            .FirstOrDefault(files => files.Any(file => ReadCached(file) is not null)) ?? [];
    }

    private Row? ReadCached(string file)
    {
        var time = File.GetLastWriteTimeUtc(file);
        if (_cache.TryGetValue(file, out var known) && known.Time == time) return known.Row;
        try
        {
            var row = Read(file);
            _cache[file] = (time, row);
            return row;
        }
        // The app may be writing it right now: keep the last good one, retry next time.
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return known.Row;
        }
    }

    private static Row? Read(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var json = JsonDocument.Parse(stream);
        var one = json.RootElement;
        var id = Text(one, "sessionId");
        if (!Links.IsChatId(id)) return null;

        var isArchived = one.TryGetProperty("isArchived", out var archived) && archived.ValueKind == JsonValueKind.True;
        var isSideChat = one.TryGetProperty("btwLoweredFrom", out var side) && side.ValueKind != JsonValueKind.Null;
        var parent = one.TryGetProperty("spawnedFrom", out var from1) && from1.ValueKind == JsonValueKind.Object ? Text(from1, "sessionId") : null;
        // A crash can leave a turn "open" for good, so an old one doesn't count.
        var isWorking = Number(one, "turnOpenAt") > 0
            && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromHours(2);

        var title = Text(one, "title");
        var folder = Text(one, "originCwd") is { Length: > 0 } from ? from : Text(one, "cwd");
        if (title == "" && folder == "") return null;
        return new Row(
            id, title == "" ? "Без названия" : title, folder, parent,
            Number(one, "latestUserFrameAt") is > 0 and var asked ? asked : Number(one, "lastActivityAt"),
            Number(one, "createdAt"), Number(one, "lastFocusedAt"), Number(one, "lastTurnEdgeAt"),
            isWorking, !isArchived && (IsBlockedIn(one) || HasQuestion(one)), Text(one, "cliSessionId"), isArchived, Text(one, "worktreePath") != "", isSideChat);
    }

    /// <summary>
    /// After each turn the app sums it up and says whether the chat is stuck without the person.
    /// It drops the summary as soon as they answer.
    /// </summary>
    private static bool IsBlockedIn(JsonElement one) =>
        one.TryGetProperty("postTurnSummary", out var summary) && summary.ValueKind == JsonValueKind.Object
        && Text(summary, "status_category") == "blocked"
        && Text(one, "postTurnSummaryFor") == Text(one, "lastAssistantUuid");

    /// <summary>The app keeps "turnWrapUp" from the end of a turn until the person writes again.</summary>
    private static bool HasQuestion(JsonElement one) =>
        one.TryGetProperty("turnWrapUp", out var end) && end.ValueKind == JsonValueKind.Object
        && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Number(one, "lastTurnEdgeAt") < QuestionFor.TotalMilliseconds
        && Talk.EndsWithQuestion(Text(one, "cliSessionId"));

    /// <summary>The app's own marks, sent by the chat-feed plugin; null when they are old.</summary>
    private static Dictionary<string, string>? ReadLive()
    {
        try
        {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(Live) > LiveFor) return null;
            // Shared fully: an ordinary read would make the plugin's next write fail.
            using var stream = new FileStream(Live, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
        }
        catch (Exception error) when (error is IOException or JsonException)
        {
            return null;
        }
    }

    /// <summary>The app makes a folder of its own for each chat started without one.</summary>
    public static bool IsScratch(string folder) => folder.Contains(@"\scratch-workspaces\", StringComparison.OrdinalIgnoreCase);

    private static string ProjectOf(string folder) =>
        IsScratch(folder) ? "Без проекта" : Path.GetFileName(folder.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : "Без проекта";

    private static string Text(JsonElement one, string name) =>
        one.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static long Number(JsonElement one, string name) =>
        one.TryGetProperty(name, out var value) && value.TryGetInt64Safe(out var number) ? number : 0;
}

internal static class JsonExtensions
{
    public static bool TryGetInt64Safe(this JsonElement value, out long number)
    {
        number = 0;
        if (value.ValueKind != JsonValueKind.Number) return false;
        number = (long)value.GetDouble();
        return true;
    }
}
