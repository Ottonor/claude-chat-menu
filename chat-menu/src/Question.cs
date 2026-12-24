using System.IO;
using System.Text;
using System.Text.Json;

namespace ChatMenu;

/// <summary>
/// Tells whether a chat ended its last turn with a question and buttons under it. The app's record often
/// calls such a chat done and says nothing of the question, so it is looked up at the end of the talk itself.
/// </summary>
public static class Question
{
    private const int Tail = 512 * 1024;
    private const string WrapUp = "mcp__ccd_turn__wrap_up";

    private static readonly string Projects = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

    public static bool IsAskedIn(string session)
    {
        // The id becomes part of a path, so nothing but a plain id may pass.
        if (!Guid.TryParseExact(session, "D", out _) || !Directory.Exists(Projects)) return false;
        try
        {
            var file = Directory.EnumerateDirectories(Projects)
                .Select(folder => Path.Combine(folder, session + ".jsonl")).FirstOrDefault(File.Exists);
            return file is not null && EndOf(file).Reverse().Select(AsksIn).FirstOrDefault(asks => asks is not null) == true;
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
