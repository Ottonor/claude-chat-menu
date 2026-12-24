using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace ChatMenu;

/// <summary>The plan and how much of it is used, as the chat-feed plugin writes them down.</summary>
public sealed record Account(string Plan, IReadOnlyList<Account.Limit> Limits, DateTime Read)
{
    /// <param name="Reset">When it starts over, in words; empty when the app didn't say.</param>
    /// <param name="Day">The same in a word, for a short line.</param>
    public sealed record Limit(string Name, double Used, string Reset, string Day);

    private static readonly System.Globalization.CultureInfo Russian = new("ru-RU");
    private static readonly string FilePath = Path.Combine(Store.Folder, "account.json");
    private static (DateTime Time, Account? Value) _last;

    /// <summary>The fullest limit: the one that would stop the work first.</summary>
    public Limit? Fullest => Limits.MaxBy(limit => limit.Used);
    public double Used => Fullest?.Used ?? 0;

    /// <summary>Null until the plugin has written something.</summary>
    public static Account? Load()
    {
        try
        {
            var time = File.GetLastWriteTimeUtc(FilePath);
            if (time == _last.Time) return _last.Value;
            if (!File.Exists(FilePath)) return null;
            using var json = JsonDocument.Parse(File.ReadAllText(FilePath));
            var limits = json.RootElement.GetProperty("windows").EnumerateArray().Select(LimitOf).ToList();
            _last = (time, new Account(json.RootElement.GetProperty("plan").GetString() ?? "", limits, time.ToLocalTime()));
        }
        // It may be half written right now: the last good one stays.
        catch (Exception error) when (error is IOException or JsonException or KeyNotFoundException or InvalidOperationException) { }

        return _last.Value;
    }

    private static Limit LimitOf(JsonElement one)
    {
        var name = one.GetProperty("label").GetString() ?? "";
        name = name.Replace("Weekly", "Неделя").Replace("all models", "все модели").Replace("5-hour", "5 часов");
        var used = one.GetProperty("percentUsed").GetDouble();
        var (said, day) = ("", "");
        if (one.TryGetProperty("resetsAt", out var at) && at.ValueKind == JsonValueKind.String && at.TryGetDateTimeOffset(out var reset))
        {
            var local = reset.LocalDateTime;
            day = local.Date == DateTime.Today ? $"сброс в {local:HH:mm}" : string.Create(Russian, $"сброс в {local:ddd}");
            said = local.Date == DateTime.Today ? $"Обнулится сегодня в {local:HH:mm}" : string.Create(Russian, $"Обнулится {local:d MMMM, ddd, HH:mm}");
        }

        return new Limit(name, used, said, day);
    }

    /// <summary>A part of a circle, clockwise from the top.</summary>
    public static Geometry Arc(double percent, double center, double radius)
    {
        var part = Math.Clamp(percent, 0, 100) / 100;
        if (part >= 0.999) return new EllipseGeometry(new Point(center, center), radius, radius);
        if (part <= 0) return Geometry.Empty;
        var angle = part * 2 * Math.PI;
        var end = new Point(center + radius * Math.Sin(angle), center - radius * Math.Cos(angle));
        var arc = new ArcSegment(end, new Size(radius, radius), 0, part > 0.5, SweepDirection.Clockwise, true);
        return new PathGeometry([new PathFigure(new Point(center, center - radius), [arc], false)]);
    }
}
