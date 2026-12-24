using System.Collections.ObjectModel;
using System.Windows.Controls;

namespace ChatMenu;

/// <summary>One scrolling list of the menu: its rows, wheel, sliding and dragging.</summary>
public sealed class Pane
{
    private readonly ObservableCollection<Item> _items = [];

    /// <param name="hold">The project now held, or null when it is let go.</param>
    /// <param name="move">Puts the first project in the place of the second.</param>
    public Pane(ScrollViewer viewer, ItemsControl list, Action<string?> hold, Action<string, string> move)
    {
        (Viewer, List) = (viewer, list);
        list.ItemsSource = _items;
        Wheel = new SmoothWheel(viewer);
        Glide = new Glide(viewer, list);
        Drag = new ProjectDrag(viewer, Glide, held =>
        {
            Wheel.Stop();
            // Folding must not pull the rest of the menu up under the pointer.
            viewer.MinHeight = held is null ? 0 : viewer.ActualHeight;
            hold(held);
        }, move);
    }

    public ScrollViewer Viewer { get; }
    public ItemsControl List { get; }
    public SmoothWheel Wheel { get; }
    public Glide Glide { get; }
    public ProjectDrag Drag { get; }
    public IReadOnlyList<Item> Items => _items;
    public bool IsBusy => Wheel.IsMoving || Drag.Held is not null;

    /// <summary>Shows the new rows. Those that move slide to their places, and what the person looks at stays put.</summary>
    public void Merge(List<Item> next)
    {
        var known = _items.Select(item => item.Key).ToHashSet();
        var isMoved = !_items.Select(item => item.Key).SequenceEqual(next.Select(item => item.Key));
        // Another tab or a search is another list: there is nothing to slide from.
        var isSameList = next.Count(item => known.Contains(item.Key)) * 2 > Math.Max(next.Count, known.Count);
        if (!isMoved || !isSameList || IsBusy || !Viewer.IsVisible)
        {
            Replace(next);
            return;
        }

        Glide.Run(() =>
        {
            var still = next.Select(item => item.Key).ToHashSet();
            var (anchor, top) = Viewer.VerticalOffset < 1 ? default : Glide.Rows()
                .Select(row => (row.Item.Key, Top: Glide.TopOf(row.Place)))
                .FirstOrDefault(row => row.Top >= 0 && still.Contains(row.Key));
            Replace(next);
            if (anchor is null) return;
            Viewer.UpdateLayout();
            if (Glide.Rows().FirstOrDefault(row => row.Item.Key == anchor).Place is { } place)
            {
                Viewer.ScrollToVerticalOffset(Viewer.VerticalOffset + Glide.TopOf(place) - top);
            }
        });
    }

    /// <summary>Changes only the rows that differ, so a press or an open menu never loses its row.</summary>
    private void Replace(List<Item> next)
    {
        // First what left: otherwise every row under it would be moved up one by one, a tenth of a second in all.
        var stays = next.Select(item => item.Key).ToHashSet();
        for (var at = _items.Count - 1; at >= 0; at--)
        {
            if (!stays.Contains(_items[at].Key)) _items.RemoveAt(at);
        }

        for (var at = 0; at < next.Count; at++)
        {
            if (at < _items.Count && _items[at] == next[at]) continue;

            var from = -1;
            for (var old = at; old < _items.Count && from < 0; old++)
            {
                if (_items[old].Key == next[at].Key) from = old;
            }

            if (from < 0) _items.Insert(at, next[at]);
            else
            {
                if (from != at) _items.Move(from, at);
                if (_items[at] != next[at]) _items[at] = next[at];
            }
        }

        while (_items.Count > next.Count) _items.RemoveAt(_items.Count - 1);
    }

    /// <summary>Glides until the row stands in the middle.</summary>
    public void ScrollTo(string key)
    {
        Viewer.UpdateLayout();
        if (Glide.Rows().FirstOrDefault(row => row.Item.Key == key).Place is not { } place) return;
        Wheel.GlideTo(Viewer.VerticalOffset + Glide.TopOf(place) - (Viewer.ActualHeight - place.ActualHeight) / 2);
    }
}
