using System.Windows.Media.Imaging;

namespace Aether.Integrations.Music;

public sealed class TrackInfo
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public bool IsPlaying { get; init; }
    public string SourceAppId { get; init; } = "";
    public TimeSpan Position { get; init; }
    public TimeSpan Duration { get; init; }
    public BitmapImage? Thumbnail { get; init; }
    public bool? ShuffleActive { get; init; }
    public string? RepeatMode { get; init; }

    public string PositionText => FormatTime(Position);
    public string DurationText => Duration > TimeSpan.Zero ? FormatTime(Duration) : "--:--";
    public double ProgressPercent =>
        Duration.TotalSeconds > 0
            ? Math.Clamp(Position.TotalSeconds / Duration.TotalSeconds * 100.0, 0, 100)
            : 0;

    private static string FormatTime(TimeSpan t)
    {
        if (t.TotalHours >= 1)
            return $"{(int)t.TotalHours}:{t.Minutes:D2}:{t.Seconds:D2}";
        return $"{(int)t.TotalMinutes}:{t.Seconds:D2}";
    }
}

public sealed class HistoryItem
{
    public long Id { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public int PlayCount { get; set; }
    public long TotalSeconds { get; set; }
    public string TotalTime => FormatDuration(TotalSeconds);
    public DateTime LastPlayedUtc { get; set; }
    public string LastPlayedLocal => LastPlayedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
    public bool IsCurrent { get; set; }
    public bool IsFavorite { get; set; }
    public string FavoriteMarker => IsFavorite ? "★" : "";

    public static string FormatDuration(long seconds) => seconds < 60
        ? $"{seconds} сек."
        : seconds < 3600 ? $"{seconds / 60} мин. {seconds % 60} сек."
        : $"{seconds / 3600} ч. {(seconds % 3600) / 60} мин.";
}

public sealed class ArtistStat
{
    public string Artist { get; set; } = "";
    public int PlayCount { get; set; }
    public long TotalSeconds { get; set; }
    public int TrackCount { get; set; }
    public string TotalTime => HistoryItem.FormatDuration(TotalSeconds);
}

public sealed class DayStat
{
    public string Day { get; set; } = "";
    public int TrackCount { get; set; }
    public int PlayCount { get; set; }
    public long TotalSeconds { get; set; }
    public string TotalTime => HistoryItem.FormatDuration(TotalSeconds);
}

public sealed class DailyChartItem
{
    public string DayLabel { get; set; } = "";
    public string DurationLabel { get; set; } = "";
    public double BarHeight { get; set; }
    public long TotalSeconds { get; set; }
    public string Tooltip => $"{DayLabel}: {HistoryItem.FormatDuration(TotalSeconds)}";
}

public sealed class CalendarDay
{
    public DateTime Date { get; set; }
    public string DayNumber { get; set; } = "";
    public long TotalSeconds { get; set; }
    public int PlayCount { get; set; }
    public int TrackCount { get; set; }
    public bool IsCurrentMonth { get; set; }
    public bool IsToday { get; set; }
    public int Level { get; set; }

    public string DurationText => TotalSeconds <= 0 ? "" : TotalSeconds < 3600
        ? $"{Math.Max(1, TotalSeconds / 60)}м"
        : $"{TotalSeconds / 3600}ч";

    public string Tooltip => TotalSeconds <= 0
        ? $"{Date:dd.MM.yyyy}: прослушиваний не зафиксировано"
        : $"{Date:dd.MM.yyyy}\n{HistoryItem.FormatDuration(TotalSeconds)}\nЗапусков: {PlayCount}\nРазных треков: {TrackCount}";

    public System.Windows.Media.Brush CellBrush => Level switch
    {
        1 => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(91, 76, 24)),
        2 => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(139, 109, 17)),
        3 => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(190, 145, 8)),
        4 => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 204, 0)),
        _ => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 36, 48))
    };
}
