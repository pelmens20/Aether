using System.Globalization;
using System.IO;
using System.Threading;
using Aether.Core;
using Aether.Services;

namespace Aether.Launcher;

/// <summary>
/// Discovers installed Steam games from libraryfolders.vdf and appmanifest_*.acf.
/// Games are launched by Steam AppID instead of guessing an executable in the game folder.
/// </summary>
public static class SteamScanner
{
    private const long MaxLibraryFoldersBytes = 4L * 1024 * 1024;
    private const long MaxAppManifestBytes = 2L * 1024 * 1024;
    private const int MaxLibraries = 128;
    private const int MaxAppManifestsPerLibrary = 10_000;

    public static List<LibraryItemDto> Scan(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var steamPath = SteamInstallLocator.FindSteamRoot();
        if (steamPath is null)
        {
            LogService.Warn("Steam path not found");
            return new List<LibraryItemDto>();
        }

        return ScanFromRoot(steamPath, cancellationToken);
    }

    /// <summary>
    /// Scans a known Steam root. This is also the deterministic seam used by regression
    /// tests; production discovery continues to use SteamInstallLocator through Scan().
    /// </summary>
    public static List<LibraryItemDto> ScanFromRoot(string steamPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new List<LibraryItemDto>();
        if (string.IsNullOrWhiteSpace(steamPath)) return result;

        var requestedSteamPath = steamPath.Trim().Trim('"');
        try
        {
            steamPath = Path.GetFullPath(requestedSteamPath);
        }
        catch (Exception ex)
        {
            LogService.Warn("Steam root is invalid: " + ex.Message);
            return result;
        }

        if (!Directory.Exists(steamPath))
        {
            LogService.Warn("Steam root does not exist: " + steamPath);
            return result;
        }

        LogService.Info("Steam root: " + steamPath);
        // Keep the caller's original spelling for guarded opens. Path.GetFullPath is used
        // only for existence/dedup bookkeeping and must not hide dot-segments from the guard.
        var libraryFolders = FindLibraryFolders(requestedSteamPath, cancellationToken);
        var seenAppIds = new HashSet<uint>();

        foreach (var library in libraryFolders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(library)) continue;

            IEnumerable<string> manifests;
            try
            {
                manifests = Directory.EnumerateFiles(library, "appmanifest_*.acf", SearchOption.TopDirectoryOnly)
                    .Take(MaxAppManifestsPerLibrary)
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
                LogService.Warn($"Could not enumerate Steam manifests in {library}: {ex.Message}");
                continue;
            }

            foreach (var manifest in manifests)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var manifestPath = Path.Combine(library, Path.GetFileName(manifest));
                    var document = SteamVdfParser.Parse(ReadBoundedTextFile(manifestPath, MaxAppManifestBytes));
                    var name = document.GetValue("name");
                    var appIdText = document.GetValue("appid");
                    var installDir = document.GetValue("installdir");

                    if (string.IsNullOrWhiteSpace(name)
                        || !uint.TryParse(appIdText, NumberStyles.None, CultureInfo.InvariantCulture, out var appId)
                        || !ManifestFileMatchesAppId(manifest, appId)
                        || string.IsNullOrWhiteSpace(installDir))
                        continue;

                    var commonDirectory = Path.Combine(library, "common");
                    if (!TryResolveInstallDirectory(commonDirectory, installDir, out var gameDirectory)
                        || !Directory.Exists(gameDirectory)
                        || !seenAppIds.Add(appId))
                        continue;

                    result.Add(new LibraryItemDto
                    {
                        Title = name.Trim(),
                        // Keep the exact install directory for process tracking; never guess a primary EXE.
                        // Steam's AppID URI avoids accidentally selecting a setup/uninstall EXE.
                        Path = gameDirectory,
                        LaunchUri = $"steam://rungameid/{appId}",
                        DiscoveryKey = $"steam:{appId}",
                        Category = "Games",
                        ItemType = "game",
                        Source = "steam"
                    });
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    LogService.Warn($"Skipped Steam manifest {Path.GetFileName(manifest)}: {ex.Message}");
                }
            }
        }

        LogService.Info($"Steam scan found {result.Count} installed games");
        return result;
    }

    /// <summary>Resolves an install-dir value without allowing it to escape steamapps/common.</summary>
    public static bool TryResolveInstallDirectory(string commonDirectory, string installDirectory, out string gameDirectory)
    {
        gameDirectory = string.Empty;
        if (string.IsNullOrWhiteSpace(commonDirectory) || string.IsNullOrWhiteSpace(installDirectory))
            return false;

        try
        {
            var relative = installDirectory.Trim().Trim('"');
            if (Path.IsPathRooted(relative)) return false;

            var common = Path.GetFullPath(commonDirectory.Trim().Trim('"'));
            var candidate = Path.GetFullPath(Path.Combine(common, relative));
            if (string.Equals(candidate, common, StringComparison.OrdinalIgnoreCase)
                || !IsWithinDirectory(candidate, common))
                return false;

            gameDirectory = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool ManifestFileMatchesAppId(string manifestPath, uint appId)
    {
        var stem = Path.GetFileNameWithoutExtension(manifestPath);
        const string prefix = "appmanifest_";
        return stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(stem[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var fileAppId)
            && fileAppId == appId;
    }

    private static List<string> FindLibraryFolders(string steamPath, CancellationToken cancellationToken)
    {
        var folders = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddLibrary(steamPath);

        var vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdfPath)) return folders;

        try
        {
            var document = SteamVdfParser.Parse(ReadBoundedTextFile(vdfPath, MaxLibraryFoldersBytes));
            foreach (var path in document.GetLibraryFolderPaths().Take(MaxLibraries))
            {
                cancellationToken.ThrowIfCancellationRequested();
                AddLibrary(path);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to parse libraryfolders.vdf", ex);
        }

        return folders;

        void AddLibrary(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return;
            try
            {
                var requestedRoot = root.Trim().Trim('"');
                var normalizedRoot = Path.GetFullPath(requestedRoot);
                var normalizedAppsPath = Path.Combine(normalizedRoot, "steamapps");
                var requestedAppsPath = Path.Combine(requestedRoot, "steamapps");
                if (Directory.Exists(normalizedAppsPath) && seen.Add(normalizedAppsPath))
                    folders.Add(requestedAppsPath);
            }
            catch (Exception ex)
            {
                LogService.Warn("Skipped invalid Steam library path: " + ex.Message);
            }
        }
    }

    private static string ReadBoundedTextFile(string path, long maximumBytes)
    {
        if (!WindowsHandleFileGuard.TryOpenReadFileByPath(
                path, maximumBytes, out var guardedStream, out var fileLength, out var failureReason)
            || guardedStream is null)
        {
            throw new IOException(
                "Steam manifest was rejected by the handle-based filesystem guard. "
                + (failureReason ?? "No failure detail was returned."));
        }

        using (guardedStream)
        {
            if (fileLength <= 0 || fileLength > maximumBytes)
                throw new InvalidDataException(
                    $"Steam manifest size must be between 1 and {maximumBytes} bytes.");

            // StreamReader preserves File.ReadAllText's BOM detection while every byte
            // read remains bounded by the guarded stream and its still-open ancestor handles.
            using var reader = new StreamReader(
                guardedStream,
                detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
    }

    private static bool IsWithinDirectory(string path, string directory)
    {
        var root = Path.GetFullPath(directory);
        if (!root.EndsWith(Path.DirectorySeparatorChar) && !root.EndsWith(Path.AltDirectorySeparatorChar))
            root += Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(path);
        return fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}
