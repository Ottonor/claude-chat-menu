using System.IO;
using System.Text.Json;

namespace ChatMenu;

/// <summary>
/// The chats that run in Anthropic's cloud. Claude keeps no record of them on this computer,
/// so the chat-feed plugin asks for the list and leaves it in cloud.json.
/// </summary>
public sealed class Cloud
{
    /// <summary>Stands where other chats have the path of their folder.</summary>
    public const string Folder = "cloud:";

    private sealed record Row(
        string Id, string Title, string Repo, string State, bool IsBlocked, long Asked, long Created, long Last);

    private static readonly string FilePath = Path.Combine(Store.Folder, "cloud.json");
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    // With no chat open on this computer nobody asks, and then nothing is known of who works.
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan NewsFor = TimeSpan.FromDays(7);

    private DateTime _time;
    private List<Row> _rows = [];
    private readonly Dictionary<string, (long Asked, long Order)> _orders = [];

    public IEnumerable<Chat> Load()
    {
        var now = DateTime.UtcNow;
        Read();
        return _rows.Where(row => Links.IsCloudId(row.Id)).DistinctBy(row => row.Id).Select(row => new Chat(
            row.Id, Name(row), Name(row), row.Repo == "" ? "Облако" : row.Repo[(row.Repo.IndexOf('/') + 1)..] + " · облако",
            Folder + row.Repo, null, StatusOf(row, now), row.IsBlocked, false, false, false,
            OrderOf(row), row.Created, row.Last, 0, true)).ToList();

        static string Name(Row row) => row.Title.Trim() is { Length: > 0 } title ? title : "Без названия";
    }

    private void Read()
    {
        try
        {
            var time = File.GetLastWriteTimeUtc(FilePath);
            if (time == _time || !File.Exists(FilePath)) return;
            // Shared fully: an ordinary read would make the plugin's next write fail.
            using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            _rows = JsonSerializer.Deserialize<List<Row>>(stream, Options) ?? [];
            _time = time;
        }
        // It may be half written: keep the last good list, retry next time.
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { }
    }

    private Status StatusOf(Row row, DateTime now)
    {
        var isRecent = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - row.Last < NewsFor.TotalMilliseconds;
        var isNews = row.State == "unread" && isRecent;
        return row.State switch
        {
            "needs_input" => Status.Asks,
            "failed" => isRecent ? Status.Failed : Status.Idle,
            "working" => now - _time < FreshFor ? Status.Working : Status.Idle,
            _ when row.IsBlocked => isNews ? Status.Asks : Status.Waiting,
            _ => isNews ? Status.Finished : Status.Idle,
        };
    }

    /// <summary>
    /// The list tells when anything last happened, not when the person last wrote. A chat's own work must not
    /// move it, so its place changes only with the number of the person's messages.
    /// </summary>
    private long OrderOf(Row row)
    {
        if (!_orders.TryGetValue(row.Id, out var known) || known.Asked != row.Asked) _orders[row.Id] = known = (row.Asked, row.Last);
        return known.Order;
    }
}
