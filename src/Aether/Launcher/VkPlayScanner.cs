using System.Threading;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Aether.Core;
using Aether.Services;
using Microsoft.Win32;

namespace Aether.Launcher;

/// <summary>
/// Best-effort VK Play GameCenter discovery.
/// VK Play lets each user choose a different games folder, so the scanner combines
/// a saved folder, paths referenced by GameCenter.ini, known defaults and game shortcuts.
/// It deliberately skips ambiguous executable selections instead of guessing.
/// </summary>
public static class VkPlayScanner
{
    private const int MaxFilesPerGame = 2500;
    private const int MaxGameFoldersPerRoot = 1000;
    private const int MaxDirectoriesPerTraversal = 5000;
    private const int MaxEntriesPerDirectory = 10000;
    // One snapshot contains both file and directory names. Preserve the prior 10k
    // per-kind budget by allowing their combined count, while staying below the guard cap.
    private const int MaxDirectorySnapshotEntries = MaxEntriesPerDirectory * 2;
    private const int MaxDirectoryDepth = 5;
    private const long MaxGameCenterIniBytes = 1024L * 1024;
    private const long MaxShortcutBytes = 1024L * 1024;

    private static readonly HashSet<string> ExcludedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Distrib", "packages", "_CommonRedist", "Redist", "Redistributables",
        "Support", "DirectX", "EasyAntiCheat", "BattlEye", "CrashReportClient",
        "Engine", "Plugins", "WindowsNoEditor", "Windows", "System32"
    };

    public static List<LibraryItemDto> Scan(
        string? configuredGamesDirectory = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new List<LibraryItemDto>();
        var roots = FindGamesRoots(configuredGamesDirectory, cancellationToken);
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var launcherPath = FindGameCenterExe();
        if (!string.IsNullOrWhiteSpace(launcherPath))
        {
            result.Add(new LibraryItemDto
            {
                Title = "VK Play Игровой центр",
                Path = launcherPath,
                Category = "Apps",
                ItemType = "app",
                Source = "vkplay"
            });
        }

        result.AddRange(ScanFromRoots(roots, seenTargets, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        ScanGameShortcuts(roots, result, seenTargets, cancellationToken);

        var games = result.Count(x => x.Category == "Games");
        LogService.Info($"VK Play scan found {games} games; detected roots: {roots.Count}");
        return result;
    }

    /// <summary>
    /// Scans only the supplied game roots. This deterministic seam intentionally avoids
    /// registry, GameCenter.ini, Start Menu and COM shortcut discovery; production Scan()
    /// composes it with those discovery sources.
    /// </summary>
    public static List<LibraryItemDto> ScanFromRoots(
        IEnumerable<string?> gameRoots,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(gameRoots);
        return ScanFromRoots(gameRoots, new HashSet<string>(StringComparer.OrdinalIgnoreCase), cancellationToken);
    }

    private static List<LibraryItemDto> ScanFromRoots(
        IEnumerable<string?> gameRoots,
        HashSet<string> seenTargets,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new List<LibraryItemDto>();
        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in gameRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!WindowsHandleFileGuard.TryValidateDirectoryByPath(candidate, out var root, out var rootFailure)
                || string.IsNullOrWhiteSpace(root)
                || !seenRoots.Add(root))
            {
                if (!string.IsNullOrWhiteSpace(rootFailure))
                    LogService.Warn("VK Play: skipped an unsafe or unavailable game root: " + rootFailure);
                continue;
            }

            try
            {
                ScanRoot(root, result, seenTargets, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogService.Warn($"VK Play: skipped games directory {root}: {ex.Message}");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    private static List<string> FindGamesRoots(string? configuredGamesDirectory, CancellationToken cancellationToken)
    {
        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRoot(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return;
            try
            {
                candidate = Environment.ExpandEnvironmentVariables(candidate.Trim().Trim('"'));
                if (!WindowsHandleFileGuard.TryValidateDirectoryByPath(candidate, out var fullPath, out _)
                    || string.IsNullOrWhiteSpace(fullPath)) return;
                if (seen.Add(fullPath)) roots.Add(fullPath);
            }
            catch { /* malformed or inaccessible paths are ignored */ }
        }

        cancellationToken.ThrowIfCancellationRequested();
        AddRoot(configuredGamesDirectory);
        AddRootsFromGameCenterIni(AddRoot, cancellationToken);

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        foreach (var candidate in new[]
        {
            Path.Combine(local, "GameCenter", "Games"),
            Path.Combine(local, "GameCenter", "game"),
            Path.Combine(profile, "VK Play"),
            Path.Combine(programFiles, "VK Play", "Games"),
            Path.Combine(programFilesX86, "VK Play", "Games"),
            Path.Combine(common, "VK Play", "Games")
        })
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddRoot(candidate);
        }

        return roots;
    }

    private static void AddRootsFromGameCenterIni(Action<string?> addRoot, CancellationToken cancellationToken)
    {
        var iniPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GameCenter", "GameCenter.ini");
        try
        {
            if (!WindowsHandleFileGuard.TryOpenReadFileByPath(
                    iniPath, MaxGameCenterIniBytes, out var guardedStream, out var fileLength, out var failureReason)
                || guardedStream is null)
            {
                if (!string.IsNullOrWhiteSpace(failureReason))
                    LogService.Warn("VK Play GameCenter.ini was rejected by the filesystem guard: " + failureReason);
                return;
            }

            if (fileLength <= 0 || fileLength > MaxGameCenterIniBytes)
            {
                guardedStream.Dispose();
                return;
            }

            using (guardedStream)
            using (var reader = new StreamReader(guardedStream, detectEncodingFromByteOrderMarks: true))
            {
                while (reader.ReadLine() is { } line)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var match = Regex.Match(line, @"^\s*([^=]+?)\s*=\s*(.*?)\s*$");
                    if (!match.Success) continue;

                    var key = match.Groups[1].Value;
                    // The exact setting name differs between GameCenter releases. Only accept
                    // path-like values whose key clearly refers to a game/install/library folder.
                    if (!Regex.IsMatch(key, @"(game|install|download|library).*(path|dir|folder)|^(game|install|download|library)(path|dir|folder)$",
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                        continue;

                    var value = match.Groups[2].Value.Trim().Trim('"');
                    if (!string.IsNullOrWhiteSpace(value)) addRoot(value);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogService.Warn("Could not read VK Play GameCenter.ini: " + ex.Message);
        }
    }

    public static string? FindGameCenterExecutable() => FindGameCenterExe();

    private static string? FindGameCenterExe()
    {
        var localCandidate = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GameCenter", "GameCenter.exe");
        if (IsSafeRegularFileByPath(localCandidate)) return localCandidate;

        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (var subKeyPath in new[]
            {
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\GameCenter",
                @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\GameCenter"
            })
            {
                try
                {
                    using var uninstall = hive.OpenSubKey(subKeyPath);
                    var installLocation = uninstall?.GetValue("InstallLocation") as string;
                    var displayIcon = uninstall?.GetValue("DisplayIcon") as string;
                    var candidates = new List<string>();
                    if (!string.IsNullOrWhiteSpace(installLocation))
                        candidates.Add(Path.Combine(installLocation.Trim('"'), "GameCenter.exe"));
                    if (!string.IsNullOrWhiteSpace(displayIcon))
                        candidates.Add(ParseIconPath(displayIcon));
                    var found = candidates.FirstOrDefault(IsSafeRegularFileByPath);
                    if (found is not null) return found;
                }
                catch { /* registry keys vary by installation */ }
            }
        }

        return null;
    }

    private static string ParseIconPath(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.StartsWith('"'))
        {
            var endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1) return trimmed[1..endQuote];
        }
        var comma = trimmed.LastIndexOf(',');
        if (comma > 2 && int.TryParse(trimmed[(comma + 1)..], out _))
            trimmed = trimmed[..comma];
        return trimmed.Trim('"');
    }

    private static void ScanRoot(
        string root,
        List<LibraryItemDto> output,
        HashSet<string> seenTargets,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryEnumerateSafeDirectory(root, cancellationToken, out var rootEntries))
            return;

        // The root may itself be one game's install directory. Use the same handle-based
        // snapshot for both the empty-library decision and shortcut/directory discovery.
        var rootDirectories = rootEntries.Where(entry => entry.IsDirectory).ToList();
        if (rootDirectories.Count == 0)
        {
            var rootShortcuts = rootEntries
                .Where(entry => !entry.IsDirectory && entry.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                .Select(entry => Path.Combine(root, entry.Name))
                .Take(MaxEntriesPerDirectory)
                .Select(path => { cancellationToken.ThrowIfCancellationRequested(); return path; })
                .Select(TryReadShortcut)
                .Where(x => x is not null && IsLaunchTarget(x.TargetPath))
                .Cast<ShortcutInfo>()
                .ToList();

            foreach (var shortcut in rootShortcuts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AddGame(shortcut.Title, shortcut.TargetPath, shortcut.Arguments, output, seenTargets);
            }

            if (rootShortcuts.Count == 0)
            {
                var rootTitle = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
                if (string.IsNullOrWhiteSpace(rootTitle)) rootTitle = "Game";
                var executable = FindUnambiguousGameExecutable(root, rootTitle, cancellationToken);
                if (executable is not null)
                    AddGame(rootTitle, executable, null, output, seenTargets);
            }
            return;
        }

        var gameDirectories = rootDirectories
            .Take(MaxGameFoldersPerRoot + 1)
            .Select(entry => Path.Combine(root, entry.Name))
            .ToList();
        if (gameDirectories.Count > MaxGameFoldersPerRoot)
        {
            LogService.Warn($"VK Play: too many folders under {root}; only the first {MaxGameFoldersPerRoot} will be scanned");
            gameDirectories = gameDirectories.Take(MaxGameFoldersPerRoot).ToList();
        }

        foreach (var gameDirectory in gameDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folderName = Path.GetFileName(gameDirectory);
            if (string.IsNullOrWhiteSpace(folderName) || ExcludedDirectoryNames.Contains(folderName)
                || folderName.StartsWith(".", StringComparison.Ordinal))
                continue;

            // GameCenter may store distribution packages under <root>\Distrib\packages.
            // Those are installation payloads, not necessarily launch-ready game folders.
            if (string.Equals(folderName, "Distrib", StringComparison.OrdinalIgnoreCase))
                continue;

            var shortcuts = FindShortcuts(gameDirectory, cancellationToken)
                .Select(TryReadShortcut)
                .Where(x => x is not null && IsLaunchTarget(x.TargetPath))
                .Cast<ShortcutInfo>()
                .ToList();

            if (shortcuts.Count > 0)
            {
                foreach (var shortcut in shortcuts)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    AddGame(shortcut.Title, shortcut.TargetPath, shortcut.Arguments, output, seenTargets);
                }
                continue;
            }

            var executable = FindUnambiguousGameExecutable(gameDirectory, folderName, cancellationToken);
            if (executable is not null)
                AddGame(folderName, executable, null, output, seenTargets);
        }
    }

    private static bool TryEnumerateSafeDirectory(
        string path,
        CancellationToken cancellationToken,
        out List<WindowsHandleFileGuard.GuardedDirectoryEntry> entries)
    {
        entries = new List<WindowsHandleFileGuard.GuardedDirectoryEntry>();
        if (!WindowsHandleFileGuard.TryEnumerateDirectoryByPath(
                path, MaxDirectorySnapshotEntries, cancellationToken,
                out var snapshot, out var skippedEntries, out var failureReason)
            || snapshot is null)
        {
            if (!string.IsNullOrWhiteSpace(failureReason))
                LogService.Warn($"VK Play: handle-based directory enumeration rejected {Path.GetFileName(path)}: {failureReason}");
            return false;
        }

        entries = snapshot;
        if (skippedEntries > 0)
            LogService.Info($"VK Play: skipped {skippedEntries} unsafe, inaccessible or concurrently changed entries in {Path.GetFileName(path)}");
        return true;
    }

    private static void ScanGameShortcuts(
        List<string> roots,
        List<LibraryItemDto> output,
        HashSet<string> seenTargets,
        CancellationToken cancellationToken)
    {
        var shortcutDirectories = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)
        };

        foreach (var directory in shortcutDirectories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!WindowsHandleFileGuard.TryValidateDirectoryByPath(directory, out var safeDirectory, out _)
                || string.IsNullOrWhiteSpace(safeDirectory))
                continue;

            foreach (var shortcutPath in FindShortcuts(safeDirectory, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var shortcut = TryReadShortcut(shortcutPath);
                if (shortcut is null || !IsLaunchTarget(shortcut.TargetPath)) continue;

                var linkPathSuggestsVkPlay = shortcutPath.Contains("VK Play", StringComparison.OrdinalIgnoreCase)
                    || shortcutPath.Contains("GameCenter", StringComparison.OrdinalIgnoreCase);
                var targetIsInGameRoot = roots.Any(root => IsWithinDirectory(shortcut.TargetPath, root));
                if (!linkPathSuggestsVkPlay && !targetIsInGameRoot) continue;

                AddGame(shortcut.Title, shortcut.TargetPath, shortcut.Arguments, output, seenTargets);
            }
        }
    }

    private static IEnumerable<string> FindShortcuts(string root, CancellationToken cancellationToken)
    {
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((root, 0));
        var visitedFiles = 0;
        var scheduledDirectories = 1;
        var visitedDirectories = 0;

        while (pending.Count > 0
            && visitedFiles < 3000
            && visitedDirectories < MaxDirectoriesPerTraversal)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            visitedDirectories++;

            if (!TryEnumerateSafeDirectory(current.Path, cancellationToken, out var entries))
                continue;

            var files = entries
                .Where(entry => !entry.IsDirectory && entry.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                .Take(Math.Min(3000 - visitedFiles, MaxEntriesPerDirectory))
                .Select(entry => Path.Combine(current.Path, entry.Name))
                .ToList();

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                visitedFiles++;
                yield return file;
                if (visitedFiles >= 3000) yield break;
            }

            if (current.Depth >= MaxDirectoryDepth || scheduledDirectories >= MaxDirectoriesPerTraversal)
                continue;

            var remaining = MaxDirectoriesPerTraversal - scheduledDirectories;
            var directories = entries
                .Where(entry => entry.IsDirectory && !ExcludedDirectoryNames.Contains(entry.Name))
                .Take(Math.Min(remaining, MaxEntriesPerDirectory))
                .Select(entry => Path.Combine(current.Path, entry.Name))
                .ToList();
            foreach (var directory in directories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                pending.Push((directory, current.Depth + 1));
                scheduledDirectories++;
            }
        }
    }

    private static ShortcutInfo? TryReadShortcut(string shortcutPath)
    {
        object? shell = null;
        object? shortcut = null;
        try
        {
            // Keep the shortcut file and its ancestor directories pinned while COM reads it.
            // The COM API is path-based, but the guarded lease prevents replacement/rename
            // of the referenced object for the duration of this operation.
            if (!WindowsHandleFileGuard.TryOpenFileHandleByPath(
                    shortcutPath, out var shortcutLease, out var shortcutLength, out _)
                || shortcutLease is null)
                return null;
            using (shortcutLease)
            {
                if (shortcutLength <= 0 || shortcutLength > MaxShortcutBytes) return null;
                return TryReadShortcutWhilePinned(shortcutPath, out shell, out shortcut);
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"Could not resolve VK Play shortcut {Path.GetFileName(shortcutPath)}: {ex.Message}");
            return null;
        }
        finally
        {
            ReleaseComObject(shortcut);
            ReleaseComObject(shell);
        }
    }

    private static ShortcutInfo? TryReadShortcutWhilePinned(
        string shortcutPath, out object? shell, out object? shortcut)
    {
        shell = null;
        shortcut = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return null;
            shell = Activator.CreateInstance(shellType);
            if (shell is null) return null;

            shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcutPath });
            if (shortcut is null) return null;

            var shortcutType = shortcut.GetType();
            var target = shortcutType.InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null) as string;
            var arguments = shortcutType.InvokeMember("Arguments", BindingFlags.GetProperty, null, shortcut, null) as string;
            var title = Path.GetFileNameWithoutExtension(shortcutPath);
            if (string.IsNullOrWhiteSpace(target)) return null;

            target = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
            return new ShortcutInfo(title, target, arguments ?? "");
        }
        catch (Exception ex)
        {
            LogService.Warn($"Could not resolve VK Play shortcut {Path.GetFileName(shortcutPath)}: {ex.Message}");
            return null;
        }
    }

    private static void ReleaseComObject(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            try { Marshal.FinalReleaseComObject(value); } catch { }
        }
    }

    private static string? FindUnambiguousGameExecutable(
        string gameDirectory,
        string gameTitle,
        CancellationToken cancellationToken)
    {
        var candidates = EnumerateCandidateFiles(gameDirectory, cancellationToken).ToList();
        if (candidates.Count == 0) return null;
        if (candidates.Count == 1) return candidates[0];

        var scored = candidates
            .Select(path => new { Path = path, Score = ScoreExecutable(path, gameDirectory, gameTitle) })
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // If multiple executables look plausible, import only a clearly dominant match.
        if (scored[0].Score < 55) return null;
        if (scored.Count > 1 && scored[0].Score - scored[1].Score < 18) return null;
        return scored[0].Path;
    }

    private static IEnumerable<string> EnumerateCandidateFiles(string root, CancellationToken cancellationToken)
    {
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((root, 0));
        var found = 0;
        var visitedDirectories = 0;
        var scheduledDirectories = 1;

        while (pending.Count > 0 && found < MaxFilesPerGame
            && visitedDirectories < MaxDirectoriesPerTraversal)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            visitedDirectories++;

            if (!TryEnumerateSafeDirectory(current.Path, cancellationToken, out var entries))
                continue;

            // Native enumeration returns names only. Every file candidate is separately
            // opened by IsLaunchTarget before it can enter the candidate set.
            var candidates = entries
                .Where(entry => !entry.IsDirectory)
                .Select(entry => Path.Combine(current.Path, entry.Name))
                .Where(IsLaunchTarget)
                .Take(Math.Min(MaxFilesPerGame - found, MaxEntriesPerDirectory))
                .ToList();

            foreach (var file in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                found++;
                yield return file;
                if (found >= MaxFilesPerGame) yield break;
            }

            if (current.Depth >= MaxDirectoryDepth || scheduledDirectories >= MaxDirectoriesPerTraversal)
                continue;

            var remaining = MaxDirectoriesPerTraversal - scheduledDirectories;
            var directories = entries
                .Where(entry => entry.IsDirectory && !ExcludedDirectoryNames.Contains(entry.Name))
                .Take(Math.Min(remaining, MaxEntriesPerDirectory))
                .Select(entry => Path.Combine(current.Path, entry.Name))
                .ToList();
            foreach (var directory in directories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                pending.Push((directory, current.Depth + 1));
                scheduledDirectories++;
            }
        }
    }

    private static int ScoreExecutable(string path, string gameDirectory, string gameTitle)
    {
        var fileName = Path.GetFileNameWithoutExtension(path);
        var productName = "";
        if (WindowsHandleFileGuard.TryOpenFileHandleByPath(
                path, out var executableLease, out _, out _)
            && executableLease is not null)
        {
            using (executableLease)
            {
                try { productName = FileVersionInfo.GetVersionInfo(path).ProductName ?? ""; }
                catch { /* metadata is optional; the filename score remains available */ }
            }
        }

        var normalizedTitle = NormalizeName(gameTitle);
        var normalizedFile = NormalizeName(fileName);
        var normalizedProduct = NormalizeName(productName);
        var depth = Math.Max(0, path.Substring(gameDirectory.Length).Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar) - 1);
        var score = depth == 0 ? 20 : depth == 1 ? 12 : 4;

        if (normalizedFile.Length > 2 && normalizedFile == normalizedTitle) score += 100;
        else if (normalizedFile.Length > 2 && normalizedTitle.Contains(normalizedFile, StringComparison.Ordinal)) score += 55;
        else if (normalizedFile.Length > 2 && normalizedFile.Contains(normalizedTitle, StringComparison.Ordinal)) score += 45;

        if (normalizedProduct.Length > 2 && normalizedProduct == normalizedTitle) score += 95;
        else if (normalizedProduct.Length > 2 && (normalizedProduct.Contains(normalizedTitle, StringComparison.Ordinal)
            || normalizedTitle.Contains(normalizedProduct, StringComparison.Ordinal))) score += 65;

        if (fileName.Contains("launcher", StringComparison.OrdinalIgnoreCase)) score -= 15;
        return score;
    }

    private static string NormalizeName(string value) =>
        Regex.Replace(value.ToLowerInvariant(), @"[^a-zа-я0-9]+", "", RegexOptions.CultureInvariant);

    private static bool IsLaunchTarget(string path)
    {
        var extension = Path.GetExtension(path);
        if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".bat", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!WindowsHandleFileGuard.TryOpenFileHandleByPath(
                path, out var fileLease, out _, out _)
            || fileLease is null)
            return false;
        fileLease.Dispose();

        var name = Path.GetFileNameWithoutExtension(path);
        var excludedPrefixes = new[]
        {
            "unins", "uninstall", "setup", "install", "vc_redist", "dxsetup",
            "crashreport", "unitycrash", "easyanticheat", "battleye", "gamecenter",
            "updater", "update", "repair", "reportcrash"
        };
        return !excludedPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private static void AddGame(string title, string targetPath, string? arguments,
        List<LibraryItemDto> output, HashSet<string> seenTargets)
    {
        try
        {
            var fullPath = Path.GetFullPath(targetPath);
            if (!IsLaunchTarget(fullPath) || !seenTargets.Add(fullPath)) return;

            output.Add(new LibraryItemDto
            {
                Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(fullPath) : title.Trim(),
                Path = fullPath,
                LaunchArguments = string.IsNullOrWhiteSpace(arguments) ? null : arguments.Trim(),
                DiscoveryKey = "vkplay:" + fullPath,
                Category = "Games",
                ItemType = "game",
                Source = "vkplay"
            });
        }
        catch (Exception ex)
        {
            LogService.Warn("VK Play: invalid game launch target: " + ex.Message);
        }
    }

    private static bool IsSafeRegularFileByPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!WindowsHandleFileGuard.TryOpenFileHandleByPath(
                path, out var lease, out _, out _)
            || lease is null)
            return false;
        lease.Dispose();
        return true;
    }

    private static bool IsWithinDirectory(string filePath, string directoryPath) =>
        ScannerPathSafety.IsStrictlyWithinDirectory(filePath, directoryPath);

    private sealed record ShortcutInfo(string Title, string TargetPath, string Arguments);
}
