using System.IO;
using System.Text;
using System.Text.Json;

namespace ChatMenu;

/// <summary>
/// Looks at the end of a talk for what the app's own marks get wrong: a question at the end of a turn
/// that the record calls done, and "needs input" where nothing waits for the person.
/// </summary>
public static class Talk
{
    private const int Tail = 512 * 1024;
    private const string WrapUp = "mcp__ccd_turn__wrap_up";

    private static readonly string Projects = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

    // The last answer for each file, kept while the file stays the same.
    private static readonly Dictionary<string, (DateTime Time, long Size, bool IsHanging)> Known = [];

    /// <summary>
    /// Whether the talk, or a helper it started, has a call with no result yet. A question to the person and
    /// a request for permission are such calls. When it can't be told, the app's word stands: true.
    /// </summary>
    public static bool HasHangingCall(string session)
    {
        try
        {
            if (FileOf(session) is not { } file) return true;
            var helpers = new DirectoryInfo(Path.Combine(Path.ChangeExtension(file, null), "subagents"));
            var files = helpers.Exists
                ? helpers.EnumerateFiles("*.jsonl", SearchOption.AllDirectories)
                    .Where(one => DateTime.UtcNow - one.LastWriteTimeUtc < TimeSpan.FromDays(1)).Append(new FileInfo(file))
                : [new FileInfo(file)];
            return files.Any(IsHanging);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool IsHanging(FileInfo file)
    {
        var (time, size) = (file.LastWriteTimeUtc, file.Length);
        lock (Known)
        {
            if (Known.TryGetValue(file.FullName, out var known) && known.Time == time && known.Size == size) return known.IsHanging;
        }

        var calls = new HashSet<string>();
        foreach (var line in EndOf(file.FullName))
        {
            if (!line.Contains("\"tool_use\"") && !line.Contains("\"tool_result\"")) continue;
            try
            {
                using var json = JsonDocument.Parse(line);
                var kind = Text(json.RootElement, "type");
                // The file also keeps copies of what was sent to the model; those are not calls.
                if (kind is not ("assistant" or "user")) continue;
                foreach (var part in PartsOf(json.RootElement))
                {
                    if (Text(part, "type") == "tool_use") calls.Add(Text(part, "id"));
                    if (Text(part, "type") == "tool_result") calls.Remove(Text(part, "tool_use_id"));
                }
            }
            catch (JsonException) { }
        }

        lock (Known) Known[file.FullName] = (time, size, calls.Count > 0);
        return calls.Count > 0;
    }

    private static IEnumerable<JsonElement> PartsOf(JsonElement one) =>
        one.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object
        && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array
            ? content.EnumerateArray() : [];

    private static string? FileOf(string session)
    {
        // The id becomes part of a path, so nothing but a plain id may pass.
        if (!Guid.TryParseExact(session, "D", out _) || !Directory.Exists(Projects)) return null;
        return Directory.EnumerateDirectories(Projects)
            .Select(folder => Path.Combine(folder, session + ".jsonl")).FirstOrDefault(File.Exists);
    }

    /// <summary>Whether the last turn ended with a question and buttons under it.</summary>
    public static bool EndsWithQuestion(string session)
    {
        try
        {
            return FileOf(session) is { } file && EndOf(file).Reverse().Select(AsksIn).FirstOrDefault(asks => asks is not null) == true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string[] EndOf(string file)
    {
        // Claude may be writing it, and must never be held up by this.
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Seek(-Math.Min(Tail, stream.Length), SeekOrigin.End);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Split('\n');
    }

    /// <returns>Null when the line says nothing about it, and the one before has to be asked.</returns>
    private static bool? AsksIn(string line)
    {
        var mayWrapUp = line.Contains(WrapUp);
        if (!mayWrapUp && !line.Contains("\"type\":\"user\"")) return null;
        try
        {
            using var json = JsonDocument.Parse(line);
            var one = json.RootElement;
            if (IsTrue(one, "isSidechain") || IsTrue(one, "isMeta")) return null;
            if (!one.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object
                || !message.TryGetProperty("content", out var content)) return null;

            // Reached the words the turn began with: it asked nothing.
            var isUser = Text(one, "type") == "user";
            if (content.ValueKind != JsonValueKind.Array) return isUser ? false : null;
            foreach (var part in content.EnumerateArray())
            {
                if (isUser && Text(part, "type") == "text") return false;
                if (!isUser && Text(part, "type") == "tool_use" && Text(part, "name") == WrapUp)
                {
                    return part.TryGetProperty("input", out var input) && Text(input, "ask") != "";
                }
            }
        }
        // The first line is cut in the middle, and the last may be half written.
        catch (JsonException) { }

        return null;
    }

    private static bool IsTrue(JsonElement one, string name) =>
        one.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string Text(JsonElement one, string name) =>
        one.ValueKind == JsonValueKind.Object && one.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()! : "";
}
