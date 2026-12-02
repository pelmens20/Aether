using System.Threading;
using System.Threading.Tasks;
using System.IO;
using Aether.Core;
using Aether.Services;

namespace Aether.Launcher;

public enum StoreScanStatus
{
    Completed,
    Failed,
    Canceled
}

public sealed class StoreScanDiagnostic
{
    public StoreScanStatus Status { get; init; }
    public string? ErrorMessage { get; init; }
    public int RejectedCount { get; init; }
    public long DurationMilliseconds { get; init; }
}

/// <summary>Injectable store scanner registration used by <see cref="GameLibraryScanner.ScanSources"/>.</summary>
public sealed class StoreScanRegistration
{
    public StoreScanRegistration(
        string displayName,
        string sourceKey,
        Func<CancellationToken, List<LibraryItemDto>> scan)
    {
        DisplayName = displayName;
        SourceKey = sourceKey;
        Scan = scan;
    }

    public string DisplayName { get; }
    public string SourceKey { get; }
    public Func<CancellationToken, List<LibraryItemDto>> Scan { get; }
}

public sealed class GameLibraryScanResult
{
    public List<LibraryItemDto> Items { get; } = new();
    public Dictionary<string, int> DetectedBySource { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, StoreScanDiagnostic> DiagnosticsBySource { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Warnings { get; } = new();
}

public sealed record LibraryImportSummary(int Detected, int Added, int Updated, int Skipped);

/// <summary>Runs each installed-store scanner independently so one broken integration cannot stop another.</summary>
public static class GameLibraryScanner
{
    /// <summary>
    /// Runs an explicit list of store scanners independently.
    /// Used by regression tests to inject fixtures and verify isolation / diagnostics.
    /// </summary>
    public static GameLibraryScanResult ScanSources(
        IEnumerable<StoreScanRegistration> registrations,
        CancellationToken cancellationToken = default)
    {
        var result = new GameLibraryScanResult();
        cancellationToken.ThrowIfCancellationRequested();

        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var registration in registrations ?? Array.Empty<StoreScanRegistration>())
        {
            cancellationToken.ThrowIfCancellationRequested();

            var sourceKey = registration.SourceKey?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(sourceKey)
                || sourceKey.Contains('/')
                || sourceKey.Contains('\\')
                || sourceKey.Contains(' '))
            {
                result.Warnings.Add("invalid or empty store source key: " + (registration.DisplayName ?? sourceKey));
                continue;
            }

            if (!seenKeys.Add(sourceKey))
            {
                result.Warnings.Add("duplicate store source key: " + sourceKey);
                continue;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var items = registration.Scan(cancellationToken) ?? new List<LibraryItemDto>();
                var accepted = new List<LibraryItemDto>();
                var rejected = 0;
                foreach (var item in items)
                {
                    if (item is null)
                    {
                        rejected++;
                        continue;
                    }
                    // Reject items whose Source does not match the registration key.
                    if (!string.IsNullOrWhiteSpace(item.Source)
                        && !string.Equals(item.Source, sourceKey, StringComparison.OrdinalIgnoreCase))
                    {
                        rejected++;
                        continue;
                    }
                    // Normalize source tag for accepted items.
                    item.Source = sourceKey;
                    accepted.Add(item);
                }

                sw.Stop();
                result.DetectedBySource[sourceKey] = accepted.Count;
                result.Items.AddRange(accepted);
                result.DiagnosticsBySource[sourceKey] = new StoreScanDiagnostic
                {
                    Status = StoreScanStatus.Completed,
                    RejectedCount = rejected,
                    DurationMilliseconds = sw.ElapsedMilliseconds
                };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                sw.Stop();
                result.DetectedBySource[sourceKey] = 0;
                result.DiagnosticsBySource[sourceKey] = new StoreScanDiagnostic
                {
                    Status = StoreScanStatus.Canceled,
                    DurationMilliseconds = sw.ElapsedMilliseconds
                };
                throw;
            }
            catch (Exception ex)
            {
                sw.Stop();
                result.DetectedBySource[sourceKey] = 0;
                result.DiagnosticsBySource[sourceKey] = new StoreScanDiagnostic
                {
                    Status = StoreScanStatus.Failed,
                    ErrorMessage = ex.Message,
                    DurationMilliseconds = sw.ElapsedMilliseconds
                };
                result.Warnings.Add((registration.DisplayName ?? sourceKey) + ": " + ex.Message);
                // Continue with the next store scanner.
            }
        }

        return result;
    }

    public static GameLibraryScanResult ScanAll(
        string? vkPlayGamesDirectory,
        CancellationToken cancellationToken = default)
    {
        var result = new GameLibraryScanResult();
        cancellationToken.ThrowIfCancellationRequested();
        Run("Steam", "steam", SteamScanner.Scan);
        cancellationToken.ThrowIfCancellationRequested();
        Run("Epic Games", "epic", EpicScanner.Scan);
        cancellationToken.ThrowIfCancellationRequested();
        Run("VK Play", "vkplay", token => VkPlayScanner.Scan(vkPlayGamesDirectory, token));
        cancellationToken.ThrowIfCancellationRequested();
        Run("Battle.net", "battlenet", AdditionalStoreScanner.ScanBattleNet);
        cancellationToken.ThrowIfCancellationRequested();
        Run("Ubisoft Connect", "ubisoft", AdditionalStoreScanner.ScanUbisoftConnect);
        cancellationToken.ThrowIfCancellationRequested();
        Run("EA app", "eaapp", AdditionalStoreScanner.ScanEaApp);
        cancellationToken.ThrowIfCancellationRequested();
        Run("Rockstar Games Launcher", "rockstar", AdditionalStoreScanner.ScanRockstar);
        cancellationToken.ThrowIfCancellationRequested();
        LogService.Info($"Combined game scan detected {result.Items.Count} items");
        return result;

        void Run(string displayName, string source, Func<CancellationToken, List<LibraryItemDto>> scan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var items = scan(cancellationToken);
                result.DetectedBySource[source] = items.Count;
                result.Items.AddRange(items);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.DetectedBySource[source] = 0;
                result.Warnings.Add(displayName + ": " + ex.Message);
                LogService.Error(displayName + " scan failed; other scanners will continue", ex);
            }
        }
    }

    /// <summary>
    /// Async scan entry point. All adapters remain independently isolated; EA's installer XML
    /// is read asynchronously so cancellation reaches the guarded source stream.
    /// </summary>
    public static async Task<GameLibraryScanResult> ScanAllAsync(
        string? vkPlayGamesDirectory,
        CancellationToken cancellationToken = default)
    {
        var result = new GameLibraryScanResult();
        cancellationToken.ThrowIfCancellationRequested();
        Run("Steam", "steam", SteamScanner.Scan);
        cancellationToken.ThrowIfCancellationRequested();
        Run("Epic Games", "epic", EpicScanner.Scan);
        cancellationToken.ThrowIfCancellationRequested();
        Run("VK Play", "vkplay", token => VkPlayScanner.Scan(vkPlayGamesDirectory, token));
        cancellationToken.ThrowIfCancellationRequested();
        Run("Battle.net", "battlenet", AdditionalStoreScanner.ScanBattleNet);
        cancellationToken.ThrowIfCancellationRequested();
        Run("Ubisoft Connect", "ubisoft", AdditionalStoreScanner.ScanUbisoftConnect);
        cancellationToken.ThrowIfCancellationRequested();
        await RunAsync("EA app", "eaapp", AdditionalStoreScanner.ScanEaAppAsync).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        Run("Rockstar Games Launcher", "rockstar", AdditionalStoreScanner.ScanRockstar);
        cancellationToken.ThrowIfCancellationRequested();
        LogService.Info($"Combined async game scan detected {result.Items.Count} items");
        return result;

        void Run(string displayName, string source, Func<CancellationToken, List<LibraryItemDto>> scan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var items = scan(cancellationToken);
                result.DetectedBySource[source] = items.Count;
                result.Items.AddRange(items);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.DetectedBySource[source] = 0;
                result.Warnings.Add(displayName + ": " + ex.Message);
                LogService.Error(displayName + " scan failed; other scanners will continue", ex);
            }
        }

        async Task RunAsync(
            string displayName,
            string source,
            Func<CancellationToken, Task<List<LibraryItemDto>>> scan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var items = await scan(cancellationToken).ConfigureAwait(false);
                result.DetectedBySource[source] = items.Count;
                result.Items.AddRange(items);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.DetectedBySource[source] = 0;
                result.Warnings.Add(displayName + ": " + ex.Message);
                LogService.Error(displayName + " scan failed; other scanners will continue", ex);
            }
        }
    }

    /// <summary>
    /// Imports discovered entries without overwriting user-owned metadata such as favorites and play time.
    /// Existing entries from an earlier version are repaired when the provider and title match.
    /// </summary>
    public static LibraryImportSummary ImportInto(List<LibraryItemDto> library, IEnumerable<LibraryItemDto> discovered)
    {
        var detected = 0;
        var added = 0;
        var updated = 0;
        var skipped = 0;
        long nextSortOrder = GetNextSortOrder(library);

        foreach (var incoming in discovered)
        {
            if (incoming is null)
            {
                skipped++;
                continue;
            }

            detected++;
            var existing = FindExisting(library, incoming, out var ambiguousIdentity);
            if (ambiguousIdentity)
            {
                // A duplicated provider key/URI/path or a legacy title collision must never
                // cause an arbitrary existing game to be overwritten.
                skipped++;
                LogService.Warn($"Skipped ambiguous library import for '{incoming.Title}' from '{incoming.Source}'.");
                continue;
            }

            var isCrossStoreMatch = false;
            if (existing is null)
            {
                existing = FindCrossStoreEquivalent(library, incoming);
                isCrossStoreMatch = existing is not null;
            }

            if (existing is null)
            {
                if (nextSortOrder > int.MaxValue)
                    nextSortOrder = CompactSortOrder(library);
                incoming.SortOrder = checked((int)nextSortOrder++);
                incoming.AlternateLaunches ??= new List<StoreLaunchOptionDto>();
                library.Add(incoming);
                added++;
                continue;
            }

            // A manually managed record always remains user-owned. Do not silently attach an unrelated store entry.
            if (string.Equals(existing.Source, "manual", StringComparison.OrdinalIgnoreCase))
            {
                skipped++;
                continue;
            }

            if (isCrossStoreMatch || !string.Equals(existing.Source, incoming.Source, StringComparison.OrdinalIgnoreCase))
            {
                var alternateChanged = UpsertAlternateLaunch(existing, incoming);
                if (alternateChanged) updated++;
                else skipped++;
                continue;
            }

            var changed = false;
            if (!existing.IsPathCustomized
                && !string.Equals(existing.Path ?? "", incoming.Path ?? "", StringComparison.OrdinalIgnoreCase))
            {
                existing.Path = incoming.Path ?? string.Empty;
                changed = true;
            }

            if (!existing.IsLaunchCustomized
                && !string.Equals(existing.LaunchUri ?? "", incoming.LaunchUri ?? "", StringComparison.Ordinal))
            {
                existing.LaunchUri = incoming.LaunchUri;
                changed = true;
            }

            if (!existing.IsLaunchCustomized && existing.LaunchViaUri != incoming.LaunchViaUri)
            {
                existing.LaunchViaUri = incoming.LaunchViaUri;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(incoming.DiscoveryKey)
                && !string.Equals(existing.DiscoveryKey, incoming.DiscoveryKey, StringComparison.OrdinalIgnoreCase))
            {
                existing.DiscoveryKey = incoming.DiscoveryKey;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(incoming.LaunchArguments)
                && !string.Equals(existing.LaunchArguments, incoming.LaunchArguments, StringComparison.Ordinal))
            {
                existing.LaunchArguments = incoming.LaunchArguments;
                changed = true;
            }
            if (string.IsNullOrWhiteSpace(existing.Title) && !string.IsNullOrWhiteSpace(incoming.Title))
            {
                existing.Title = incoming.Title;
                changed = true;
            }

            // Refresh store metadata only when the user's record does not already contain it.
            if (string.IsNullOrWhiteSpace(existing.IconPath) && !string.IsNullOrWhiteSpace(incoming.IconPath))
            {
                existing.IconPath = incoming.IconPath;
                changed = true;
            }
            if ((string.IsNullOrWhiteSpace(existing.ArtworkPath) || !File.Exists(existing.ArtworkPath))
                && !string.IsNullOrWhiteSpace(incoming.ArtworkPath) && File.Exists(incoming.ArtworkPath))
            {
                existing.ArtworkPath = incoming.ArtworkPath;
                changed = true;
            }
            if ((string.IsNullOrWhiteSpace(existing.PosterPath) || !File.Exists(existing.PosterPath))
                && !string.IsNullOrWhiteSpace(incoming.PosterPath) && File.Exists(incoming.PosterPath))
            {
                existing.PosterPath = incoming.PosterPath;
                changed = true;
            }
            if (incoming.PosterCheckedUtc is DateTime posterCheck
                && (existing.PosterCheckedUtc is null || posterCheck > existing.PosterCheckedUtc.Value))
            {
                existing.PosterCheckedUtc = posterCheck;
                changed = true;
            }
            if (incoming.MetadataCheckedUtc is DateTime metadataCheck
                && (existing.MetadataCheckedUtc is null || metadataCheck > existing.MetadataCheckedUtc.Value))
            {
                existing.MetadataCheckedUtc = metadataCheck;
                changed = true;
            }
            if (incoming.MetadataUpdatedUtc is DateTime metadataUpdate
                && (existing.MetadataUpdatedUtc is null || metadataUpdate > existing.MetadataUpdatedUtc.Value))
            {
                existing.MetadataUpdatedUtc = metadataUpdate;
                changed = true;
            }
            if (string.IsNullOrWhiteSpace(existing.ShortDescription) && !string.IsNullOrWhiteSpace(incoming.ShortDescription))
            {
                existing.ShortDescription = incoming.ShortDescription;
                changed = true;
            }
            if (string.IsNullOrWhiteSpace(existing.Developer) && !string.IsNullOrWhiteSpace(incoming.Developer))
            {
                existing.Developer = incoming.Developer;
                changed = true;
            }
            if (string.IsNullOrWhiteSpace(existing.Publisher) && !string.IsNullOrWhiteSpace(incoming.Publisher))
            {
                existing.Publisher = incoming.Publisher;
                changed = true;
            }
            if (string.IsNullOrWhiteSpace(existing.Genres) && !string.IsNullOrWhiteSpace(incoming.Genres))
            {
                existing.Genres = incoming.Genres;
                changed = true;
            }
            if (changed) updated++;
            else skipped++;
        }

        return new LibraryImportSummary(detected, added, updated, skipped);
    }

    private static bool UpsertAlternateLaunch(LibraryItemDto primary, LibraryItemDto incoming)
    {
        primary.AlternateLaunches ??= new List<StoreLaunchOptionDto>();
        var existing = primary.AlternateLaunches.FirstOrDefault(option => SameLaunchOptionIdentity(option, incoming));

        if (existing is null)
        {
            primary.AlternateLaunches.Add(ToStoreLaunchOption(incoming));
            return true;
        }

        var changed = false;
        if (!existing.IsPathCustomized && !string.Equals(existing.Path, incoming.Path, StringComparison.OrdinalIgnoreCase)) { existing.Path = incoming.Path; changed = true; }
        if (!existing.IsLaunchCustomized && !string.Equals(existing.LaunchUri ?? "", incoming.LaunchUri ?? "", StringComparison.Ordinal)) { existing.LaunchUri = incoming.LaunchUri; changed = true; }
        if (!existing.IsLaunchCustomized && existing.LaunchViaUri != incoming.LaunchViaUri) { existing.LaunchViaUri = incoming.LaunchViaUri; changed = true; }
        if (!existing.IsLaunchCustomized && !string.Equals(existing.LaunchArguments ?? "", incoming.LaunchArguments ?? "", StringComparison.Ordinal)) { existing.LaunchArguments = incoming.LaunchArguments; changed = true; }
        if (!string.Equals(existing.DiscoveryKey ?? "", incoming.DiscoveryKey ?? "", StringComparison.OrdinalIgnoreCase)) { existing.DiscoveryKey = incoming.DiscoveryKey; changed = true; }
        return changed;
    }

    private static bool SameLaunchOptionIdentity(StoreLaunchOptionDto existing, LibraryItemDto incoming)
    {
        if (!string.IsNullOrWhiteSpace(existing.DiscoveryKey)
            && !string.IsNullOrWhiteSpace(incoming.DiscoveryKey)
            && string.Equals(existing.DiscoveryKey, incoming.DiscoveryKey, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.Equals(existing.Source, incoming.Source, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrWhiteSpace(existing.LaunchUri) && !string.IsNullOrWhiteSpace(incoming.LaunchUri)
            && string.Equals(existing.LaunchUri, incoming.LaunchUri, StringComparison.OrdinalIgnoreCase))
            return true;

        return !string.IsNullOrWhiteSpace(existing.Path) && !string.IsNullOrWhiteSpace(incoming.Path)
            && string.Equals(NormalizePath(existing.Path), NormalizePath(incoming.Path), StringComparison.OrdinalIgnoreCase);
    }

    private static bool SameLaunchOptionIdentity(StoreLaunchOptionDto left, StoreLaunchOptionDto right)
    {
        if (!string.IsNullOrWhiteSpace(left.DiscoveryKey)
            && !string.IsNullOrWhiteSpace(right.DiscoveryKey)
            && string.Equals(left.DiscoveryKey, right.DiscoveryKey, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.Equals(left.Source, right.Source, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrWhiteSpace(left.LaunchUri) && !string.IsNullOrWhiteSpace(right.LaunchUri)
            && string.Equals(left.LaunchUri, right.LaunchUri, StringComparison.OrdinalIgnoreCase))
            return true;

        return !string.IsNullOrWhiteSpace(left.Path) && !string.IsNullOrWhiteSpace(right.Path)
            && string.Equals(NormalizePath(left.Path), NormalizePath(right.Path), StringComparison.OrdinalIgnoreCase);
    }

    private static StoreLaunchOptionDto ToStoreLaunchOption(LibraryItemDto item) => new()
    {
        Source = item.Source,
        DisplayName = GetStoreDisplayName(item.Source),
        Path = item.Path,
        LaunchUri = item.LaunchUri,
        LaunchViaUri = item.LaunchViaUri,
        LaunchArguments = item.LaunchArguments,
        DiscoveryKey = item.DiscoveryKey,
        IsPathCustomized = item.IsPathCustomized,
        IsLaunchCustomized = item.IsLaunchCustomized
    };

    private static string GetStoreDisplayName(string source) => source.ToLowerInvariant() switch
    {
        "steam" => "Steam",
        "epic" => "Epic Games",
        "vkplay" => "VK Play",
        "battlenet" => "Battle.net",
        "ubisoft" => "Ubisoft Connect",
        "eaapp" => "EA app",
        "rockstar" => "Rockstar Games",
        _ => source
    };

    private static LibraryItemDto? FindCrossStoreEquivalent(List<LibraryItemDto> library, LibraryItemDto incoming)
    {
        if (!string.Equals(incoming.ItemType, "game", StringComparison.OrdinalIgnoreCase)
            || string.Equals(incoming.Source, "manual", StringComparison.OrdinalIgnoreCase))
            return null;

        var key = NormalizeGameTitle(incoming.Title);
        if (key.Length < 4) return null;
        var matches = library.Where(item =>
                !string.Equals(item.Source, "manual", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(item.Source, incoming.Source, StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.ItemType, "game", StringComparison.OrdinalIgnoreCase)
                && string.Equals(NormalizeGameTitle(item.Title), key, StringComparison.Ordinal)
                && CanSafelyMergeCrossStoreGroup(new[] { item, incoming }))
            .ToList();
        // If multiple candidates exist, title alone is not enough to decide which store entry is equivalent.
        return matches.Count == 1 ? matches[0] : null;
    }

    private static string NormalizeGameTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        var normalized = title.Normalize(System.Text.NormalizationForm.FormKC).ToLowerInvariant();
        var builder = new System.Text.StringBuilder(normalized.Length);
        foreach (var character in normalized)
            if (char.IsLetterOrDigit(character)) builder.Append(character);
        return builder.ToString();
    }

    public static Dictionary<string, string> MergeExistingCrossStoreDuplicates(AppSettings settings)
    {
        var library = settings.Library;
        var remappedIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var groups = library
            .Where(item => !string.Equals(item.Source, "manual", StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.ItemType, "game", StringComparison.OrdinalIgnoreCase))
            .Select(item => new { Item = item, Key = NormalizeGameTitle(item.Title) })
            .Where(entry => entry.Key.Length >= 4)
            .GroupBy(entry => entry.Key, StringComparer.Ordinal)
            .Where(group => group.Select(entry => entry.Item.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1
                && group.GroupBy(entry => entry.Item.Source, StringComparer.OrdinalIgnoreCase).All(sourceGroup => sourceGroup.Count() == 1)
                && CanSafelyMergeCrossStoreGroup(group.Select(entry => entry.Item)))
            .ToList();

        foreach (var group in groups)
        {
            var entries = group.Select(entry => entry.Item).OrderBy(item => item.SortOrder).ToList();
            if (entries.Count < 2) continue;
            var primary = entries[0];
            primary.AlternateLaunches ??= new List<StoreLaunchOptionDto>();

            foreach (var duplicate in entries.Skip(1))
            {
                UpsertAlternateLaunch(primary, duplicate);
                foreach (var alternate in duplicate.AlternateLaunches ?? new List<StoreLaunchOptionDto>())
                {
                    if (!primary.AlternateLaunches.Any(option => SameLaunchOptionIdentity(option, alternate)))
                        primary.AlternateLaunches.Add(alternate);
                }

                primary.IsFavorite |= duplicate.IsFavorite;
                primary.IsHidden &= duplicate.IsHidden;
                primary.PlayTimeSeconds = Math.Max(0, primary.PlayTimeSeconds) + Math.Max(0, duplicate.PlayTimeSeconds);
                if (duplicate.LastLaunchedUtc is DateTime duplicateLaunch
                    && (primary.LastLaunchedUtc is null || duplicateLaunch > primary.LastLaunchedUtc.Value))
                    primary.LastLaunchedUtc = duplicateLaunch;
                if ((string.Equals(primary.Category, "Games", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(primary.Category, "Apps", StringComparison.OrdinalIgnoreCase))
                    && !string.Equals(duplicate.Category, "Games", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(duplicate.Category, "Apps", StringComparison.OrdinalIgnoreCase))
                    primary.Category = duplicate.Category;
                if (string.IsNullOrWhiteSpace(primary.IconPath) || !File.Exists(primary.IconPath))
                    if (!string.IsNullOrWhiteSpace(duplicate.IconPath) && File.Exists(duplicate.IconPath)) primary.IconPath = duplicate.IconPath;
                if (string.IsNullOrWhiteSpace(primary.ArtworkPath) || !File.Exists(primary.ArtworkPath))
                    if (!string.IsNullOrWhiteSpace(duplicate.ArtworkPath) && File.Exists(duplicate.ArtworkPath)) primary.ArtworkPath = duplicate.ArtworkPath;
                if (string.IsNullOrWhiteSpace(primary.PosterPath) || !File.Exists(primary.PosterPath))
                    if (!string.IsNullOrWhiteSpace(duplicate.PosterPath) && File.Exists(duplicate.PosterPath)) primary.PosterPath = duplicate.PosterPath;
                if (duplicate.PosterCheckedUtc is DateTime duplicatePosterCheck
                    && (primary.PosterCheckedUtc is null || duplicatePosterCheck > primary.PosterCheckedUtc.Value))
                    primary.PosterCheckedUtc = duplicatePosterCheck;
                if (primary.MetadataCheckedUtc is null || (duplicate.MetadataCheckedUtc is DateTime duplicateMetadataCheck
                    && duplicateMetadataCheck > primary.MetadataCheckedUtc.Value))
                    primary.MetadataCheckedUtc = duplicate.MetadataCheckedUtc;
                if (primary.MetadataUpdatedUtc is null || (duplicate.MetadataUpdatedUtc is DateTime duplicateMetadata
                    && duplicateMetadata > primary.MetadataUpdatedUtc.Value))
                    primary.MetadataUpdatedUtc = duplicate.MetadataUpdatedUtc;
                if (string.IsNullOrWhiteSpace(primary.ShortDescription)) primary.ShortDescription = duplicate.ShortDescription;
                if (string.IsNullOrWhiteSpace(primary.Developer)) primary.Developer = duplicate.Developer;
                if (string.IsNullOrWhiteSpace(primary.Publisher)) primary.Publisher = duplicate.Publisher;
                if (string.IsNullOrWhiteSpace(primary.Genres)) primary.Genres = duplicate.Genres;

                remappedIds[duplicate.Id] = primary.Id;
                library.Remove(duplicate);
            }
        }

        if (remappedIds.Count > 0)
        {
            // Keep every persisted reference valid as part of the same library mutation.
            // The tracker separately remaps its in-memory states after this method returns.
            foreach (var session in settings.ActiveGameSessions)
                if (remappedIds.TryGetValue(session.LibraryItemId, out var activeId)) session.LibraryItemId = activeId;
            foreach (var session in settings.GameSessionHistory)
                if (remappedIds.TryGetValue(session.LibraryItemId, out var historyId)) session.LibraryItemId = historyId;
            settings.Favorites = settings.Favorites
                .Select(id => remappedIds.TryGetValue(id, out var favoriteId) ? favoriteId : id)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var ordered = library.OrderBy(item => item.SortOrder).ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
            for (var index = 0; index < ordered.Count; index++) ordered[index].SortOrder = index;
            settings.HasInitializedLibraryOrder = true;
            LogService.Info($"Merged {remappedIds.Count} cross-store duplicate game entries while preserving their launch options and references.");
        }

        return remappedIds;
    }

    private static bool CanSafelyMergeCrossStoreGroup(IEnumerable<LibraryItemDto> sourceItems)
    {
        var items = sourceItems.ToList();
        if (items.Count < 2) return false;

        // Title equality is a discovery hint, not proof of identity. Conflicting known
        // developer/publisher metadata or conflicting user-defined categories are evidence
        // that two same-title records may be different editions/products.
        if (HasConflictingMetadata(items, item => item.Developer)
            || HasConflictingMetadata(items, item => item.Publisher))
            return false;

        var customCategories = items
            .Select(item => item.Category?.Trim() ?? string.Empty)
            .Where(category => !string.IsNullOrWhiteSpace(category)
                && !string.Equals(category, "Games", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(category, "Apps", StringComparison.OrdinalIgnoreCase))
            .Select(NormalizeGameTitle)
            .Where(category => category.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Take(2)
            .Count();
        return customCategories <= 1;
    }

    private static bool HasConflictingMetadata(
        IEnumerable<LibraryItemDto> items,
        Func<LibraryItemDto, string?> selector)
    {
        var values = items
            .Select(item => NormalizeGameTitle(selector(item)))
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Take(2)
            .Count();
        return values > 1;
    }

    private static long GetNextSortOrder(List<LibraryItemDto> library)
    {
        if (library.Count == 0) return 0;
        var maximum = library.Max(item => (long)item.SortOrder);
        if (maximum < int.MaxValue) return maximum + 1;
        return CompactSortOrder(library);
    }

    private static int CompactSortOrder(List<LibraryItemDto> library)
    {
        // Repair an exhausted/corrupt integer range while keeping the current user order.
        var ordered = library
            .OrderBy(item => item.SortOrder)
            .ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        for (var index = 0; index < ordered.Count; index++) ordered[index].SortOrder = index;
        return ordered.Count;
    }

    private static LibraryItemDto? FindUniqueMatch(IEnumerable<LibraryItemDto> candidates, out bool ambiguous)
    {
        var matches = candidates.Distinct().Take(2).ToList();
        ambiguous = matches.Count > 1;
        return matches.Count == 1 ? matches[0] : null;
    }

    private static LibraryItemDto? FindExisting(
        List<LibraryItemDto> library,
        LibraryItemDto incoming,
        out bool ambiguous)
    {
        ambiguous = false;
        if (!string.IsNullOrWhiteSpace(incoming.DiscoveryKey))
        {
            var providerMatch = FindUniqueMatch(library.Where(x =>
                (!string.IsNullOrWhiteSpace(x.DiscoveryKey)
                    && string.Equals(x.DiscoveryKey, incoming.DiscoveryKey, StringComparison.OrdinalIgnoreCase))
                || x.AlternateLaunches?.Any(option =>
                    !string.IsNullOrWhiteSpace(option.DiscoveryKey)
                    && string.Equals(option.DiscoveryKey, incoming.DiscoveryKey, StringComparison.OrdinalIgnoreCase)) == true), out ambiguous);
            if (providerMatch is not null || ambiguous) return providerMatch;
        }

        if (!string.IsNullOrWhiteSpace(incoming.LaunchUri))
        {
            var uriMatch = FindUniqueMatch(library.Where(x =>
                (string.Equals(x.Source, incoming.Source, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(x.LaunchUri)
                    && string.Equals(x.LaunchUri, incoming.LaunchUri, StringComparison.OrdinalIgnoreCase))
                || x.AlternateLaunches?.Any(option =>
                    string.Equals(option.Source, incoming.Source, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(option.LaunchUri)
                    && string.Equals(option.LaunchUri, incoming.LaunchUri, StringComparison.OrdinalIgnoreCase)) == true), out ambiguous);
            if (uriMatch is not null || ambiguous) return uriMatch;
        }

        if (!string.IsNullOrWhiteSpace(incoming.Path))
        {
            var incomingPath = NormalizePath(incoming.Path);
            var pathMatch = FindUniqueMatch(library.Where(x =>
                (string.Equals(x.Source, incoming.Source, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(x.Path)
                    && string.Equals(NormalizePath(x.Path), incomingPath, StringComparison.OrdinalIgnoreCase))
                || x.AlternateLaunches?.Any(option =>
                    string.Equals(option.Source, incoming.Source, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(option.Path)
                    && string.Equals(NormalizePath(option.Path), incomingPath, StringComparison.OrdinalIgnoreCase)) == true), out ambiguous);
            if (pathMatch is not null || ambiguous) return pathMatch;
        }

        var legacyTitleMatch = FindUniqueMatch(library.Where(x =>
            string.Equals(x.Source, incoming.Source, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Title, incoming.Title, StringComparison.OrdinalIgnoreCase)), out ambiguous);
        return legacyTitleMatch;
    }

    private static string NormalizePath(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return path.Trim(); }
    }
}
