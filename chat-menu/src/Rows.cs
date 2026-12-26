using System.Windows;

namespace ChatMenu;

public enum Grouping { Project, Date, None }

public enum Sorting { Recent, Created, Name }

public abstract record Item(string Key);

/// <param name="IsSection">A large heading; the others are groups inside one.</param>
/// <param name="Count">How many chats a section holds; 0 shows no number.</param>
/// <param name="Folder">Where the heading's "+" starts a new chat; null for no "+".</param>
public sealed record Header(
    string Key, string Name, bool IsSection, bool IsOpen = true, bool CanClose = false, string? Folder = null,
    bool CanDrag = false, bool IsHeld = false, int Count = 0) : Item(Key)
{
    public string CountText => Count == 0 ? "" : Count.ToString();
    public string Arrow => !CanClose ? "" : IsOpen ? "\uE70D" : "\uE76C";
    public bool CanAdd => Folder is not null;
    public string AddTip => $"Новый чат в {Name}";
}

public sealed record Note(string Text) : Item("note:" + Text);

public sealed record More(string Text, string Target) : Item("more:" + Target);

/// <param name="Depth">Steps to the right: 0 with no group name above, 1 in a group, 2 under a parent chat.</param>
/// <param name="Side">A dim word on the right, for groups that mix projects.</param>
/// <param name="IsTop">In the upper part. The same chat can stand in the lower list too, as a row of its own.</param>
public sealed record ChatRow(
    Chat Chat, int Depth, string Side, bool IsCurrent, bool IsEditing, bool IsTop = false)
    : Item(KeyOf(Chat.Id, IsTop))
{
    // Only what is seen counts as a change, so times ticking on never redraw a row.
    public bool Equals(ChatRow? other) => other is not null && Shown.Equals(other.Shown);
    public override int GetHashCode() => Shown.GetHashCode();
    private object Shown => (Id, Title, Chat.OwnTitle, Chat.Status, Chat.IsMain, Chat.IsArchived, (Depth, Side, IsCurrent, IsEditing));

    public static string KeyOf(string id, bool isTop) => isTop ? "top:" + id : id;

    public string Id => Chat.Id;
    public string Title => Chat.Title;
    public Thickness Indent => new(Depth * 16, 0, 0, 0);
    public string Star => Chat.IsMain ? "\uE735" : "\uE734";
    public string StarTip => Chat.IsMain ? "Убрать из основных" : "В основные";
    public string ReadTip => Chat.Status == Status.Waiting ? "Больше не ждёт ответа"
        : Rows.IsNews(Chat) ? "Отметить просмотренным" : "Отметить непросмотренным";
    public string ArchiveTip => Chat.IsArchived ? "Вернуть из архива" : "В архив";
    public string StatusName => Chat.Status.ToString();
    /// <summary>For what the menu can do only with a chat on this computer.</summary>
    public Visibility ForLocal => Chat.IsCloud ? Visibility.Collapsed : Visibility.Visible;
    /// <summary>A cloud chat can be put aside, but only Claude itself can call it unread again.</summary>
    public Visibility ForMark => CanMark ? Visibility.Visible : Visibility.Collapsed;
    public bool CanMark => !Chat.IsCloud || Chat.Status == Status.Waiting || Rows.IsNews(Chat);
    /// <summary>Seen and in no need of anything: shown calmer, so the others stand out.</summary>
    public bool IsCalm => Chat.Status == Status.Idle && !IsCurrent;
    public string Tip => $"{Chat.Title}\n{Chat.Project} · {Chat.Status switch
    {
        Status.Asks or Status.Waiting => "ждёт твоего ответа",
        Status.Failed => "ошибка",
        Status.Finished => "закончил",
        Status.Working => "работает",
        _ => "просмотрен",
    }}";
}

/// <summary>What the person picked for the list.</summary>
/// <param name="Editing">The key of the row whose name is being typed.</param>
public sealed record View(
    bool IsAll, bool IsArchive, string Query, Grouping Grouping, Sorting Sorting,
    IReadOnlySet<string> Closed, IReadOnlySet<string> Whole, string? Editing,
    IReadOnlyList<string> Projects, IReadOnlyList<string> WorkingProjects, string? Held);

/// <summary>Decides what the list shows and in what order. No window needed, so it can be checked alone.</summary>
public static class Rows
{
    private const string ProjectKey = "project:", WorkingKey = "working:";
    private const int PerGroup = 10;

    /// <returns>What stays in sight at the top, and the list under it.</returns>
    public static (List<Item> Top, List<Item> Lower) Build(IReadOnlyList<Chat> chats, View view)
    {
        var words = view.Query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var current = chats.MaxBy(chat => chat.LastSeen)?.Id;
        var found = Sorted(chats
            .Where(chat => words.All(word =>
                $"{chat.Title} {chat.OwnTitle} {chat.Project}".Contains(word, StringComparison.CurrentCultureIgnoreCase))), view.Sorting).ToList();

        var (top, items) = (new List<Item>(), new List<Item>());
        // The upper part is the same on both tabs: a chat that needs the person is never hidden by a tab.
        var shown = view.IsAll ? found : found.Where(chat => chat.IsMain).ToList();

        // What needs the person comes first, then what is under way, then the rest.
        var news = found.Where(IsNews)
            .OrderByDescending(chat => chat.Status == Status.Asks).ThenByDescending(chat => chat.LastEnd).ToList();
        AddLatest("news", "Закончили", news, false);
        // Seen, but the chat can't go on until the person answers.
        AddLatest("waiting", "Ждут ответа",
            found.Where(chat => chat.Status == Status.Waiting).OrderByDescending(chat => chat.LastEnd).ToList(), true);

        var working = found.Where(chat => chat.Status == Status.Working).ToList();
        if (working.Count > 0)
        {
            var isOpen = IsOpen("working");
            top.Add(new Header("working", "Работают", true, isOpen, true, Count: working.Count));
            foreach (var project in isOpen ? ByFolder(working, view.WorkingProjects) : [])
            {
                var key = WorkingKey + project.Key;
                top.Add(new Header(key, project.First().Project, false, Folder: FolderOf(project), CanDrag: true, IsHeld: key == view.Held));
                if (!IsFolded(WorkingKey)) top.AddRange(Nest(project).Select(one => Row(one.Chat, 1 + one.Depth, "", true)));
            }
        }

        // Every chat keeps its place here, also while it stands in the upper part.
        var rest = shown;
        if (view.IsArchive) items.Add(new Header("archive", "Архив", true));
        else if (rest.Count > 0 && top.OfType<Header>().Any()) items.Add(new Header("rest", "Мои чаты", true));
        foreach (var (key, name, folder, members) in Groups(rest, view))
        {
            var isOpen = name == "" || IsOpen(key) && !IsFolded(ProjectKey);
            if (name != "")
            {
                items.Add(new Header(key, name, false, isOpen, true, folder, key.StartsWith(ProjectKey), key == view.Held));
            }

            if (!isOpen) continue;

            var nested = Nest(members).ToList();
            var limit = name == "" ? PerGroup * 4 : PerGroup;
            var isCut = view.IsAll && words.Length == 0 && !view.Whole.Contains(key) && nested.Count > limit;
            var side = view.Grouping == Grouping.Project;
            // The chat that is open now and those not done with are always there, however old they are.
            var visible = isCut ? nested.Where((one, at) => at < limit || one.Chat.Id == current || one.Chat.Status != Status.Idle).ToList() : nested;
            items.AddRange(visible
                .Select(one => Row(one.Chat, one.Depth + (name == "" ? 0 : 1), side ? "" : one.Chat.Project)));
            if (visible.Count < nested.Count) items.Add(new More($"Показать ещё {nested.Count - visible.Count}", key));
        }

        if (shown.Count == 0 && (words.Length == 0 || top.Count == 0))
        {
            items.Add(new Note(words.Length > 0
                ? "Ничего не нашлось"
                : view.IsArchive ? "В архиве пусто"
                : view.IsAll ? "Чатов пока нет"
                : "Здесь будут только твои чаты.\n\nОткрой «Все» и нажми звёздочку у нужных. Они останутся тут, пока сам не уберёшь."));
        }

        return (top, items);

        void AddLatest(string key, string name, List<Chat> chats, bool canClose)
        {
            if (chats.Count == 0) return;
            var isOpen = !canClose || IsOpen(key);
            top.Add(new Header(key, name, true, isOpen, canClose, Count: chats.Count));
            // The project with the latest chat stands first, so there is nothing to drag here.
            foreach (var project in isOpen ? ByFolder(chats, []) : [])
            {
                top.Add(new Header($"{key}:{project.Key}", project.First().Project, false, Folder: FolderOf(project)));
                top.AddRange(Nest(project).Select(one => Row(one.Chat, 1 + one.Depth, "", true)));
            }
        }

        // A section whose project is being dragged shows only the names.
        bool IsFolded(string section) => view.Held?.StartsWith(section) == true;

        bool IsOpen(string key) => words.Length > 0 || !view.Closed.Contains(key);

        ChatRow Row(Chat chat, int depth, string side, bool isTop = false) =>
            new(chat, depth, side, chat.Id == current, ChatRow.KeyOf(chat.Id, isTop) == view.Editing, isTop);
    }

    private static IEnumerable<Chat> Sorted(IEnumerable<Chat> list, Sorting sorting) => sorting switch
    {
        Sorting.Name => list.OrderBy(chat => chat.Title, StringComparer.CurrentCultureIgnoreCase),
        Sorting.Created => list.OrderByDescending(chat => chat.Created),
        _ => list.OrderByDescending(chat => chat.Order),
    };

    /// <summary>The part of a project's key that says which section it stands in.</summary>
    public static string SectionOf(string key) => key[..(key.IndexOf(':') + 1)];

    /// <summary>The key of the group that holds the chat in the lower list.</summary>
    public static string GroupOf(Chat chat, Grouping grouping) => grouping switch
    {
        Grouping.None => "none",
        Grouping.Date => "date:" + DayOf(chat.Order).Rank,
        _ => ProjectKey + FolderKey(chat),
    };

    public static bool IsNews(Chat chat) => chat.Status is Status.Asks or Status.Failed or Status.Finished;

    private static IEnumerable<(string Key, string Name, string? Folder, List<Chat> Members)> Groups(List<Chat> chats, View view)
    {
        if (chats.Count == 0) return [];
        return view.Grouping switch
        {
            Grouping.None => [("none", "", null, chats)],
            Grouping.Date => chats.GroupBy(chat => DayOf(chat.Order)).OrderBy(day => day.Key.Rank)
                .Select(day => ("date:" + day.Key.Rank, day.Key.Name, (string?)null, day.ToList())),
            _ => ByFolder(chats, view.Projects).Select(project =>
                (ProjectKey + project.Key, project.First().Project, FolderOf(project), project.ToList())),
        };
    }

    // By the whole path: two folders of one name are still two projects.
    private static IEnumerable<IGrouping<string, Chat>> ByFolder(IEnumerable<Chat> chats, IReadOnlyList<string> order) =>
        chats.GroupBy(FolderKey).OrderBy(project => order.IndexOf(project.Key) is >= 0 and var at ? at : int.MaxValue);

    private static string FolderKey(Chat chat) => ChatSource.IsScratch(chat.Folder) ? "" : chat.Folder.TrimEnd('\\', '/').ToLowerInvariant();

    /// <summary>The section's order after one project takes another's place.</summary>
    /// <param name="shown">The keys of the section's projects, as they stand now.</param>
    public static List<string> Move(IReadOnlyList<string> order, IEnumerable<string> shown, string held, string target)
    {
        var next = shown.Select(FolderOf).ToList();
        var (from, to) = (next.IndexOf(FolderOf(held)), next.IndexOf(FolderOf(target)));
        if (from < 0 || to < 0) return [.. order];
        var moved = next[from];
        next.RemoveAt(from);
        next.Insert(to, moved);

        // Projects that are not on screen now, such as those with no chat at work, keep their places.
        var visible = new Queue<string>(next);
        var isShown = next.ToHashSet();
        var all = order.Select(one => isShown.Contains(one) ? visible.Dequeue() : one).ToList();
        all.AddRange(visible);
        return all;

        static string FolderOf(string key) => key[SectionOf(key).Length..];
    }

    public static bool IsWorking(string key) => SectionOf(key) == WorkingKey;

    private static int IndexOf(this IReadOnlyList<string> list, string value)
    {
        for (var at = 0; at < list.Count; at++)
        {
            if (list[at] == value) return at;
        }

        return -1;
    }

    private static string? FolderOf(IGrouping<string, Chat> project) => project.Key == "" || project.First().IsCloud ? null : project.First().Folder;

    private static (int Rank, string Name) DayOf(long time) =>
        (DateTime.Today - DateTimeOffset.FromUnixTimeMilliseconds(time).LocalDateTime.Date).Days switch
        {
            <= 0 => (0, "Сегодня"),
            1 => (1, "Вчера"),
            < 7 => (2, "На этой неделе"),
            < 31 => (3, "За месяц"),
            _ => (4, "Раньше"),
        };

    /// <summary>Puts a fork right under the chat it came from, when both are in the group.</summary>
    private static IEnumerable<(Chat Chat, int Depth)> Nest(IEnumerable<Chat> group)
    {
        var list = group.ToList();
        var ids = list.Select(chat => chat.Id).ToHashSet();
        var children = list.Where(IsChild).ToLookup(chat => chat.Parent!);
        var placed = new HashSet<string>();
        foreach (var chat in list.Where(chat => !IsChild(chat)))
        {
            foreach (var one in With(chat, 0)) yield return one;
        }

        bool IsChild(Chat chat) => chat.Parent is not null && chat.Parent != chat.Id && ids.Contains(chat.Parent);

        IEnumerable<(Chat, int)> With(Chat chat, int depth)
        {
            if (!placed.Add(chat.Id)) yield break;
            yield return (chat, Math.Min(depth, 1));
            foreach (var one in children[chat.Id].SelectMany(child => With(child, depth + 1))) yield return one;
        }
    }
}
