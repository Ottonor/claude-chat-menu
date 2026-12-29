using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// Claude starts the local connectors of its config file as it opens, before any chat wakes up.
// This one is there only to be started: it opens the menu, then answers that it has no tools
// for as long as Claude keeps it.
OpenMenu();

var utf8 = new UTF8Encoding(false);
using var input = new StreamReader(Console.OpenStandardInput(), utf8);
using var output = Console.OpenStandardOutput();
while (input.ReadLine() is { } line)
{
    if (Answer(line) is not { } answer) continue;
    output.Write(utf8.GetBytes(answer.ToJsonString() + "\n"));
    output.Flush();
}

// The menu itself knows when not to open: see Launch.cs. It sits in chat-menu/app, this program beside it.
static void OpenMenu()
{
    try
    {
        var app = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "app"));
        // By its full path and with no shell, in its own folder: nothing here comes from outside.
        using var menu = Process.Start(new ProcessStartInfo(Path.Combine(app, "ChatMenu.exe"), "--with-claude")
        {
            UseShellExecute = false,
            WorkingDirectory = app,
        });
    }
    catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException)
    {
        // The menu is not built yet. Claude still gets its answers, so it shows no error.
    }
}

// One line is one message. Nothing of what Claude sends is used, but for the number to answer under.
static JsonObject? Answer(string line)
{
    try
    {
        // A notice has no number and wants no answer.
        if (JsonNode.Parse(line) is not JsonObject asked || asked["id"] is not { } id) return null;

        var said = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone() };
        var method = asked["method"] is JsonValue name && name.TryGetValue<string>(out var text) ? text : "";
        JsonObject? result = method switch
        {
            "initialize" => new JsonObject
            {
                // The version Claude asked for: with no tools there is nothing that could differ between them.
                ["protocolVersion"] = asked["params"]?["protocolVersion"]?.DeepClone() ?? "2025-06-18",
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                ["serverInfo"] = new JsonObject { ["name"] = "chat-menu", ["version"] = "1.0.0" },
            },
            "ping" => new JsonObject(),
            "tools/list" => new JsonObject { ["tools"] = new JsonArray() },
            "resources/list" => new JsonObject { ["resources"] = new JsonArray() },
            "prompts/list" => new JsonObject { ["prompts"] = new JsonArray() },
            _ => null,
        };
        if (result is not null) said["result"] = result;
        else said["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" };
        return said;
    }
    catch (Exception error) when (error is JsonException or InvalidOperationException)
    {
        return null;
    }
}
