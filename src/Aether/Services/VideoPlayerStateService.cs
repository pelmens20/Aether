using System.IO;
using System.Text.Json;
using Aether.Core;

namespace Aether.Services;

public sealed record SavedVideoPage(string Title, string Url, DateTime VisitedUtc);

public sealed class VideoPlayerSnapshot
{
    public string LastUrl { get; set; } = "";
    public string LastTitle { get; set; } = "";
    public List<SavedVideoPage> Queue { get; set; } = new();
    public List<SavedVideoPage> History { get; set; } = new();
    public double Volume { get; set; } = 0.70;
    public double Brightness { get; set; } = 1.00;
    public int CurrentQueueIndex { get; set; } = -1;
}

/// <summary>Persists the last WebView2 page, bounded queue/history and playback levels.</summary>
public static class VideoPlayerStateService
{
    private const int MaxFileBytes = 128 * 1024;
    private const int MaxHistoryItems = 40;
    private const int MaxQueueItems = 30;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static string StatePath => Path.Combine(SettingsService.AppDir, "video-player-state.json");

    public static VideoPlayerSnapshot Load()
    {
        try
        {
            var path = StatePath;
            if (!File.Exists(path)) return new VideoPlayerSnapshot();
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxFileBytes)
                throw new InvalidDataException("Video player state file is outside the permitted size range.");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var snapshot = JsonSerializer.Deserialize<VideoPlayerSnapshot>(stream, JsonOptions) ?? new VideoPlayerSnapshot();
            Normalize(snapshot);
            return snapshot;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            LogService.Warn("Video player state could not be loaded; defaults will be used. " + ex.Message);
            return new VideoPlayerSnapshot();
        }
    }

    public static void Save(VideoPlayerSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var temporary = StatePath + ".tmp";
        try
        {
            Normalize(snapshot);
            Directory.CreateDirectory(SettingsService.AppDir);
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, snapshot, JsonOptions);
                stream.Flush(flushToDisk: true);
            }
            var info = new FileInfo(temporary);
            if (info.Length > MaxFileBytes)
                throw new InvalidDataException("Video player state exceeds the permitted size limit.");
            File.Move(temporary, StatePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            LogService.Warn("Video player state could not be saved. " + ex.Message);
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }
    }

    private static void Normalize(VideoPlayerSnapshot snapshot)
    {
        snapshot.LastUrl = NormalizeUrl(snapshot.LastUrl) ?? "";
        snapshot.LastTitle = CleanTitle(snapshot.LastTitle);
        snapshot.Volume = double.IsFinite(snapshot.Volume) ? Math.Clamp(snapshot.Volume, 0.0, 1.0) : 0.70;
        snapshot.Brightness = double.IsFinite(snapshot.Brightness) ? Math.Clamp(snapshot.Brightness, 0.5, 1.5) : 1.0;
        snapshot.Queue ??= new List<SavedVideoPage>();
        snapshot.History ??= new List<SavedVideoPage>();
        snapshot.Queue = snapshot.Queue
            .Where(item => item is not null)
            .Select(NormalizePage)
            .Where(item => item is not null)
            .Cast<SavedVideoPage>()
            .DistinctBy(item => item.Url, StringComparer.OrdinalIgnoreCase)
            .Take(MaxQueueItems)
            .ToList();
        snapshot.History = snapshot.History
            .Where(item => item is not null)
            .Select(NormalizePage)
            .Where(item => item is not null)
            .Cast<SavedVideoPage>()
            .GroupBy(item => item.Url, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => item.VisitedUtc).First())
            .OrderByDescending(item => item.VisitedUtc)
            .Take(MaxHistoryItems)
            .ToList();
        if (snapshot.CurrentQueueIndex < -1 || snapshot.CurrentQueueIndex >= snapshot.Queue.Count)
            snapshot.CurrentQueueIndex = -1;
    }

    private static SavedVideoPage? NormalizePage(SavedVideoPage? item)
    {
        if (item is null) return null;
        var url = NormalizeUrl(item.Url);
        if (url is null) return null;
        var visited = item.VisitedUtc == default || item.VisitedUtc > DateTime.UtcNow.AddMinutes(5)
            ? DateTime.UtcNow
            : item.VisitedUtc;
        return new SavedVideoPage(CleanTitle(item.Title), url, visited);
    }

    private static string CleanTitle(string? title)
    {
        var value = string.IsNullOrWhiteSpace(title) ? "Без названия" : title.Trim();
        return value.Length > 160 ? value[..160] : value;
    }

    private static string? NormalizeUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2048) return null;
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)) return null;
        if (string.IsNullOrWhiteSpace(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo)) return null;
        if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return null;
        return uri.AbsoluteUri;
    }
}
