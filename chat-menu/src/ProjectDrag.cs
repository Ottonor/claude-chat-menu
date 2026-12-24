using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ChatMenu;

/// <summary>
/// Lets a project be dragged up or down by its name. While it is held, its section folds to the names,
/// the held one stays under the pointer, and the others slide out of its way.
/// </summary>
public sealed class ProjectDrag
{
    private const double StartAfter = 5, EdgeZone = 36, EdgeStep = 7;

    private readonly ScrollViewer _viewer;
    private readonly Glide _glide;
    private readonly Action<string?> _hold;
    private readonly Action<string, string> _move;
    private Header? _pressed;
    private double _from, _grip;

    /// <param name="hold">The key now held, or null when it is let go.</param>
    /// <param name="move">Puts the first project in the place of the second.</param>
    public ProjectDrag(ScrollViewer viewer, Glide glide, Action<string?> hold, Action<string, string> move)
    {
        (_viewer, _glide, _hold, _move) = (viewer, glide, hold, move);
        viewer.PreviewMouseLeftButtonDown += OnDown;
        viewer.PreviewMouseMove += OnMove;
        viewer.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (Held is not null) e.Handled = true;
            End();
        };
        viewer.LostMouseCapture += (_, e) =>
        {
            if (e.OriginalSource == viewer) End();
        };
    }

    public string? Held { get; private set; }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        _pressed = (e.OriginalSource as FrameworkElement)?.DataContext as Header is { CanDrag: true } header ? header : null;
        _from = e.GetPosition(_viewer).Y;
        if (_pressed is not null && PlaceOf(_pressed.Key) is { } place) _grip = _from - _glide.TopOf(place);
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_pressed is null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            End();
            return;
        }

        var y = e.GetPosition(_viewer).Y;
        if (Held is null && Math.Abs(y - _from) < StartAfter) return;
        e.Handled = true;
        MoveTo(y);
    }

    private void MoveTo(double y)
    {
        if (Held is null) Start(_pressed!.Key, y);
        if (y < EdgeZone) _viewer.ScrollToVerticalOffset(_viewer.VerticalOffset - EdgeStep);
        if (y > _viewer.ActualHeight - EdgeZone) _viewer.ScrollToVerticalOffset(_viewer.VerticalOffset + EdgeStep);
        _viewer.UpdateLayout();

        if (PlaceOf(Held!) is not { } held) return;
        var middle = y - _grip + held.ActualHeight / 2;
        var under = Section().MinBy(row => Math.Abs(_glide.TopOf(row.Place) + row.Place.ActualHeight / 2 - middle));
        if (under.Item is not null && under.Item.Key != Held) _glide.Run(() => _move(Held!, under.Item.Key), Held);
        Carry(y);
    }

    private void Start(string key, double y)
    {
        Held = key;
        // Taking the mouse from the button also keeps this from counting as a press on it.
        Mouse.Capture(_viewer, CaptureMode.SubTree);
        _viewer.Cursor = Cursors.SizeNS;
        _glide.Run(() =>
        {
            _hold(key);
            _viewer.UpdateLayout();
            // Folding moved everything, so bring the held name back near the pointer.
            if (PlaceOf(key) is { } place) _viewer.ScrollToVerticalOffset(_viewer.VerticalOffset + _glide.TopOf(place) - (y - _grip));
        }, key);
    }

    private void Carry(double y)
    {
        if (Held is null || PlaceOf(Held) is not { } place) return;
        Panel.SetZIndex(place, 1);
        place.RenderTransform = new TranslateTransform(0, y - _grip - _glide.TopOf(place));
    }

    private void End()
    {
        _pressed = null;
        if (Held is not { } key) return;
        Held = null;
        _viewer.Cursor = null;
        if (_viewer.IsMouseCaptured) _viewer.ReleaseMouseCapture();
        if (PlaceOf(key) is { } place) Panel.SetZIndex(place, 0);
        // The held one slides into its place from wherever it was let go.
        _glide.Run(() => _hold(null));
    }

    private FrameworkElement? PlaceOf(string key) => _glide.Rows().FirstOrDefault(row => row.Item.Key == key).Place;

    private IEnumerable<(Item Item, FrameworkElement Place)> Section() => _glide.Rows()
        .Where(row => row.Item is Header { CanDrag: true } header && Rows.SectionOf(header.Key) == Rows.SectionOf(Held!));
}
