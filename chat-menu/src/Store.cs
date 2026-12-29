using System.IO;
using System.Text.Json;

namespace ChatMenu;

/// <summary>What the person set in the menu: picks, own names, size. Kept beside the program.</summary>
public sealed class Store
{
    public sealed class Data
    {
        public List<string> Main { get; set; } = [];
        public Dictionary<string, string> Names { get; set; } = [];
        public Dictionary<string, long> Seen { get; set; } = [];
        /// <summary>Chats left in the middle of a question, until it is answered.</summary>
        public HashSet<string> Left { get; set; } = [];
        /// <summary>When the person said a chat needn't wait for them; it holds until the chat's next turn.</summary>
        public Dictionary<string, long> Dropped { get; set; } = [];
        /// <summary>Turns the menu saw end, by chat: news until the person has been to the chat, whatever the app says.</summary>
        public Dictionary<string, long> Ended { get; set; } = [];
        /// <summary>Chats at work at the last look. Kept, so one cut short while the menu was away is news as well.</summary>
        public HashSet<string> Busy { get; set; } = [];
        /// <summary>Questions older than this stay out: the first start would bring up every one of the past months.</summary>
        public long WaitingFrom { get; set; }
        public List<string> Closed { get; set; } = [];
        /// <summary>The run of Claude the menu was closed in: until the next one it doesn't come back by itself.</summary>
        public string? ClosedWith { get; set; }
        public bool IsAll { get; set; }
        /// <summary>Folders in the person's own order; empty until they drag one.</summary>
        public List<string> Projects { get; set; } = [];
        /// <summary>The same for the projects under "Работают": the two orders don't depend on each other.</summary>
        public List<string> WorkingProjects { get; set; } = [];
        public Grouping Grouping { get; set; }
        public Sorting Sorting { get; set; }
        public bool IsNarrow { get; set; }
        public double Width { get; set; } = 300;
        /// <summary>How tall the upper part is; 0 until the person moves the line, and it then fits what it holds.</summary>
        public double TopHeight { get; set; }
        /// <summary>The name at the bottom, as the Claude app shows it.</summary>
        public string Name { get; set; } = "Claude";
        /// <summary>The first line of the account menu; empty for the name instead.</summary>
        public string Mail { get; set; } = "";
    }

    public static readonly string Folder = FindFolder();
    private static readonly string FilePath = Path.Combine(Folder, "menu.json");
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private Task _saving = Task.CompletedTask;

    public Data Value { get; }

    public Store()
    {
        Directory.CreateDirectory(Folder);
        Value = Read();
        if (Value.WaitingFrom == 0) Value.WaitingFrom = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeMilliseconds();
    }

    /// <summary>Writes in the background, one after another, so a press never waits for the disk.</summary>
    public void Save()
    {
        var text = JsonSerializer.Serialize(Value, Options);
        _saving = _saving.ContinueWith(_ =>
        {
            try
            {
                // Through a second file, so a crash midway never loses the picks.
                var next = FilePath + ".new";
                File.WriteAllText(next, text);
                File.Move(next, FilePath, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Log(error);
            }
        }, TaskScheduler.Default);
    }

    public void Finish() => _saving.Wait(TimeSpan.FromSeconds(3));

    public static void Log(Exception error)
    {
        try { File.AppendAllText(Path.Combine(Folder, "errors.log"), $"{DateTime.Now:s} {error}\n"); }
        catch (IOException) { }
    }

    private static Data Read()
    {
        if (!File.Exists(FilePath)) return new Data();
        try
        {
            return JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath)) ?? new Data();
        }
        catch (JsonException error)
        {
            Log(error);
            File.Copy(FilePath, FilePath + ".broken", true);
            return new Data();
        }
    }

    // The program sits in chat-menu/app, its data in chat-menu/data.
    private static string FindFolder() =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "data"));
}
