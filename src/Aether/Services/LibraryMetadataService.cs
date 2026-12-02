using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Aether.Core;

namespace Aether.Services;

/// <summary>
/// Refreshes library artwork / vertical posters.
/// Priority: local Steam librarycache → optional public CDN (best-effort, rate-limited by PosterCheckedUtc).
/// </summary>
public static class LibraryMetadataService
{
    private static readonly HttpClient Http = CreateClient();
    private const int PosterCooldownDays = 21;

    public sealed class RefreshSummary
    {
        public int Checked { get; set; }
        public int Updated { get; set; }
        public int ArtworkDownloaded { get; set; }
        public int PostersDownloaded { get; set; }
        public int Skipped { get; set; }
        public int Failed { get; set; }
    }

    public static async Task<RefreshSummary> RefreshAsync(
        IList<LibraryItemDto> library,
        CancellationToken cancellationToken = default)
    {
        var summary = new RefreshSummary();
        if (library is null || library.Count == 0) return summary;

        var cacheRoots = DiscoverSteamLibraryCacheRoots();

        foreach (var item in library)
        {
            cancellationToken.ThrowIfCancellationRequested();
            summary.Checked++;

            try
            {
                var changed = false;

                // Artwork (landscape header)
                if (string.IsNullOrWhiteSpace(item.ArtworkPath) || !File.Exists(item.ArtworkPath))
                {
                    var art = FindLocalSteamImage(cacheRoots, item, preferPoster: false);
                    if (art is not null)
                    {
                        item.ArtworkPath = art;
                        summary.ArtworkDownloaded++;
                        changed = true;
                    }
                }

                // Poster (vertical 600x900 style)
                var posterMissing = string.IsNullOrWhiteSpace(item.PosterPath) || !File.Exists(item.PosterPath);
                var cooldownOk = item.PosterCheckedUtc is null
                                 || (DateTime.UtcNow - item.PosterCheckedUtc.Value).TotalDays >= PosterCooldownDays;

                if (posterMissing && cooldownOk)
                {
                    var poster = FindLocalSteamImage(cacheRoots, item, preferPoster: true);
                    if (poster is not null)
                    {
                        item.PosterPath = poster;
                        summary.PostersDownloaded++;
                        changed = true;
                    }
                    else
                    {
                        // Best-effort remote only when we have a Steam discovery key that looks like an app id.
                        var appId = TryExtractSteamAppId(item);
                        if (appId is not null)
                        {
                            var downloaded = await TryDownloadSteamPosterAsync(item, appId, cancellationToken)
                                .ConfigureAwait(false);
                            if (downloaded)
                            {
                                summary.PostersDownloaded++;
                                changed = true;
                            }
                        }
                    }

                    item.PosterCheckedUtc = DateTime.UtcNow;
                }
                else if (!posterMissing)
                {
                    summary.Skipped++;
                }

                if (changed) summary.Updated++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                summary.Failed++;
                LogService.Warn($"Metadata refresh failed for '{item.Title}': {ex.Message}");
            }
        }

        return summary;
    }

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Aether/1.0 (+local library metadata)");
        return c;
    }

    private static List<string> DiscoverSteamLibraryCacheRoots()
    {
        var roots = new List<string>();
        try
        {
            var steamPath = FindSteamInstallPath();
            if (steamPath is null) return roots;

            // Default library
            var defaultCache = Path.Combine(steamPath, "appcache", "librarycache");
            if (Directory.Exists(defaultCache)) roots.Add(defaultCache);

            // Additional libraries from libraryfolders.vdf are left to SteamScanner;
            // for metadata we also probe common Program Files locations.
            foreach (var drive in Environment.GetLogicalDrives())
            {
                try
                {
                    var candidate = Path.Combine(drive, "SteamLibrary", "steamapps", "librarycache");
                    if (Directory.Exists(candidate)) roots.Add(candidate);
                    candidate = Path.Combine(drive, "Program Files (x86)", "Steam", "appcache", "librarycache");
                    if (Directory.Exists(candidate) && !roots.Contains(candidate)) roots.Add(candidate);
                }
                catch { /* ignore inaccessible drives */ }
            }
        }
        catch (Exception ex)
        {
            LogService.Warn("Steam librarycache discovery: " + ex.Message);
        }

        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? FindSteamInstallPath()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")
                            ?? Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            var path = key?.GetValue("SteamPath") as string ?? key?.GetValue("InstallPath") as string;
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                return path.Replace('/', Path.DirectorySeparatorChar);
        }
        catch { }
        return null;
    }

    private static string? FindLocalSteamImage(List<string> cacheRoots, LibraryItemDto item, bool preferPoster)
    {
        var appId = TryExtractSteamAppId(item);
        if (appId is null) return null;

        // Common Steam librarycache naming: <appid>_library_600x900.jpg, <appid>_header.jpg, etc.
        string[] patterns = preferPoster
            ? new[] { $"{appId}_library_600x900.jpg", $"{appId}_library_600x900.png", $"{appId}_library_hero.jpg" }
            : new[] { $"{appId}_header.jpg", $"{appId}_header.png", $"{appId}_library_hero.jpg", $"{appId}_library_600x900.jpg" };

        foreach (var root in cacheRoots)
        {
            foreach (var pattern in patterns)
            {
                var direct = Path.Combine(root, pattern);
                if (File.Exists(direct)) return direct;

                // Hashed subfolders sometimes used by newer Steam builds
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(root))
                    {
                        var candidate = Path.Combine(sub, pattern);
                        if (File.Exists(candidate)) return candidate;
                    }
                }
                catch { }
            }
        }

        return null;
    }

    private static string? TryExtractSteamAppId(LibraryItemDto item)
    {
        if (!string.Equals(item.Source, "steam", StringComparison.OrdinalIgnoreCase)
            && (item.DiscoveryKey is null || !item.DiscoveryKey.Contains("steam", StringComparison.OrdinalIgnoreCase)))
        {
            // Still try DiscoveryKey if it is purely numeric
        }

        if (!string.IsNullOrWhiteSpace(item.DiscoveryKey))
        {
            var digits = new string(item.DiscoveryKey.Where(char.IsDigit).ToArray());
            if (digits.Length is >= 1 and <= 10 && long.TryParse(digits, out _))
                return digits;
        }

        // steam://rungameid/12345 style
        if (!string.IsNullOrWhiteSpace(item.LaunchUri))
        {
            var uri = item.LaunchUri;
            var idx = uri.LastIndexOf('/');
            if (idx >= 0 && idx < uri.Length - 1)
            {
                var tail = uri[(idx + 1)..];
                if (long.TryParse(tail, out _)) return tail;
            }
        }

        return null;
    }

    private static async Task<bool> TryDownloadSteamPosterAsync(
        LibraryItemDto item, string appId, CancellationToken ct)
    {
        // Public CDN used by Steam community; we only accept image/* and basic size/signature checks.
        var url = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_600x900.jpg";
        try
        {
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;

            var media = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!media.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return false;

            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length < 128 || bytes.Length > 8 * 1024 * 1024) return false;
            if (!IsJpegOrPng(bytes)) return false;

            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Aether", "Artwork");
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, $"steam_{appId}_poster.jpg");
            await File.WriteAllBytesAsync(target, bytes, ct).ConfigureAwait(false);
            item.PosterPath = target;
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            LogService.Warn($"CDN poster download failed for app {appId}: {ex.Message}");
            return false;
        }
    }

    private static bool IsJpegOrPng(byte[] data)
    {
        if (data.Length < 8) return false;
        // JPEG
        if (data[0] == 0xFF && data[1] == 0xD8) return true;
        // PNG
        if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47) return true;
        return false;
    }
}
