using System.Collections.Generic;
using System.IO;
using System.Linq;
using System;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aether.Services;

namespace Aether.Core;

public sealed class AppSettings
{
    public string ThemeId { get; set; } = "warface"; // warhammer | crimson | warface
    public bool SoundsEnabled { get; set; } = false;
    public bool StartWithWindows { get; set; } = false;
    public bool MinimizeOnGameLaunch { get; set; } = false;
    /// <summary>Pauses nonessential UI timers during a tracked game session without minimizing or hiding Aether.</summary>
    public bool OnlyGameModeEnabled { get; set; } = false;
    public string PerformanceProfile { get; set; } = "normal"; // normal | max | quiet
    /// <summary>Master opt-in for exact-path background application rules during confirmed game sessions.</summary>
    public bool ResourceGovernorEnabled { get; set; } = false;
    /// <summary>Exact executable-path policies. Unknown applications are never changed.</summary>
    public List<BackgroundProcessRuleDto> BackgroundProcessRules { get; set; } = new();
    public double UiScale { get; set; } = 1.0;
    /// <summary>Brightness of the Aether content area, from 45 (dim) to 100 (full).</summary>
    public double UiBrightness { get; set; } = 100.0;
    /// <summary>Optional user-selected VK Play game library root.</summary>
    public string VkPlayGamesDirectory { get; set; } = "";
    /// <summary>Periodic local library discovery is opt-in to avoid unexpected disk activity.</summary>
    public bool AutoScanEnabled { get; set; } = false;
    /// <summary>Allowed values are 15, 30, 60 and 120 minutes.</summary>
    public int AutoScanIntervalMinutes { get; set; } = 30;
    /// <summary>UTC timestamp of the last successfully completed library scan.</summary>
    public DateTime? LastLibraryScanUtc { get; set; }

    public List<LibraryItemDto> Library { get; set; } = new();
    public List<string> Favorites { get; set; } = new();
    /// <summary>Sessions currently being monitored; checkpointed so crash recovery loses at most a short interval.</summary>
    public List<ActiveGameSessionDto> ActiveGameSessions { get; set; } = new();
    /// <summary>Most recent completed game sessions, capped to a bounded history.</summary>
    public List<GameSessionHistoryDto> GameSessionHistory { get; set; } = new();
    /// <summary>Manual display order for library entries.</summary>
    public bool HasInitializedLibraryOrder { get; set; }
}

public sealed class BackgroundProcessRuleDto
{
    /// <summary>Process executable name captured when the user selected the application.</summary>
    public string ProcessName { get; set; } = "";
    /// <summary>Canonical full executable path; this is the matching identity for policy.</summary>
    public string ExecutablePath { get; set; } = "";
    /// <summary>Allowed values: belowNormal or keep. Unknown values normalize to keep.</summary>
    public string Action { get; set; } = "keep";
}

public sealed class ActiveGameSessionDto
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string LibraryItemId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Source { get; set; } = "manual";
    public string InstallDirectory { get; set; } = "";
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastCheckpointUtc { get; set; } = DateTime.UtcNow;
    public long AccumulatedSeconds { get; set; }
}

public sealed class GameSessionHistoryDto
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string LibraryItemId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Source { get; set; } = "manual";
    public DateTime StartedAtUtc { get; set; }
    public DateTime EndedAtUtc { get; set; }
    public long DurationSeconds { get; set; }
    public bool Recovered { get; set; }
}

public sealed class LibraryItemDto
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string Path { get; set; } = "";
    public string? LaunchUri { get; set; }
    /// <summary>When true, LaunchUri is used; when false, Path is started directly.</summary>
    public bool LaunchViaUri { get; set; } = true;
    public string? IconPath { get; set; }
    public string? LaunchArguments { get; set; }
    /// <summary>Stable provider identity used to re-match renamed or manually corrected entries.</summary>
    public string? DiscoveryKey { get; set; }
    /// <summary>True when the user explicitly replaced the discovered executable path.</summary>
    public bool IsPathCustomized { get; set; }
    /// <summary>True when the user explicitly changed the detected launcher/direct launch mode.</summary>
    public bool IsLaunchCustomized { get; set; }
    /// <summary>Legacy-compatible category label; may be a user-defined group.</summary>
    public string Category { get; set; } = "Games";
    /// <summary>Independent launch kind: game or app. Empty means migrate from the legacy Category field.</summary>
    public string ItemType { get; set; } = "";
    public bool IsFavorite { get; set; }
    public bool IsHidden { get; set; }
    public DateTime? LastLaunchedUtc { get; set; }
    public long PlayTimeSeconds { get; set; }
    public string Source { get; set; } = "manual"; // manual | steam | epic | vkplay | battlenet | ubisoft | eaapp | rockstar | shortcut
    public int SortOrder { get; set; }
    public string? ShortDescription { get; set; }
    public string? Developer { get; set; }
    public string? Publisher { get; set; }
    public string? Genres { get; set; }
    /// <summary>Landscape library artwork (Steam header); retained for compatibility with existing settings.</summary>
    public string? ArtworkPath { get; set; }
    /// <summary>Vertical library poster. Optional; older settings files remain valid.</summary>
    public string? PosterPath { get; set; }
    /// <summary>Last attempt to locate a vertical poster; avoids repeatedly requesting missing assets.</summary>
    public DateTime? PosterCheckedUtc { get; set; }
    /// <summary>Last metadata request attempt, including unsuccessful attempts, to avoid repeated network requests.</summary>
    public DateTime? MetadataCheckedUtc { get; set; }
    public DateTime? MetadataUpdatedUtc { get; set; }
    /// <summary>Other store launch methods for the same exact-title game; never discard store access when deduplicating.</summary>
    public List<StoreLaunchOptionDto> AlternateLaunches { get; set; } = new();
}

public sealed class StoreLaunchOptionDto
{
    public string Source { get; set; } = "manual";
    public string DisplayName { get; set; } = "Другой магазин";
    public string Path { get; set; } = "";
    public string? LaunchUri { get; set; }
    public bool LaunchViaUri { get; set; }
    public string? LaunchArguments { get; set; }
    public string? DiscoveryKey { get; set; }
    public bool IsPathCustomized { get; set; }
    public bool IsLaunchCustomized { get; set; }
}

public static class SettingsService
{
    public static string AppDir { get; } = ResolveAppDirectory();

    private static string ResolveAppDirectory()
    {
        // Regression tests run in a disposable directory. The override is deliberately
        // gated by a second opt-in variable so a stray path variable cannot redirect a
        // normal user's settings, plugins, logs, or recovery marker.
        var testMode = Environment.GetEnvironmentVariable("AETHER_TEST_MODE");
        var testDirectory = Environment.GetEnvironmentVariable("AETHER_TEST_DATA_DIRECTORY");
        if (string.Equals(testMode, "1", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(testDirectory))
        {
            return Path.GetFullPath(testDirectory);
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aether");
    }

    private static readonly string PathFile = Path.Combine(AppDir, "settings.json");
    private static readonly string TemporaryFile = PathFile + ".tmp";
    private static readonly string BackupFile = PathFile + ".bak";
    private static readonly string BackupTemporaryFile = BackupFile + ".tmp";
    private const long MaxSettingsFileBytes = 16L * 1024 * 1024;
    private static readonly object SaveGate = new();
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static AppSettings? _cached;

    public static AppSettings Current
    {
        get
        {
            if (_cached is not null) return _cached;
            return Load();
        }
    }

    public static AppSettings Load()
    {
        lock (SaveGate)
        {
            try
            {
                Directory.CreateDirectory(AppDir);
            }
            catch (Exception ex)
            {
                LogService.Error("Settings directory could not be created; defaults will be used", ex);
                _cached = new AppSettings();
                return _cached;
            }

            var hadSettingsArtifacts = File.Exists(PathFile) || File.Exists(TemporaryFile) || File.Exists(BackupFile);

            if (TryReadSettingsFile(PathFile, out var primary, out var primaryError))
            {
                // A crash can happen after the next settings version has been fully flushed
                // and validated, but immediately before the final move. Prefer that complete
                // newer candidate; otherwise keep the current primary file.
                if (File.Exists(TemporaryFile))
                {
                    if (TryReadSettingsFile(TemporaryFile, out var pending, out var pendingError))
                    {
                        if (IsFileNewerThan(TemporaryFile, PathFile))
                        {
                            LogService.Warn("A newer validated temporary settings file was recovered.");
                            return CompleteLoad(pending, source: "temporary", persist: true);
                        }

                        PreserveFile(TemporaryFile, "stale");
                    }
                    else
                    {
                        LogService.Warn("A leftover temporary settings file is invalid: " + pendingError);
                        PreserveFile(TemporaryFile, "corrupt");
                    }
                }

                return CompleteLoad(primary, source: "primary", persist: false);
            }

            if (File.Exists(PathFile))
            {
                LogService.Error("Primary settings file is invalid: " + primaryError);
                PreserveFile(PathFile, "corrupt");
            }

            // A fully written .tmp can be newer than the last backup if the process stopped
            // immediately before the final atomic move. Parse every candidate and choose the
            // newest valid one instead of blindly preferring a stale temporary file.
            var recoveryCandidates = new List<(string Path, string Source, AppSettings Data, DateTime WriteUtc)>();
            foreach (var candidate in new[]
                     {
                         (Path: TemporaryFile, Source: "temporary"),
                         (Path: BackupFile, Source: "backup")
                     })
            {
                if (!File.Exists(candidate.Path)) continue;
                if (TryReadSettingsFile(candidate.Path, out var recovered, out var recoveryError))
                {
                    recoveryCandidates.Add((candidate.Path, candidate.Source, recovered, GetLastWriteTimeUtc(candidate.Path)));
                    continue;
                }

                LogService.Warn($"Settings {candidate.Source} recovery file is invalid: {recoveryError}");
                PreserveFile(candidate.Path, "corrupt");
            }

            var selectedRecovery = recoveryCandidates
                .OrderByDescending(candidate => candidate.WriteUtc)
                .FirstOrDefault();
            if (selectedRecovery.Data is not null)
            {
                LogService.Warn($"Settings restored from {selectedRecovery.Source} recovery file.");
                return CompleteLoad(selectedRecovery.Data, selectedRecovery.Source, persist: true);
            }

            if (hadSettingsArtifacts)
                LogService.Warn("No valid settings file or recovery copy was found; defaults will be used.");
            else
                LogService.Info("No previous settings found; initializing first-run defaults.");
            _cached = new AppSettings();
            return _cached;
        }
    }

    private static AppSettings CompleteLoad(AppSettings loaded, string source, bool persist)
    {
        _cached = Normalize(loaded);
        var recoveredSessions = RecoverInterruptedSessions(_cached);
        if (recoveredSessions)
            LogService.Warn("Recovered interrupted game sessions after an unclean shutdown.");

        if (persist || recoveredSessions)
        {
            // Do not rotate a recovered backup over itself. The backup remains available
            // until a later ordinary save has successfully replaced the primary settings.
            SaveCore(_cached, createBackup: source.Equals("primary", StringComparison.OrdinalIgnoreCase));
        }

        return _cached;
    }

    private static bool IsFileNewerThan(string candidatePath, string referencePath) =>
        GetLastWriteTimeUtc(candidatePath) > GetLastWriteTimeUtc(referencePath);

    private static DateTime GetLastWriteTimeUtc(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            LogService.Warn("Could not read settings recovery timestamp: " + ex.Message);
            return DateTime.MinValue;
        }
    }

    private static bool TryReadSettingsFile(string path, out AppSettings settings, out string error)
    {
        settings = new AppSettings();
        error = "unknown error";
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                error = "file does not exist";
                return false;
            }
            if (info.Length <= 0 || info.Length > MaxSettingsFileBytes)
            {
                error = $"file size is outside the allowed range (0..{MaxSettingsFileBytes} bytes)";
                return false;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var loaded = JsonSerializer.Deserialize<AppSettings>(stream, JsonOpts);
            if (loaded is null)
            {
                error = "JSON root is null";
                return false;
            }

            settings = loaded;
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    public static void Save(AppSettings? settings = null)
    {
        _ = TrySave(settings);
    }

    /// <summary>Persists settings and reports whether the atomic replacement completed.</summary>
    public static bool TrySave(AppSettings? settings = null)
    {
        lock (SaveGate)
            return SaveCore(settings, createBackup: true);
    }

    private static bool SaveCore(AppSettings? settings, bool createBackup)
    {
        string? temporaryPath = null;
        string? backupTemporaryPath = null;
        try
        {
            Directory.CreateDirectory(AppDir);
            var data = Normalize(settings ?? Current);
            var json = JsonSerializer.Serialize(data, JsonOpts);
            var payload = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json);
            if (payload.LongLength > MaxSettingsFileBytes)
                throw new InvalidDataException($"Settings exceed the {MaxSettingsFileBytes}-byte safety limit.");

            temporaryPath = TemporaryFile;
            using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None,
                       bufferSize: 64 * 1024, options: FileOptions.WriteThrough))
            {
                stream.Write(payload, 0, payload.Length);
                stream.Flush(flushToDisk: true);
            }

            if (!TryReadSettingsFile(temporaryPath, out _, out var validationError))
                throw new InvalidDataException("Temporary settings validation failed: " + validationError);

            if (createBackup && File.Exists(PathFile))
            {
                if (TryReadSettingsFile(PathFile, out _, out var oldSettingsError))
                {
                    try
                    {
                        backupTemporaryPath = BackupTemporaryFile;
                        using (var source = new FileStream(PathFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                        using (var destination = new FileStream(backupTemporaryPath, FileMode.Create, FileAccess.Write,
                                   FileShare.None, bufferSize: 64 * 1024, options: FileOptions.WriteThrough))
                        {
                            source.CopyTo(destination);
                            destination.Flush(flushToDisk: true);
                        }
                        File.Move(backupTemporaryPath, BackupFile, overwrite: true);
                        backupTemporaryPath = null;
                    }
                    catch (Exception backupError)
                    {
                        LogService.Warn("Could not refresh the settings backup; primary save will continue: " + backupError.Message);
                        TryDeleteFile(backupTemporaryPath);
                        backupTemporaryPath = null;
                    }
                }
                else
                {
                    LogService.Warn("Existing settings file is invalid; preserving the previous backup: " + oldSettingsError);
                }
            }

            // The temporary file is in the same directory/volume as settings.json. On Windows
            // this replacement avoids exposing a partially written primary settings file.
            File.Move(temporaryPath, PathFile, overwrite: true);
            temporaryPath = null;
            _cached = data;
            return true;
        }
        catch (Exception ex)
        {
            LogService.Error("Settings save failed", ex);
            return false;
        }
        finally
        {
            TryDeleteFile(temporaryPath);
            TryDeleteFile(backupTemporaryPath);
        }
    }

    private static void PreserveFile(string path, string suffix)
    {
        try
        {
            if (!File.Exists(path)) return;
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmssfff");
            var destination = path + "." + suffix + "-" + stamp;
            var attempt = 0;
            while (File.Exists(destination))
                destination = path + "." + suffix + "-" + stamp + "-" + (++attempt);
            File.Move(path, destination, overwrite: false);
            LogService.Warn("Unusable settings artifact was preserved as " + Path.GetFileName(destination));
        }
        catch (Exception ex)
        {
            LogService.Warn("Could not preserve unusable settings artifact: " + ex.Message);
        }
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* best-effort cleanup; the next load validates any leftover temporary file */ }
    }

    public static void TrimGameSessionHistory(AppSettings? settings = null)
    {
        var target = settings ?? Current;
        target.GameSessionHistory ??= new List<GameSessionHistoryDto>();
        target.GameSessionHistory = target.GameSessionHistory
            .Where(x => x is not null)
            .OrderByDescending(x => x.EndedAtUtc)
            .Take(200)
            .ToList();
    }

    private static AppSettings Normalize(AppSettings settings)
    {
        if (settings is null) return new AppSettings();

        if (!string.Equals(settings.ThemeId, "warhammer", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(settings.ThemeId, "crimson", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(settings.ThemeId, "warface", StringComparison.OrdinalIgnoreCase))
            settings.ThemeId = "warface";
        else
            settings.ThemeId = settings.ThemeId.ToLowerInvariant();

        settings.PerformanceProfile = settings.PerformanceProfile?.ToLowerInvariant() switch
        {
            "max" => "max",
            "quiet" => "quiet",
            _ => "normal"
        };

        if (double.IsNaN(settings.UiScale) || double.IsInfinity(settings.UiScale))
            settings.UiScale = 1.0;
        settings.UiScale = Math.Clamp(settings.UiScale, 0.75, 2.0);

        if (!double.IsFinite(settings.UiBrightness)) settings.UiBrightness = 100.0;
        settings.UiBrightness = Math.Clamp(settings.UiBrightness, 45.0, 100.0);
        // Migration: old builds minimized the shell when a game started. This is no longer
        // supported; keep older settings files compatible while making the behavior inert.
        settings.MinimizeOnGameLaunch = false;

        settings.VkPlayGamesDirectory = settings.VkPlayGamesDirectory?.Trim() ?? "";
        settings.AutoScanIntervalMinutes = settings.AutoScanIntervalMinutes switch
        {
            15 or 30 or 60 or 120 => settings.AutoScanIntervalMinutes,
            _ => 30
        };
        if (settings.LastLibraryScanUtc is DateTime lastScan
            && lastScan > DateTime.UtcNow.AddMinutes(5))
            settings.LastLibraryScanUtc = null;
        settings.BackgroundProcessRules ??= new List<BackgroundProcessRuleDto>();
        var normalizedBackgroundRules = new List<BackgroundProcessRuleDto>();
        var backgroundRulePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in settings.BackgroundProcessRules.Where(rule => rule is not null).Take(256))
        {
            if (string.IsNullOrWhiteSpace(rule.ExecutablePath)) continue;
            string executablePath;
            try
            {
                if (!Path.IsPathFullyQualified(rule.ExecutablePath)) continue;
                executablePath = Path.GetFullPath(rule.ExecutablePath.Trim());
            }
            catch { continue; }

            if (!backgroundRulePaths.Add(executablePath)) continue;
            rule.ExecutablePath = executablePath;
            rule.ProcessName = string.IsNullOrWhiteSpace(rule.ProcessName)
                ? Path.GetFileNameWithoutExtension(executablePath)
                : rule.ProcessName.Trim();
            rule.Action = rule.Action?.Trim().ToLowerInvariant() switch
            {
                "belownormal" => "belownormal",
                "keep" => "keep",
                _ => "keep"
            };
            normalizedBackgroundRules.Add(rule);
            if (normalizedBackgroundRules.Count >= 128) break;
        }
        settings.BackgroundProcessRules = normalizedBackgroundRules;

        settings.Library ??= new List<LibraryItemDto>();
        settings.Favorites ??= new List<string>();
        settings.ActiveGameSessions ??= new List<ActiveGameSessionDto>();
        settings.GameSessionHistory ??= new List<GameSessionHistoryDto>();

        var normalizedItems = new List<LibraryItemDto>(settings.Library.Count);
        foreach (var item in settings.Library)
        {
            if (item is null) continue;
            if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N");
            item.Title = item.Title?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(item.Title))
                item.Title = !string.IsNullOrWhiteSpace(item.Path)
                    ? Path.GetFileNameWithoutExtension(item.Path)
                    : "Без названия";
            item.Path ??= "";
            item.IconPath = string.IsNullOrWhiteSpace(item.IconPath) ? null : item.IconPath.Trim();
            item.LaunchArguments = string.IsNullOrWhiteSpace(item.LaunchArguments) ? null : item.LaunchArguments.Trim();
            item.DiscoveryKey = string.IsNullOrWhiteSpace(item.DiscoveryKey) ? null : item.DiscoveryKey.Trim();
            item.Category = string.IsNullOrWhiteSpace(item.Category) ? "Games" : item.Category.Trim();
            item.ItemType = item.ItemType?.Trim().ToLowerInvariant() switch
            {
                "app" => "app",
                "game" => "game",
                _ => string.Equals(item.Category, "Apps", StringComparison.OrdinalIgnoreCase) ? "app" : "game"
            };
            item.Source = string.IsNullOrWhiteSpace(item.Source) ? "manual" : item.Source.Trim();
            item.PlayTimeSeconds = Math.Max(0, item.PlayTimeSeconds);
            if (item.MetadataCheckedUtc is DateTime metadataCheck && metadataCheck > DateTime.UtcNow.AddMinutes(5))
                item.MetadataCheckedUtc = null;
            if (item.MetadataUpdatedUtc is DateTime metadataUpdate && metadataUpdate > DateTime.UtcNow.AddMinutes(5))
                item.MetadataUpdatedUtc = null;
            if (item.PosterCheckedUtc is DateTime posterCheck && posterCheck > DateTime.UtcNow.AddMinutes(5))
                item.PosterCheckedUtc = null;
            normalizedItems.Add(item);
        }

        // Avoid duplicate IDs which would otherwise update or remove the wrong library entry.
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in normalizedItems)
        {
            if (!usedIds.Add(item.Id))
            {
                item.Id = Guid.NewGuid().ToString("N");
                usedIds.Add(item.Id);
            }
        }

        settings.Library = normalizedItems;
        if (!settings.HasInitializedLibraryOrder)
        {
            for (var index = 0; index < settings.Library.Count; index++)
                settings.Library[index].SortOrder = index;
            settings.HasInitializedLibraryOrder = true;
        }
        else if (settings.Library.Count > 0 && settings.Library.All(item => item.SortOrder == 0))
        {
            // Repair files saved by builds that did not persist a sort order.
            for (var index = 0; index < settings.Library.Count; index++)
                settings.Library[index].SortOrder = index;
        }

        foreach (var item in settings.Library)
        {
            item.ShortDescription = CleanOptional(item.ShortDescription, 1200);
            item.Developer = CleanOptional(item.Developer, 160);
            item.Publisher = CleanOptional(item.Publisher, 160);
            item.Genres = CleanOptional(item.Genres, 240);
            item.ArtworkPath = string.IsNullOrWhiteSpace(item.ArtworkPath) ? null : item.ArtworkPath.Trim();
            item.PosterPath = string.IsNullOrWhiteSpace(item.PosterPath) ? null : item.PosterPath.Trim();
            item.AlternateLaunches ??= new List<StoreLaunchOptionDto>();
            item.AlternateLaunches = item.AlternateLaunches
                .Where(option => option is not null && !string.IsNullOrWhiteSpace(option.Source))
                .Select(option =>
                {
                    option.Source = option.Source.Trim();
                    option.DisplayName = string.IsNullOrWhiteSpace(option.DisplayName) ? option.Source : option.DisplayName.Trim();
                    option.Path ??= "";
                    option.LaunchUri = string.IsNullOrWhiteSpace(option.LaunchUri) ? null : option.LaunchUri.Trim();
                    option.LaunchArguments = string.IsNullOrWhiteSpace(option.LaunchArguments) ? null : option.LaunchArguments.Trim();
                    option.DiscoveryKey = string.IsNullOrWhiteSpace(option.DiscoveryKey) ? null : option.DiscoveryKey.Trim();
                    return option;
                })
                .GroupBy(GetAlternateLaunchIdentity, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToList();
        }

        var utcNow = DateTime.UtcNow;
        settings.ActiveGameSessions = settings.ActiveGameSessions
            .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.LibraryItemId))
            .Select(x =>
            {
                x.Id = string.IsNullOrWhiteSpace(x.Id) ? Guid.NewGuid().ToString("N") : x.Id.Trim();
                x.Title = string.IsNullOrWhiteSpace(x.Title) ? "Игра" : x.Title.Trim();
                x.Source = string.IsNullOrWhiteSpace(x.Source) ? "manual" : x.Source.Trim();
                x.InstallDirectory ??= "";
                x.AccumulatedSeconds = Math.Max(0, x.AccumulatedSeconds);
                if (x.StartedAtUtc == default || x.StartedAtUtc > utcNow.AddMinutes(5)) x.StartedAtUtc = utcNow;
                if (x.LastCheckpointUtc == default || x.LastCheckpointUtc > utcNow.AddMinutes(5)) x.LastCheckpointUtc = utcNow;
                if (x.LastCheckpointUtc < x.StartedAtUtc) x.LastCheckpointUtc = x.StartedAtUtc;
                return x;
            })
            .ToList();
        settings.GameSessionHistory = settings.GameSessionHistory
            .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Title))
            .Select(x =>
            {
                x.Id = string.IsNullOrWhiteSpace(x.Id) ? Guid.NewGuid().ToString("N") : x.Id.Trim();
                x.LibraryItemId ??= "";
                x.Title = x.Title.Trim();
                x.Source = string.IsNullOrWhiteSpace(x.Source) ? "manual" : x.Source.Trim();
                x.DurationSeconds = Math.Max(0, x.DurationSeconds);
                if (x.EndedAtUtc == default) x.EndedAtUtc = utcNow;
                if (x.StartedAtUtc == default || x.StartedAtUtc > x.EndedAtUtc) x.StartedAtUtc = x.EndedAtUtc;
                return x;
            })
            .OrderByDescending(x => x.EndedAtUtc)
            .Take(200)
            .ToList();
        settings.Favorites = settings.Favorites
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return settings;
    }

    private static string GetAlternateLaunchIdentity(StoreLaunchOptionDto option)
    {
        if (!string.IsNullOrWhiteSpace(option.DiscoveryKey)) return "id:" + option.DiscoveryKey;
        if (!string.IsNullOrWhiteSpace(option.LaunchUri)) return "uri:" + option.Source + "|" + option.LaunchUri;
        if (!string.IsNullOrWhiteSpace(option.Path)) return "path:" + option.Source + "|" + option.Path.Trim();
        // Unknown launch options have no safe deduplication key; retain rather than collapse them.
        return "unidentified:" + Guid.NewGuid().ToString("N");
    }

    private static string? CleanOptional(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var clean = value.Trim();
        return clean.Length > maxLength ? clean[..maxLength] : clean;
    }

    private static bool RecoverInterruptedSessions(AppSettings settings)
    {
        if (settings.ActiveGameSessions.Count == 0) return false;

        var recoveredAny = false;
        var now = DateTime.UtcNow;
        foreach (var active in settings.ActiveGameSessions.ToList())
        {
            var tailSeconds = Math.Clamp(
                (long)(now - active.LastCheckpointUtc).TotalSeconds,
                0L,
                45L);
            var totalSeconds = Math.Max(0, active.AccumulatedSeconds) + tailSeconds;
            var item = settings.Library.FirstOrDefault(x =>
                string.Equals(x.Id, active.LibraryItemId, StringComparison.OrdinalIgnoreCase));
            if (item is not null && tailSeconds > 0)
                item.PlayTimeSeconds = Math.Max(0, item.PlayTimeSeconds) + tailSeconds;

            settings.GameSessionHistory.Add(new GameSessionHistoryDto
            {
                Id = active.Id,
                LibraryItemId = active.LibraryItemId,
                Title = active.Title,
                Source = active.Source,
                StartedAtUtc = active.StartedAtUtc,
                EndedAtUtc = active.LastCheckpointUtc.AddSeconds(tailSeconds),
                DurationSeconds = totalSeconds,
                Recovered = true
            });
            recoveredAny = true;
        }

        settings.ActiveGameSessions.Clear();
        TrimGameSessionHistory(settings);
        return recoveredAny;
    }

}
