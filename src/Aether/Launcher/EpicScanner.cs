using System.IO;
using System.Threading;
using System.Text.Json;
using Aether.Core;
using Aether.Services;

namespace Aether.Launcher;

/// <summary>
/// Discovers installed Epic Games Launcher titles from local .item manifests.
/// A manifest is accepted only when its installation folder and launch executable exist.
/// </summary>
public static class EpicScanner
{
    private const long MaxManifestBytes = 1024L * 1024;
    private const int MaxManifestsPerScan = 4096;

    public static List<LibraryItemDto> Scan(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var manifestsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");

        if (!Directory.Exists(manifestsDirectory))
        {
            LogService.Info("Epic manifests directory not found");
            return new List<LibraryItemDto>();
        }

        return ScanManifestsDirectory(manifestsDirectory, cancellationToken);
    }

    /// <summary>
    /// Scans a known Epic manifest directory. The explicit root keeps discovery testable
    /// with isolated fixtures while production Scan() continues to use ProgramData.
    /// </summary>
    public static List<LibraryItemDto> ScanManifestsDirectory(
        string manifestsDirectory,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new List<LibraryItemDto>();
        if (string.IsNullOrWhiteSpace(manifestsDirectory)) return result;

        // Preserve the caller's original spelling for the handle-based guard. The
        // enumeration path is normalized separately, but the security check must see
        // dot-segments and trailing aliases before Path.GetFullPath can collapse them.
        var requestedManifestsDirectory = manifestsDirectory.Trim().Trim('"');
        try
        {
            manifestsDirectory = Path.GetFullPath(requestedManifestsDirectory);
        }
        catch (Exception ex)
        {
            LogService.Warn("Epic manifests directory is invalid: " + ex.Message);
            return result;
        }

        if (!ScannerPathSafety.IsSafeDirectoryToTraverse(manifestsDirectory))
        {
            LogService.Warn("Epic manifests directory is missing or is a reparse point; scan skipped");
            return result;
        }

        IEnumerable<string> manifests;
        try
        {
            manifests = Directory.EnumerateFiles(manifestsDirectory, "*.item", SearchOption.TopDirectoryOnly)
                .Take(MaxManifestsPerScan)
                .Select(path => { cancellationToken.ThrowIfCancellationRequested(); return path; })
                .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogService.Warn("Could not enumerate Epic manifests: " + ex.Message);
            return result;
        }

        var candidatesByIdentity = new Dictionary<string, LibraryItemDto>(StringComparer.OrdinalIgnoreCase);
        var ambiguousIdentities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenExecutablePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var manifest in manifests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // Open the manifest relative to its original requested root. The helper
                // walks every root and file component through held directory handles,
                // rejects reparse points, and returns a stream whose byte count is capped
                // at the size observed on the verified read handle. Do not fall back to
                // FileStream(path) if this operation fails.
                if (!WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
                        requestedManifestsDirectory,
                        Path.GetFileName(manifest),
                        MaxManifestBytes,
                        out var guardedStream,
                        out var manifestLength,
                        out var guardFailure))
                {
                    LogService.Warn($"Skipped Epic manifest {Path.GetFileName(manifest)}: handle validation failed ({guardFailure})");
                    continue;
                }

                using var stream = guardedStream!;
                if (manifestLength <= 0)
                {
                    LogService.Warn($"Skipped Epic manifest {Path.GetFileName(manifest)}: invalid file size");
                    continue;
                }

                SkipOptionalUtf8Bom(stream);
                using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
                {
                    MaxDepth = 32,
                    CommentHandling = JsonCommentHandling.Disallow,
                    AllowTrailingCommas = false
                });
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    continue;

                var root = document.RootElement;
                if (!HasUniquePropertyNames(root))
                {
                    LogService.Warn($"Skipped Epic manifest {Path.GetFileName(manifest)}: duplicate property names");
                    continue;
                }
                var title = ReadString(root, "DisplayName");
                var appName = ReadString(root, "AppName");
                var catalogNamespace = ReadString(root, "CatalogNamespace");
                var catalogItemId = ReadString(root, "CatalogItemId");
                var installLocation = ReadString(root, "InstallLocation");
                var launchExecutable = ReadString(root, "LaunchExecutable");
                var mainGameAppName = ReadString(root, "MainGameAppName");
                var isIncomplete = ReadBoolean(root, "bIsIncompleteInstall")
                    || ReadBoolean(root, "bIsIncomplete");
                var isApplication = ReadNullableBoolean(root, "bIsApplication");
                var isExecutable = ReadNullableBoolean(root, "bIsExecutable");
                var isDlc = !string.IsNullOrWhiteSpace(mainGameAppName)
                    && !string.IsNullOrWhiteSpace(appName)
                    && !string.Equals(mainGameAppName, appName, StringComparison.OrdinalIgnoreCase);

                if (isIncomplete || isDlc || isApplication == false || isExecutable == false
                    || string.IsNullOrWhiteSpace(title)
                    || string.IsNullOrWhiteSpace(installLocation)
                    || installLocation.Length > 4096
                    || title.Length > 256
                    || string.IsNullOrWhiteSpace(launchExecutable)
                    || launchExecutable.Length > 1024)
                    continue;

                installLocation = Environment.ExpandEnvironmentVariables(installLocation.Trim());
                if (!ScannerPathSafety.TryNormalizeExistingDirectory(installLocation, out var normalizedInstall)
                    || !ScannerPathSafety.IsSafeDirectoryToTraverse(normalizedInstall))
                    continue;

                // Epic manifests normally store a relative path. Reject absolute paths and
                // alternate data stream syntax; all path components are checked for reparse points.
                if (Path.IsPathRooted(launchExecutable) || launchExecutable.Contains(':'))
                    continue;

                var executable = Path.GetFullPath(Path.Combine(normalizedInstall, launchExecutable));
                if (!ScannerPathSafety.IsSafeFileWithinDirectory(executable, normalizedInstall))
                    continue;

                // Keep the original install-location spelling for the handle walk so
                // ancestor junctions and dot-segment aliases are not hidden by the
                // earlier normalization. The lease pins the verified file and each
                // ancestor directory until this candidate has been fully processed.
                if (!WindowsHandleFileGuard.TryOpenFileHandleWithinDirectory(
                        installLocation,
                        launchExecutable,
                        out var executableLease,
                        out _,
                        out var executableGuardFailure))
                {
                    LogService.Warn($"Skipped Epic executable {Path.GetFileName(executable)}: handle validation failed ({executableGuardFailure})");
                    continue;
                }

                using var heldExecutableLease = executableLease!;
                var discoveryKey = BuildDiscoveryKey(catalogNamespace, catalogItemId, appName, executable);
                var candidate = new LibraryItemDto
                {
                    Title = title.Trim(),
                    Path = executable,
                    LaunchUri = BuildLaunchUri(catalogNamespace, catalogItemId, appName, normalizedInstall),
                    DiscoveryKey = discoveryKey,
                    Category = "Games",
                    ItemType = "game",
                    Source = "epic"
                };

                if (candidatesByIdentity.TryGetValue(discoveryKey, out var previous))
                {
                    if (!string.Equals(Path.GetFullPath(previous.Path), executable, StringComparison.OrdinalIgnoreCase))
                    {
                        ambiguousIdentities.Add(discoveryKey);
                        candidatesByIdentity.Remove(discoveryKey);
                    }
                    continue;
                }

                if (ambiguousIdentities.Contains(discoveryKey) || !seenExecutablePaths.Add(executable))
                    continue;

                candidatesByIdentity.Add(discoveryKey, candidate);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (JsonException ex)
            {
                LogService.Warn($"Skipped invalid Epic manifest {Path.GetFileName(manifest)}: {ex.Message}");
            }
            catch (Exception ex)
            {
                LogService.Warn($"Skipped Epic manifest {Path.GetFileName(manifest)}: {ex.Message}");
            }
        }

        foreach (var identity in ambiguousIdentities)
            LogService.Warn($"Epic identity '{identity}' maps to multiple executable paths; it was not imported.");

        result.AddRange(candidatesByIdentity
            .Where(pair => !ambiguousIdentities.Contains(pair.Key))
            .Select(pair => pair.Value));
        LogService.Info($"Epic scan found {result.Count} launchable installed games");
        return result;
    }

    private static void SkipOptionalUtf8Bom(Stream stream)
    {
        if (!stream.CanSeek || stream.Position != 0) return;

        Span<byte> prefix = stackalloc byte[3];
        var read = 0;
        while (read < prefix.Length)
        {
            var count = stream.Read(prefix[read..]);
            if (count == 0) break;
            read += count;
        }

        var hasBom = read == 3 && prefix[0] == 0xEF && prefix[1] == 0xBB && prefix[2] == 0xBF;
        stream.Position = hasBom ? 3 : 0;
    }

    private static bool HasUniquePropertyNames(JsonElement root)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in root.EnumerateObject())
        {
            if (!seen.Add(property.Name)) return false;
        }
        return true;
    }

    private static string BuildDiscoveryKey(string? catalogNamespace, string? catalogItemId,
        string? appName, string executable)
    {
        if (HasCompleteCatalogIdentity(catalogNamespace, catalogItemId, appName))
            return "epic:" + string.Join(":", new[] { catalogNamespace, catalogItemId, appName }
                .Select(x => x!.Trim()));
        return "epic-path:" + Path.GetFullPath(executable);
    }

    private static bool HasCompleteCatalogIdentity(string? catalogNamespace, string? catalogItemId, string? appName) =>
        !string.IsNullOrWhiteSpace(catalogNamespace) && catalogNamespace.Length <= 128
        && !string.IsNullOrWhiteSpace(catalogItemId) && catalogItemId.Length <= 128
        && !string.IsNullOrWhiteSpace(appName) && appName.Length <= 128;

    private static string BuildLaunchUri(string? catalogNamespace, string? catalogItemId,
        string? appName, string installLocation)
    {
        string appPath;
        if (HasCompleteCatalogIdentity(catalogNamespace, catalogItemId, appName))
        {
            appPath = Uri.EscapeDataString(catalogNamespace!.Trim()) + "%3A"
                + Uri.EscapeDataString(catalogItemId!.Trim()) + "%3A"
                + Uri.EscapeDataString(appName!.Trim());
        }
        else
        {
            // Epic documents the encoded installation path as an alternative app identifier.
            appPath = Uri.EscapeDataString(installLocation.Trim());
        }

        return $"com.epicgames.launcher://apps/{appPath}?action=launch&silent=true";
    }

    private static string? ReadString(JsonElement root, string propertyName)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String)
                return property.Value.GetString();
        }
        return null;
    }

    private static bool ReadBoolean(JsonElement root, string propertyName) =>
        ReadNullableBoolean(root, propertyName) == true;

    private static bool? ReadNullableBoolean(JsonElement root, string propertyName)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (property.Value.ValueKind == JsonValueKind.True) return true;
            if (property.Value.ValueKind == JsonValueKind.False) return false;
        }
        return null;
    }

}
