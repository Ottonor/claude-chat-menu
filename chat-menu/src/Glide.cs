using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ChatMenu;

/// <summary>Changes the list so that every row slides from where it was, and new rows fade in.</summary>
public sealed class Glide(ScrollViewer viewer, ItemsControl list)
{
    private static readonly Duration Time = TimeSpan.FromMilliseconds(190);
    private static readonly IEasingFunction Ease = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });

    /// <param name="except">The key of a row that someone else moves.</param>
    public void Run(Action change, string? except = null)
    {
        viewer.UpdateLayout();
        var before = Rows().ToDictionary(row => row.Item.Key, row => TopOf(row.Place) + ShiftOf(row.Place));
        change();
        viewer.UpdateLayout();
        var height = viewer.ActualHeight;
        foreach (var (item, place) in Rows())
        {
            if (item.Key == except) continue;
            var top = TopOf(place);
            if (!before.TryGetValue(item.Key, out var from))
            {
                if (top > -place.ActualHeight && top < height) place.BeginAnimation(UIElement.OpacityProperty, Appear());
                continue;
            }

            var shift = from - top;
            // Off screen both before and after: nobody would see it.
            var isSeen = Math.Max(top, from) > -place.ActualHeight && Math.Min(top, from) < height;
            if (Math.Abs(shift) < 0.5 || !isSeen)
            {
                if (place.RenderTransform is TranslateTransform) place.RenderTransform = Transform.Identity;
                continue;
            }

            var slide = new TranslateTransform();
            place.RenderTransform = slide;
            slide.BeginAnimation(TranslateTransform.YProperty, Step(shift, 0));
        }
    }

    public IEnumerable<(Item Item, FrameworkElement Place)> Rows()
    {
        foreach (var item in list.Items.OfType<Item>())
        {
            if (list.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement place) yield return (item, place);
        }
    }

    /// <summary>Where the row belongs in the viewer, whatever slide it is in.</summary>
    public double TopOf(FrameworkElement place) => place.TranslatePoint(new Point(), viewer).Y - ShiftOf(place);

    private static double ShiftOf(FrameworkElement place) => (place.RenderTransform as TranslateTransform)?.Y ?? 0;

    private static DoubleAnimation Step(double from, double to)
    {
        var step = new DoubleAnimation(from, to, Time) { EasingFunction = Ease, FillBehavior = FillBehavior.Stop };
        // WPF stops at 60 by itself, which shows on a fast screen.
        Timeline.SetDesiredFrameRate(step, 165);
        return step;
    }

    // Waits a little, while the rows around make room.
    private static DoubleAnimationUsingKeyFrames Appear()
    {
        var appear = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        appear.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, TimeSpan.Zero));
        appear.KeyFrames.Add(new LinearDoubleKeyFrame(0, TimeSpan.FromMilliseconds(90)));
        appear.KeyFrames.Add(new LinearDoubleKeyFrame(1, TimeSpan.FromMilliseconds(220)));
        return appear;
    }

    private static CubicEase Frozen(CubicEase ease)
    {
        ease.Freeze();
        return ease;
    }
}
