using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ChatMenu;

public partial class MainWindow : Window
{
    private const double NarrowWidth = 44;

    private readonly Store _store = new();
    private readonly ChatSource _source = new();
    private readonly Zoom _zoom = new();
    // How many times larger than drawn the menu is now.
    private double _scale = 1;
    // Turned with Ctrl held but not passed on to Claude yet; a whole notch is 120.
    private int _turned;
    private bool _isZooming;
    private readonly Dock _dock;
    private readonly Pane _top, _rest;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    // As read from the app, and the same with the person's own marks on.
    private List<Chat> _read = [], _chats = [];
    private string? _open;
    // How each chat stood at the last look: its latest turn edge, and whether it was at work.
    private readonly Dictionary<string, (long Edge, bool IsBusy)> _last;
    // Just archived or restored: off the list at once, until the app catches up.
    private readonly Dictionary<string, DateTime> _gone = [];
    private string? _editing;
    private TextBox? _nameBox;
    private readonly HashSet<string> _whole = [];
    private readonly Asks _asks = new();
    private Account? _account;
    private bool _isAccountShown;
    private uint _claude;
    private IntPtr _window;
    private bool _isArchive;
    private DateTime _saidUntil;
    private bool _isLoading;

    private Store.Data My => _store.Value;
    private string? Held => _top.Drag.Held ?? _rest.Drag.Held;
    private IEnumerable<ChatRow> ChatRows => _top.Items.Concat(_rest.Items).OfType<ChatRow>();

    public MainWindow()
    {
        InitializeComponent();
        // The last look of the run before: whoever was at work then and isn't now has stopped meanwhile.
        _last = ChatSource.LastBusy(My);
        // Open again, so the cross pressed before no longer counts.
        My.ClosedWith = null;
        // Keeps the date the waiting questions count from.
        _store.Save();
        _dock = new Dock(this);
        _top = new Pane(TopScroller, TopList, Hold, Reorder);
        _rest = new Pane(Scroller, List, Hold, Reorder);
        SizeChanged += (_, _) => Divide();
        ApplyTheme();
        SystemEvents.UserPreferenceChanged += OnPreference;
        (My.IsAll ? AllTab : MainTab).IsChecked = true;
        MainTab.Checked += OnTab;
        AllTab.Checked += OnTab;
        var keys = new HotKeys(this, Come,
        [
            new(ModifierKeys.None, Key.Down, () => Enter(1), true),
            new(ModifierKeys.None, Key.Up, () => Enter(-1), true),
            new(ModifierKeys.None, Key.F2, () => Edit(Hovered()?.Key)),
            new(ModifierKeys.Control, Key.D, () => Star(Hovered())),
            new(ModifierKeys.Control, Key.U, () => MarkRead(Hovered())),
            new(ModifierKeys.Control, Key.Enter, () => Split(Hovered()), true),
            new(ModifierKeys.Control, Key.F, Find),
            new(ModifierKeys.Control, Key.N, () => Start(() => Links.NewChat(null))),
            new(ModifierKeys.Control, Key.D1, () => MainTab.IsChecked = true),
            new(ModifierKeys.Control, Key.D2, () => AllTab.IsChecked = true),
        ]);
        Deactivated += (_, _) => FinishName();
        // An empty place takes no keyboard, so a press there has to close the name by itself.
        PreviewMouseDown += (_, e) =>
        {
            if (_editing is not null && e.OriginalSource is DependencyObject at && NameBoxOver(at) is null) FinishName();
        };
        SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!.AddHook(OnMouseActivate);
            _dock.Attach();
            keys.Attach();
            Tick();
        };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _store.Finish();
            _dock.Release();
            SystemEvents.UserPreferenceChanged -= OnPreference;
            Application.Current.Shutdown();
        };
    }

    private async void Tick()
    {
        // The person is dragging the edge or scrolling: an update now would only make it jerk.
        if (_isLoading || Grip.IsDragging || Divider.IsDragging || _top.IsBusy || _rest.IsBusy) return;
        _isLoading = true;
        try
        {
            var isArchive = _isArchive;
            var (claude, scale, chats, account) = await Task.Run(() =>
            {
                var found = _dock.FindClaude();
                return (found, _zoom.Next(found, Dock.ButtonHeight(found), DateTime.UtcNow), _source.Load(isArchive), Account.Load());
            });
            if (Grip.IsDragging) return;
            _window = claude;
            Resize(scale);
            ShowAccount(account);
            if (_dock.Follow(claude, Wanted()) is { } id && id != _claude)
            {
                // Claude has just started, or this menu has: one list on screen is enough.
                _claude = id;
                _asks.Send(Asks.Hide);
            }

            if (_asks.TakeProblem() is { } problem)
            {
                Say(problem);
                _gone.Clear();
            }

            if (DateTime.UtcNow > _saidUntil) Said.Visibility = Visibility.Collapsed;
            // The person may have switched to the archive while this was read.
            if (isArchive != _isArchive) return;
            _read = chats;
            NoteLeft();
            Personalize();
        }
        catch (Exception error)
        {
            Store.Log(error);
        }
        finally
        {
            _isLoading = false;
        }
    }

    /// <summary>Shows everything here as much larger or smaller as Claude shows its page.</summary>
    private void Resize(double scale)
    {
        if (Math.Abs(scale - _scale) < 0.001) return;
        _scale = scale;
        var transform = new ScaleTransform(scale, scale);
        transform.Freeze();
        Application.Current.Resources["Scale"] = transform;
        Divide();
    }

    /// <summary>A question left without an answer goes from the finished ones to those that wait.</summary>
    private void NoteLeft()
    {
        if (_isArchive) return;
        var before = _open;
        _open = _read.MaxBy(chat => Math.Max(chat.LastSeen, My.Seen.GetValueOrDefault(chat.Id)))?.Id;
        var isChanged = ChatSource.NoteLeft(_read, My, (before, _open));
        isChanged |= ChatSource.NoteEnded(_read, My, _last, (before, _open));
        if (isChanged) _store.Save();
    }

    /// <summary>A press on a row leaves the keyboard with Claude: taking it for a moment made both windows blink.</summary>
    private IntPtr OnMouseActivate(IntPtr handle, int message, IntPtr wide, IntPtr value, ref bool isHandled)
    {
        const int mouseActivate = 0x21, leftDown = 0x201, noActivate = 3;
        if (message != mouseActivate || IsActive || (value.ToInt64() >> 16 & 0xFFFF) != leftDown) return IntPtr.Zero;
        // A pop-up menu needs the keyboard here, or a press in Claude wouldn't close it.
        if (Mouse.DirectlyOver is not FrameworkElement { DataContext: Item } over || IsInDots(over)) return IntPtr.Zero;
        isHandled = true;
        return noActivate;

        static bool IsInDots(DependencyObject at)
        {
            for (var one = at; one is Visual; one = VisualTreeHelper.GetParent(one))
            {
                if (one is Button { Name: "Dots" } or TextBox) return true;
            }

            return false;
        }
    }

    private void ShowAccount(Account? account)
    {
        if (_isAccountShown && account == _account) return;
        (_account, _isAccountShown) = (account, true);
        AccountLetter.Text = My.Name[..1].ToUpper();
        AccountName.Text = My.Name;
        AccountPlan.Text = account is null ? "" : " · " + account.Plan;
        Ring.Visibility = account is null ? Visibility.Collapsed : Visibility.Visible;
        if (account is null) return;
        RingArc.Data = Account.Arc(account.Used, 8.35, 7.3);
        Ring.ToolTip = $"Израсходовано {account.Used:0} %";
    }

    private void OnAccount(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AccountButton, Placement = PlacementMode.Top, FontSize = 15, MinWidth = Math.Clamp(ActualWidth / _scale - 12, 260, 380) };
        menu.Items.Add(new MenuItem { Header = My.Mail == "" ? My.Name : My.Mail, IsEnabled = false });
        Add("\uE713", "Настройки", "Ctrl+,", () => Press(Dock.SettingsKey, ","));
        Add("\uEC4A", "Лимиты", _account?.Fullest is { } limit ? $"{limit.Used:0} % · {limit.Day}" : "", ShowLimits);
        Add("\uE897", "Помощь", "\u2197", () => Start(() => Links.OpenPage(Links.Help)));
        menu.Items.Add(new Separator());
        Add("\uE8FD", "Все тарифы", "\u2197", () => Start(() => Links.OpenPage(Links.Plans)));
        Add("\uE8EA", "Приложения и расширения", "\u2197", () => Start(() => Links.OpenPage(Links.Apps)));
        Add("\uE8D7", "Ключи API", "\u2197", () => Start(() => Links.OpenPage(Links.Keys)));
        menu.Items.Add(new Separator());
        Add("\uE700", "Панель Claude: язык, отзыв, выход", "Ctrl+B", TogglePanel);
        menu.IsOpen = true;

        void Add(string sign, string text, string side, Action act)
        {
            var icon = new TextBlock { Text = sign, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 17 };
            var item = new MenuItem { Header = text, Icon = icon, InputGestureText = side };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
    }

    private async void Press(ushort key, string name)
    {
        // A pop-up menu has to be gone first, or the keys would reach it and not Claude.
        await Task.Delay(80);
        if (!await _dock.Press(key)) Say($"Не получилось перейти в Claude. Нажми в нём Ctrl и «{name}».");
    }

    /// <summary>Ctrl and the wheel over the menu do what they do over Claude. The menu then follows its zoom.</summary>
    private async void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Dock.IsControlDown) return;
        // Before the lists, which would scroll.
        e.Handled = true;
        _turned += e.Delta;
        if (_isZooming) return;
        _isZooming = true;
        try
        {
            while (Math.Abs(_turned) >= 120)
            {
                var isLarger = _turned > 0;
                _turned -= isLarger ? 120 : -120;
                if (await _dock.Press(isLarger ? Dock.LargerKey : Dock.SmallerKey)) continue;
                _turned = 0;
                Say("Не получилось перейти в Claude. Поменяй масштаб в его окне.");
            }
        }
        finally
        {
            _isZooming = false;
        }
    }

    // Its own press, or the whole line under it would open the menu too.
    private void OnRingDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnRing(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowLimits();
    }

    private void ShowLimits()
    {
        var menu = new ContextMenu { PlacementTarget = AccountButton, Placement = PlacementMode.Top };
        var card = new StackPanel { Width = Math.Clamp(ActualWidth / _scale - 60, 200, 320), Margin = new Thickness(0, 4, -24, 4) };
        card.Children.Add(Words($"Лимиты · {_account?.Plan ?? "нет данных"}", 15, "Ink", FontWeights.SemiBold));
        foreach (var limit in _account?.Limits ?? [])
        {
            var line = new DockPanel { Margin = new Thickness(0, 14, 0, 6) };
            var used = Words($"{limit.Used:0} %", 14, "Ink");
            DockPanel.SetDock(used, System.Windows.Controls.Dock.Right);
            line.Children.Add(used);
            line.Children.Add(Words(limit.Name, 14, "Ink"));
            card.Children.Add(line);
            var part = Math.Clamp(limit.Used, 0, 100) / 100;
            var bar = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left, Width = card.Width * part };
            bar.SetResourceReference(Border.BackgroundProperty, part >= 0.9 ? "Bad" : "Used");
            var track = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Child = bar };
            track.SetResourceReference(Border.BackgroundProperty, "Track");
            card.Children.Add(track);
            if (limit.Reset != "") card.Children.Add(Words(limit.Reset, 12.5, "Soft", margin: 5));
        }

        card.Children.Add(Words(_account is null
            ? "Claude ещё не прислал лимиты. Они приходят, пока открыт хотя бы один чат."
            : $"По данным Claude на {_account.Read:HH:mm}", 12.5, "Soft", margin: 14));
        menu.Items.Add(new MenuItem { Header = card, IsEnabled = false });
        menu.IsOpen = true;

        static TextBlock Words(string text, double size, string color, FontWeight? weight = null, double margin = 0)
        {
            var words = new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, Margin = new Thickness(0, margin, 0, 0), TextWrapping = TextWrapping.Wrap };
            words.SetResourceReference(TextBlock.ForegroundProperty, color);
            return words;
        }
    }

    private double Wanted() => (My.IsNarrow ? NarrowWidth : My.Width) * _scale;

    /// <summary>Redraws from what is already read, so nothing the person presses waits for the disk.</summary>
    private void Personalize()
    {
        var now = DateTime.UtcNow;
        foreach (var id in _gone.Where(one => one.Value < now).Select(one => one.Key).ToList()) _gone.Remove(id);
        _chats = ChatSource.Personal(_read.Where(chat => !_gone.ContainsKey(chat.Id)), My);
        Draw();
    }

    private void Draw()
    {
        Wide.Visibility = My.IsNarrow ? Visibility.Collapsed : Visibility.Visible;
        Narrow.Visibility = My.IsNarrow ? Visibility.Visible : Visibility.Collapsed;
        Grip.Visibility = Wide.Visibility;
        SearchHint.Visibility = Search.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        MainTab.Content = Named("Основные", _chats.Count(chat => chat.IsMain));
        AllTab.Content = Named(_isArchive ? "Архив" : "Все", _chats.Count);
        Badge.Text = _chats.Count(Rows.IsNews).ToString();

        var (top, rest) = Rows.Build(_chats, new View(
            My.IsAll, _isArchive, Search.Text, My.Grouping, My.Sorting,
            My.Closed.ToHashSet(), _whole, _editing, My.Projects, My.WorkingProjects, Held));
        // A half-typed name stays until it is done.
        if (_editing is null || !ChatRows.Any(row => row.IsEditing && row.Key == _editing))
        {
            // A changed row is a new row on screen, so the keyboard has to be put back on it.
            var focused = IsActive ? Focused() : null;
            _top.Merge(top);
            _rest.Merge(rest);
            TopCard.Visibility = top.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (focused is not null && _editing is null && Focused() is null) Focus(focused, isShown: false);
        }

        static string Named(string name, int count) => count == 0 ? name : $"{name}  {count}";
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    // Null when the row left the list as it was pressed.
    private static ChatRow? RowOf(object sender) => ((FrameworkElement)sender).DataContext as ChatRow;

    private void Change(Action change)
    {
        change();
        _store.Save();
        Personalize();
    }

    private void Open(ChatRow? row)
    {
        if (row is null) return;
        var wasNews = Rows.IsNews(row.Chat);
        Change(() =>
        {
            My.Seen[row.Id] = Now();
            // The chat left behind was before the person's eyes: no need to wait a second for the next look.
            if (_open is { } left && left != row.Id) My.Ended.Remove(left);
        });
        Start(() => Links.OpenChat(row.Id));
        if (wasNews) Reveal(row.Chat);
    }

    /// <summary>A finished chat, once opened, goes back to its project: shows where that is.</summary>
    private void Reveal(Chat chat)
    {
        // One that still waits for an answer stays at the top, even if its section is closed.
        if (_chats.Any(one => one.Id == chat.Id && one.Status != Status.Idle)) return;
        var group = Rows.GroupOf(chat, My.Grouping);
        if (My.Closed.Contains(group)) Change(() => My.Closed.Remove(group));
        _rest.ScrollTo(chat.Id);
    }

    // Handing a link to Windows can take a second, so it never holds the window.
    private async void Start(Action open)
    {
        try
        {
            await Task.Run(open);
        }
        catch (Exception error)
        {
            Store.Log(error);
            Say("Не получилось открыть: " + error.Message);
        }
    }

    private void Remove(ChatRow row, string action)
    {
        _asks.Send(action, row.Id);
        _gone[row.Id] = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        Personalize();
    }

    private void Say(string text)
    {
        SaidText.Text = text;
        Said.Visibility = Visibility.Visible;
        _saidUntil = DateTime.UtcNow + TimeSpan.FromSeconds(8);
    }

    private void Archive(ChatRow? row)
    {
        if (row is null) return;
        if (row.Chat.IsArchived)
        {
            Remove(row, Asks.Unarchive);
            return;
        }

        // Claude removes such a copy with the chat, and files Git ignores can't be brought back.
        if (row.Chat.HasWorktree && MessageBox.Show(this,
                $"У чата «{row.Title}» своя рабочая копия проекта. Claude уберёт её вместе с чатом, и файлы, которых нет в Git, могут пропасть.\n\nВсё равно в архив?",
                "Чаты", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (row.Id == OnScreen()) LeaveAndArchive(row);
        else Remove(row, Asks.Archive);
    }

    /// <summary>Claude keeps the chat that is open on screen, so the one looked at before it is opened first.</summary>
    private async void LeaveAndArchive(ChatRow row)
    {
        if (_chats.Where(chat => chat.Id != row.Id).MaxBy(chat => chat.LastSeen) is { } next)
        {
            var since = Now();
            _gone[row.Id] = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            Change(() => My.Seen[next.Id] = since);
            Start(() => Links.OpenChat(next.Id));
            for (var wait = 0; wait < 40 && !IsOpened(next.Id, since); wait++) await Task.Delay(100);
        }

        Remove(row, Asks.Archive);
    }

    // By Claude's own record, not by the press here: only then has the window really changed.
    private bool IsOpened(string id, long since) => _read.Any(chat => chat.Id == id && chat.LastSeen >= since);

    private void Star(ChatRow? row)
    {
        if (row is null) return;
        Change(() =>
        {
            if (!My.Main.Remove(row.Id)) My.Main.Add(row.Id);
        });
    }

    /// <param name="key">The key of the row, not of the chat: a chat can have two.</param>
    private void Edit(string? key)
    {
        if (key is null && _editing is null) return;
        _editing = key;
        Draw();
    }

    /// <summary>Keeps what was typed and closes the field, as Explorer does.</summary>
    private void FinishName()
    {
        if (_nameBox is { } box && _editing is not null) Rename(box);
    }

    private static TextBox? NameBoxOver(DependencyObject at)
    {
        for (var one = at; one is Visual; one = VisualTreeHelper.GetParent(one))
        {
            if (one is TextBox { DataContext: ChatRow } box) return box;
        }

        return null;
    }

    private void Find()
    {
        if (!IsActive) Activate();
        Search.Focus();
        Search.SelectAll();
    }

    private void Rename(TextBox box)
    {
        if (_editing is not { } key || RowOf(box) is not { } row || row.Key != key) return;
        var id = row.Id;
        var name = box.Text.Trim();
        _editing = null;
        Change(() =>
        {
            if (name == "" || name == row.Chat.OwnTitle) My.Names.Remove(id);
            else My.Names[id] = name;
        });
        // The menu keeps its own copy, so the name holds even if Claude can't be reached.
        if (name != "" && name != row.Chat.OwnTitle) _asks.Send(Asks.Rename, id, name);
    }

    private ChatRow? Focused() => (Keyboard.FocusedElement as FrameworkElement)?.DataContext as ChatRow;

    private ChatRow? Hovered() => (Mouse.DirectlyOver as FrameworkElement)?.DataContext as ChatRow;

    /// <param name="isShown">Whether to scroll to it: not when only the row was redrawn.</param>
    private bool Focus(ChatRow row, bool isShown = true)
    {
        // If that very row is gone, the chat's other one will do.
        var isTop = Has(_top, true) && (row.IsTop || !Has(_rest, false));
        var (pane, key) = (isTop ? _top : _rest, ChatRow.KeyOf(row.Id, isTop));
        if (pane.Items.FirstOrDefault(one => one.Key == key) is not { } item) return false;
        pane.List.UpdateLayout();
        if (pane.List.ItemContainerGenerator.ContainerFromItem(item) is not { } place) return false;
        if (FindOpen(place) is not { } open || !open.Focus()) return false;
        // With a little air, so the row never sticks to the edge of the list.
        if (isShown) ((FrameworkElement)place).BringIntoView(new Rect(0, -48, 1, 48 + 40 + 48));
        return true;

        bool Has(Pane place, bool isUpper) => place.Items.Any(one => one.Key == ChatRow.KeyOf(row.Id, isUpper));

        static Button? FindOpen(DependencyObject from)
        {
            for (var at = 0; at < VisualTreeHelper.GetChildrenCount(from); at++)
            {
                var child = VisualTreeHelper.GetChild(from, at);
                if (child is Button { Name: "Open" } open) return open;
                if (FindOpen(child) is { } deeper) return deeper;
            }

            return null;
        }
    }

    /// <summary>Brings the keyboard here, to the chat that is open now.</summary>
    private void Come()
    {
        if (My.IsNarrow) Change(() => My.IsNarrow = false);
        _dock.Follow(_window, Wanted());
        Activate();
        var rows = ChatRows.ToList();
        if ((rows.Find(row => row.IsCurrent) ?? rows.FirstOrDefault()) is { } row) Focus(row);
    }

    /// <summary>An arrow pressed with the mouse over the menu: the keyboard comes here, from the chat under the pointer.</summary>
    private void Enter(int by)
    {
        var from = Hovered();
        Activate();
        if (from is not null && Focus(from)) Step(by);
        else Come();
    }

    private void Split(ChatRow? row)
    {
        if (row is not null) _asks.Send(Asks.Split, row.Id, on: OnScreen());
    }

    private void Step(int by)
    {
        var rows = ChatRows.ToList();
        if (rows.Count == 0) return;
        var at = Focused() is { } focused ? rows.FindIndex(row => row.Key == focused.Key) : by > 0 ? -1 : rows.Count;
        Focus(rows[Math.Clamp(at + by, 0, rows.Count - 1)]);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_editing is not null) return;
        var isControl = Keyboard.Modifiers == ModifierKeys.Control;
        if (!isControl && Keyboard.Modifiers != ModifierKeys.None) return;
        var isTyping = Search.IsKeyboardFocused;
        // The chat under the keyboard. The pointer's one would be a surprise for Delete.
        var row = Focused();
        Action? act = (isControl, e.Key) switch
        {
            (true, Key.F) => Find,
            (true, Key.N) => () => Start(() => Links.NewChat(null)),
            (true, Key.D1) => () => MainTab.IsChecked = true,
            (true, Key.D2) => () => AllTab.IsChecked = true,
            (true, Key.OemPlus or Key.Add) => () => Press(Dock.LargerKey, "+"),
            (true, Key.OemMinus or Key.Subtract) => () => Press(Dock.SmallerKey, "−"),
            (true, Key.D0 or Key.NumPad0) => () => Press(Dock.UsualSizeKey, "0"),
            (false, Key.Down) => () => Step(1),
            (false, Key.Up) => () => Step(-1),
            (false, Key.PageDown) => () => Step(10),
            (false, Key.PageUp) => () => Step(-10),
            (false, Key.Escape) when Search.Text == "" => _dock.GiveBack,
            (false, Key.Enter) when isTyping => () => Open(ChatRows.FirstOrDefault()),
            _ when row is null || isTyping => null,
            (false, Key.Enter) => () => Open(row),
            (false, Key.F2) => () => Edit(row.Key),
            (false, Key.Delete) => () => Archive(row),
            (true, Key.Enter) => () => Split(row),
            (true, Key.D) => () => Star(row),
            (true, Key.U) => () => MarkRead(row),
            (true, Key.C) => () => CopyLink(row),
            _ => null,
        };
        if (act is null) return;
        e.Handled = true;
        act();
    }

    private void OnChat(object sender, RoutedEventArgs e) => Open(RowOf(sender));
    private void OnOpenItem(object sender, RoutedEventArgs e) => Open(RowOf(sender));
    private void OnStarItem(object sender, RoutedEventArgs e) => Star(RowOf(sender));
    private void OnRenameItem(object sender, RoutedEventArgs e) => Edit(RowOf(sender)?.Key);
    private void OnSplitItem(object sender, RoutedEventArgs e) => Split(RowOf(sender));
    private void OnArchiveItem(object sender, RoutedEventArgs e) => Archive(RowOf(sender));

    private void OnReadItem(object sender, RoutedEventArgs e) => MarkRead(RowOf(sender));

    private void MarkRead(ChatRow? row)
    {
        if (row is null) return;
        if (row.Chat.Status == Status.Waiting)
        {
            Change(() => My.Dropped[row.Id] = Now());
            return;
        }

        var isRead = Rows.IsNews(row.Chat);
        _asks.Send(isRead ? Asks.Read : Asks.Unread, row.Id);
        Change(() =>
        {
            if (!isRead) My.Seen.Remove(row.Id);
            else if (row.Chat is { Status: Status.Asks, IsBlocked: false }) ChatSource.Leave(row.Id, My);
            else My.Seen[row.Id] = Now();
        });
    }

    private void OnFolderItem(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) Start(() => Links.OpenFolder(row.Chat.Folder));
    }

    private void OnLinkItem(object sender, RoutedEventArgs e) => CopyLink(RowOf(sender));

    private void CopyLink(ChatRow? row)
    {
        if (row is null) return;
        Clipboard.SetText(Links.ToChat(row.Id));
        Say("Ссылка скопирована");
    }

    private void OnNew(object sender, RoutedEventArgs e) => Start(() => Links.NewChat(null));

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is Header { Folder: { } folder }) Start(() => Links.NewChat(folder));
    }

    private List<string> OrderOf(string key) => Rows.IsWorking(key) ? My.WorkingProjects : My.Projects;

    private void SetOrder(string key, List<string> order)
    {
        if (Rows.IsWorking(key)) My.WorkingProjects = order;
        else My.Projects = order;
    }

    private Pane PaneOf(Item item) => _top.Items.Any(one => one.Key == item.Key) ? _top : _rest;

    private void Hold(string? held)
    {
        if (held is null) _store.Save();
        Draw();
    }

    private void Reorder(string held, string target)
    {
        Order(held, target);
        Draw();
    }

    private void Order(string held, string target)
    {
        var shown = _top.Items.Concat(_rest.Items).OfType<Header>()
            .Where(one => one.CanDrag && Rows.SectionOf(one.Key) == Rows.SectionOf(held)).Select(one => one.Key);
        SetOrder(held, Rows.Move(OrderOf(held), shown, held, target));
    }

    private void OnProjectMenu(object sender, ContextMenuEventArgs e)
    {
        var line = (FrameworkElement)sender;
        if (line.DataContext is not Header { Folder: { } folder } header) return;
        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = line, Placement = PlacementMode.MousePoint };
        Add("Новый чат", () => Start(() => Links.NewChat(folder)));
        Add("Открыть папку", () => Start(() => Links.OpenFolder(folder)));
        if (header.CanDrag)
        {
            menu.Items.Add(new Separator());
            Add("Поднять наверх", () =>
            {
                if (PaneOf(header).Items.OfType<Header>().FirstOrDefault(one => one.CanDrag && Rows.SectionOf(one.Key) == Rows.SectionOf(header.Key)) is { } first)
                {
                    PaneOf(header).Glide.Run(() => Change(() => Order(header.Key, first.Key)));
                }
            });
            if (OrderOf(header.Key).Count > 0) Add("Сбросить порядок проектов", () => PaneOf(header).Glide.Run(() => Change(() => SetOrder(header.Key, []))));
        }

        menu.IsOpen = true;

        void Add(string text, Action act)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
    }

    private void OnView(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (Button)sender, Placement = PlacementMode.Custom };
        // Right edges line up; 12 is the room its shadow takes.
        menu.CustomPopupPlacementCallback = (popup, button, _) =>
            [new CustomPopupPlacement(new Point(button.Width - popup.Width + 12 * _scale, button.Height - 6 * _scale), PopupPrimaryAxis.None)];
        Title("Группировать");
        Pick("По проектам", My.Grouping == Grouping.Project, () => My.Grouping = Grouping.Project);
        Pick("По дате", My.Grouping == Grouping.Date, () => My.Grouping = Grouping.Date);
        Pick("Одним списком", My.Grouping == Grouping.None, () => My.Grouping = Grouping.None);
        menu.Items.Add(new Separator());
        Title("Порядок");
        Pick("Недавние сверху", My.Sorting == Sorting.Recent, () => My.Sorting = Sorting.Recent);
        Pick("Новые сверху", My.Sorting == Sorting.Created, () => My.Sorting = Sorting.Created);
        Pick("По названию", My.Sorting == Sorting.Name, () => My.Sorting = Sorting.Name);
        menu.Items.Add(new Separator());
        Pick("Показать архив", _isArchive, () =>
        {
            _isArchive = !_isArchive;
            _read = [];
            Tick();
        });
        menu.Items.Add(new Separator());
        Title("Клавиши");
        Key("Перейти в меню", "Ctrl+Alt+M");
        Key("По чатам", "мышь на меню, ↑ ↓");
        Key("Вернуться в Claude", "Esc");
        Key("Найти", "Ctrl+F");
        Key("Новый чат", "Ctrl+N");
        Key("Основные / Все", "Ctrl+1 / Ctrl+2");
        menu.IsOpen = true;

        void Key(string text, string keys) =>
            menu.Items.Add(new MenuItem { Header = text, InputGestureText = keys, IsEnabled = false });

        void Title(string text) => menu.Items.Add(new MenuItem { Header = text, IsEnabled = false });

        void Pick(string text, bool isOn, Action change)
        {
            var item = new MenuItem { Header = text, IsChecked = isOn };
            item.Click += (_, _) => Change(change);
            menu.Items.Add(item);
        }
    }

    private void OnRowMenu(object sender, ContextMenuEventArgs e)
    {
        if (RowOf(sender) is not { IsEditing: false } row) return;
        e.Handled = true;
        ShowMenu(row, (UIElement)sender, PlacementMode.MousePoint);
    }

    // Made when asked for: one ready in every row made the whole list slow.
    private void ShowMenu(ChatRow row, UIElement target, PlacementMode placement)
    {
        var menu = (ContextMenu)FindResource("RowMenu");
        menu.DataContext = row;
        menu.PlacementTarget = target;
        menu.Placement = placement;
        menu.IsOpen = true;
    }

    private void OnStar(object sender, RoutedEventArgs e) => Star(RowOf(sender));

    private void OnDots(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) ShowMenu(row, (Button)sender, PlacementMode.Bottom);
    }

    private void OnNameLoaded(object sender, RoutedEventArgs e)
    {
        var box = (TextBox)sender;
        if (RowOf(box) is not { IsEditing: true }) return;
        _nameBox = box;
        Activate();
        box.Focus();
        box.SelectAll();
    }

    private void OnNameKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        var row = RowOf(sender);
        if (e.Key == Key.Enter) Rename((TextBox)sender);
        else Edit(null);
        if (row is not null) Focus(row);
    }

    private void OnNameLost(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (((TextBox)sender).DataContext is ChatRow { IsEditing: true }) Rename((TextBox)sender);
    }

    private void OnHeader(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not Header { CanClose: true } header) return;
        PaneOf(header).Glide.Run(() => Change(() =>
        {
            if (!My.Closed.Remove(header.Key)) My.Closed.Add(header.Key);
        }));
    }

    private void OnMore(object sender, RoutedEventArgs e)
    {
        _whole.Add(((More)((FrameworkElement)sender).DataContext).Target);
        Draw();
    }

    private void OnTab(object sender, RoutedEventArgs e) => Change(() =>
    {
        My.IsAll = AllTab.IsChecked == true;
        if (!_isArchive) return;
        _isArchive = false;
        _read = [];
        Tick();
    });

    private void OnSearch(object sender, TextChangedEventArgs e) => Draw();

    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Search.Clear();
    }

    /// <summary>Sets where the upper part ends. The list under it always keeps some room.</summary>
    private void Divide()
    {
        var height = ActualHeight / _scale;
        var room = Math.Max(60, height - 420);
        // Left alone, it fits what it holds, but never takes the whole menu.
        TopScroller.MaxHeight = My.TopHeight > 0 ? room : height * 0.42;
        TopScroller.Height = My.TopHeight > 0 ? Math.Min(My.TopHeight, room) : double.NaN;
    }

    private void OnDivide(object sender, DragDeltaEventArgs e)
    {
        My.TopHeight = Math.Clamp(TopScroller.ActualHeight + e.VerticalChange, 60, Math.Max(60, ActualHeight / _scale - 420));
        Divide();
    }

    private void OnDivided(object sender, DragCompletedEventArgs e) => _store.Save();

    private void OnDivideReset(object sender, MouseButtonEventArgs e)
    {
        My.TopHeight = 0;
        Divide();
        _store.Save();
    }

    private void OnNarrow(object sender, RoutedEventArgs e)
    {
        Change(() => My.IsNarrow = !My.IsNarrow);
        _dock.Follow(_window, Wanted());
    }

    private void OnAppMenu(object sender, RoutedEventArgs e) => TogglePanel();

    private void TogglePanel()
    {
        _asks.ForgetHide();
        Press(Dock.PanelKey, "B");
    }

    private string? OnScreen() => _chats.MaxBy(chat => chat.LastSeen)?.Id;

    private void OnClose(object sender, RoutedEventArgs e)
    {
        My.ClosedWith = Launch.Current();
        _store.Save();
        Close();
    }

    // The edge follows the pointer; Claude's window moves once, as it is let go.
    private void OnResize(object sender, DragDeltaEventArgs e)
    {
        My.Width = Math.Clamp(Mouse.GetPosition(this).X / _scale, 230, 620);
        _dock.Stretch(Wanted());
    }

    private void OnResized(object sender, DragCompletedEventArgs e)
    {
        _store.Save();
        _dock.Follow(_window, Wanted());
    }

    private void OnPreference(object sender, UserPreferenceChangedEventArgs e) => Dispatcher.Invoke(ApplyTheme);

    private void ApplyTheme()
    {
        var isLight = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is 1;
        (string Name, string Light, string Dark)[] colors =
        [
            ("Ground", "#F5F4EF", "#1F1F1F"), ("Sunk", "#EBE9E1", "#292929"), ("Hover", "#E4E1D7", "#303030"),
            ("Raised", "#FFFFFF", "#404040"), ("Line", "#DAD7CC", "#333333"), ("Ink", "#1F1E1D", "#EFEFEF"),
            ("Soft", "#6B6860", "#9E9E9E"), ("Calm", "#57544D", "#BDBDBD"), ("Accent", "#B4532F", "#E08A66"), ("Good", "#3C7A3A", "#86C07F"),
            ("Popup", "#FFFFFF", "#2B2B2B"), ("PopupHover", "#EFEDE6", "#3A3A3A"), ("PopupLine", "#DAD7CC", "#434343"),
            ("Track", "#CFCCC2", "#4C4C4C"), ("Used", "#257DE0", "#257DE0"), ("Bad", "#B3392F", "#E5776C"), ("Busy", "#3A6EA5", "#82AEDB"),
        ];
        foreach (var (name, light, dark) in colors)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isLight ? light : dark));
            brush.Freeze();
            Application.Current.Resources[name] = brush;
            // The same color coming in from nothing: a long title goes under it.
            var fade = new LinearGradientBrush(Color.FromArgb(0, brush.Color.R, brush.Color.G, brush.Color.B), brush.Color, 0);
            fade.Freeze();
            Application.Current.Resources[name + "Fade"] = fade;
        }
    }
}
