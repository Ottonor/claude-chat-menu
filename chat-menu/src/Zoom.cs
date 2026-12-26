using System.IO;
using System.Text.Json;

namespace ChatMenu;

/// <summary>
/// How large Claude shows its page: the person changes it with Ctrl and the wheel, and the menu goes along.
/// Claude writes the exact number to its settings, but only some ten seconds later. Its window buttons
/// grow with the page at once, so until then their height tells.
/// </summary>
public sealed class Zoom
{
    /// <summary>The sizes in the menu were measured from a Claude shown at this zoom.</summary>
    private const double Drawn = 1.2;
    // Each step of the wheel changes more than this; rounding to whole pixels, less.
    private const double Least = 0.04;

    private static readonly string Settings = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "Preferences");

    // A window just opened may not have its buttons at their full height yet.
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(5);
    // By this time after a change Claude has surely written the number down.
    private static readonly TimeSpan Late = TimeSpan.FromSeconds(20);

    private DateTime _time, _changed;
    private double _written, _zoom = Drawn, _height, _heightAtOne;
    private bool _isKnown;
    private IntPtr _claude;

    /// <summary>How many times larger than drawn the menu should be. Reads a file, so it belongs off the window's thread.</summary>
    /// <param name="claude">Its window.</param>
    /// <param name="height">How tall Claude's window buttons are now; 0 if that can't be told.</param>
    public double Next(IntPtr claude, double height, DateTime now)
    {
        // Claude was opened anew: what was known of the last window's buttons may not hold.
        if (claude != _claude) (_claude, _height, _isKnown) = (claude, 0, false);
        var isNew = false;
        if (ReadWritten() is { } written && written != _written) (_written, isNew) = (written, true);
        if (height > 0 && Math.Abs(height / _height - 1) > Least)
        {
            (_height, _changed) = (height, now);
            // How tall the buttons are at the usual size is known only once they have stood still for a while.
            if (_isKnown) _zoom = _height / _heightAtOne;
        }

        // The written number is exact, so it wins unless the page has changed since, or may have.
        if (_written > 0 && (!_isKnown || now - _changed > (isNew ? Settled : Late) || Math.Abs(_zoom / _written - 1) < Least))
        {
            _zoom = _written;
            if (_height > 0 && now - _changed > Settled) (_heightAtOne, _isKnown) = (_height / _written, true);
        }

        return Math.Clamp(_zoom, 0.5, 3) / Drawn;
    }

    /// <summary>The zoom in Claude's settings; null when they haven't changed or can't be read now.</summary>
    private double? ReadWritten()
    {
        try
        {
            var time = File.GetLastWriteTimeUtc(Settings);
            if (time == _time) return null;
            using var stream = new FileStream(Settings, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var json = JsonDocument.Parse(stream);
            var zoom = ZoomIn(json.RootElement);
            _time = time;
            return zoom;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <remarks>Kept in steps, each 1.2 times larger than the last. A page at its usual size isn't listed.</remarks>
    private static double ZoomIn(JsonElement settings)
    {
        if (Child(settings, "partition") is { } partition && Child(partition, "per_host_zoom_levels") is { } groups)
        {
            foreach (var group in groups.EnumerateObject())
            {
                if (Child(group.Value, "claude.ai") is not { } level) continue;
                if (level.ValueKind == JsonValueKind.Object) level = Child(level, "zoom_level") ?? default;
                if (level.ValueKind == JsonValueKind.Number) return Math.Pow(1.2, level.GetDouble());
            }
        }

        return 1;

        static JsonElement? Child(JsonElement one, string name) =>
            one.ValueKind == JsonValueKind.Object && one.TryGetProperty(name, out var value) ? value : null;
    }
}
