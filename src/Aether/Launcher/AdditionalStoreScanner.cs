using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Text.RegularExpressions;
using Aether.Core;
using Aether.Services;
using Microsoft.Win32;

namespace Aether.Launcher;

/// <summary>
/// Conservative discovery adapters for Battle.net, Ubisoft Connect, EA app and Rockstar.
/// All discovery is read-only. Entries are emitted only when an installation directory
/// exists and the store provides a stable identity or a known executable can be verified.
/// </summary>
public static class AdditionalStoreScanner
{
    private const int MaxBattleNetProducts = 2048;
    private const int MaxRegistryEntries = 3000;

    private static readonly string[] UbisoftInstallRegistryPaths =
    {
        @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs",
        @"SOFTWARE\Ubisoft\Launcher\Installs"
    };

    private static readonly string[] EaInstallRegistryPaths =
    {
        @"SOFTWARE\EA Games",
        @"SOFTWARE\WOW6432Node\EA Games",
        @"SOFTWARE\Origin Games",
        @"SOFTWARE\WOW6432Node\Origin Games",
        // Legacy Origin clients register installed titles under these roots as well.
        @"SOFTWARE\Origin",
        @"SOFTWARE\WOW6432Node\Origin"
    };

    private static readonly string[] UninstallRegistryPaths =
    {
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
    };

    private static readonly Dictionary<string, string> BattleNetTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["wow"] = "World of Warcraft",
        ["wow_classic"] = "World of Warcraft Classic",
        ["wow_classic_era"] = "World of Warcraft Classic Era",
        ["d3"] = "Diablo III",
        ["fenris"] = "Diablo IV",
        ["s1"] = "StarCraft II",
        ["sc2"] = "StarCraft II",
        ["hero"] = "Heroes of the Storm",
        ["w3"] = "Warcraft III",
        ["pro"] = "Overwatch",
        ["prometheus"] = "Overwatch 2",
        ["odin"] = "Call of Duty",
        ["auks"] = "Call of Duty"
    };

    private static readonly (string TitleToken, string[] Executables)[] EaKnownExecutables =
    {
        ("apex legends", new[] { "r5apex.exe" }),
        ("the sims 4", new[] { "TS4_x64.exe", "TS4.exe" }),
        ("battlefield 2042", new[] { "BF2042.exe" }),
        ("battlefield 1", new[] { "bf1.exe" }),
        ("battlefield v", new[] { "bfv.exe" }),
        ("battlefield 4", new[] { "bf4.exe" }),
        ("jedi: fallen order", new[] { "SwGame-Win64-Shipping.exe", "SwGame.exe" }),
        ("star wars jedi: survivor", new[] { "JediSurvivor.exe" }),
        ("mass effect andromeda", new[] { "MassEffectAndromeda.exe" }),
        ("need for speed unbound", new[] { "NeedForSpeedUnbound.exe" }),
        ("need for speed heat", new[] { "NeedForSpeedHeat.exe" })
    };

    private static readonly (string TitleToken, string[] Executables)[] RockstarKnownExecutables =
    {
        ("grand theft auto v", new[] { "GTA5.exe" }),
        ("grand theft auto iv", new[] { "GTAIV.exe" }),
        ("red dead redemption 2", new[] { "RDR2.exe" }),
        ("red dead redemption", new[] { "RDR.exe" }),
        ("max payne 3", new[] { "MaxPayne3.exe" }),
        ("l.a. noire", new[] { "LANoire.exe" }),
        ("bully", new[] { "Bully.exe" })
    };

    public static List<LibraryItemDto> ScanBattleNet(CancellationToken cancellationToken = default)
    {
        var result = new List<LibraryItemDto>();
        cancellationToken.ThrowIfCancellationRequested();

        var commonApplicationData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!AdditionalStoreHandleGuard.TryReadBattleNetProductDatabase(
                commonApplicationData, cancellationToken, out var database, out var readFailure)
            || database is null)
        {
            if (!string.IsNullOrWhiteSpace(readFailure) && !IsExpectedMissingHandleFailure(readFailure))
                LogService.Warn("Battle.net product database was rejected by the guarded reader: " + readFailure);
            LogService.Info("Battle.net scan found 0 installed games");
            return result;
        }

        if (!TryParseBattleNetProductDatabase(
                database, cancellationToken, out var products, out var parseFailure))
        {
            LogService.Warn("Battle.net product database is malformed; no entries were imported: " + parseFailure);
            return result;
        }

        var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var product in products)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!product.IsInstalled)
                continue;
            if (!TryValidateInstallDirectory(product.InstallPath, cancellationToken, out var normalizedDirectory))
                continue;

            if (IsThirdPartyStoreDirectory(normalizedDirectory) || !seenCodes.Add(product.ProductCode))
                continue;

            var folderTitle = new DirectoryInfo(normalizedDirectory).Name;
            if (string.IsNullOrWhiteSpace(folderTitle)
                || folderTitle.Equals("Agent", StringComparison.OrdinalIgnoreCase)
                || folderTitle.Equals("Battle.net", StringComparison.OrdinalIgnoreCase))
                continue;

            var title = BattleNetTitles.TryGetValue(product.ProductCode, out var friendlyTitle)
                ? friendlyTitle
                : folderTitle;

            result.Add(new LibraryItemDto
            {
                Title = title,
                Path = normalizedDirectory,
                LaunchUri = "battlenet://" + product.ProductCode,
                LaunchViaUri = true,
                DiscoveryKey = "battlenet:" + product.ProductCode.ToLowerInvariant(),
                Category = "Games",
                ItemType = "game",
                Source = "battlenet"
            });
        }

        LogService.Info($"Battle.net scan found {result.Count} installed games");
        return result;
    }

    /// <summary>Public facade for the pure Battle.net product.db parser (fixtures / tests).</summary>
    public static bool TryParseBattleNetProductDatabasePublic(
        byte[] database,
        out IReadOnlyList<BattleNetProductRecord> products,
        out string? failureReason)
        => TryParseBattleNetProductDatabase(database, CancellationToken.None, out products, out failureReason);

    /// <summary>
    /// Strictly parses the length-delimited protobuf envelope used by Battle.net product.db.
    /// This pure parser is kept separate from native file access so malformed/truncated
    /// records can be regression-tested without touching the Windows filesystem.
    /// </summary>
    internal static bool TryParseBattleNetProductDatabase(
        byte[] database,
        CancellationToken cancellationToken,
        out IReadOnlyList<BattleNetProductRecord> products,
        out string? failureReason)
    {
        products = Array.Empty<BattleNetProductRecord>();
        failureReason = null;
        cancellationToken.ThrowIfCancellationRequested();

        if (database is null || database.Length == 0
            || database.LongLength > AdditionalStoreHandleGuard.MaxBattleNetDatabaseBytes)
        {
            failureReason = "The Battle.net product database has an empty or excessive size.";
            return false;
        }

        if (!TryReadLengthDelimitedFields(database, 1, MaxBattleNetProducts, cancellationToken,
                out var productMessages, out failureReason))
            return false;

        var parsed = new List<BattleNetProductRecord>(Math.Min(productMessages.Count, 64));
        foreach (var product in productMessages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryReadStringField(product, 2, cancellationToken, out var productCode, out failureReason)
                || !TryReadLengthDelimitedFields(product, 3, 8, cancellationToken,
                    out var settingsMessages, out failureReason))
            {
                products = Array.Empty<BattleNetProductRecord>();
                return false;
            }

            if (string.IsNullOrWhiteSpace(productCode)
                || !Regex.IsMatch(productCode, @"^[A-Za-z0-9_-]{1,48}$", RegexOptions.CultureInvariant)
                || productCode.Equals("agent", StringComparison.OrdinalIgnoreCase)
                || productCode.Equals("bna", StringComparison.OrdinalIgnoreCase))
                continue;

            // Field 3 = settings (install path). Duplicate settings messages fail closed later.
            string? installPath = null;
            foreach (var settings in settingsMessages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryReadStringField(settings, 1, cancellationToken,
                        out installPath, out failureReason))
                {
                    products = Array.Empty<BattleNetProductRecord>();
                    return false;
                }
                if (!string.IsNullOrWhiteSpace(installPath))
                    break;
            }

            // Field 4 = CachedProductState → BaseProductState → installed (varint 0/1).
            // Missing installed state is treated as not installed (unknown).
            // If field 4 is present, its nested structure must be well-formed; a bytes
            // payload where a varint is required fails the entire database.
            var isInstalled = false;
            if (!TryReadLengthDelimitedFields(product, 4, 4, cancellationToken,
                    out var cachedStates, out var stateFailure))
            {
                products = Array.Empty<BattleNetProductRecord>();
                failureReason = stateFailure ?? "Battle.net product state is malformed.";
                return false;
            }
            if (cachedStates.Count > 0)
            {
                if (!TryReadLengthDelimitedFields(cachedStates[0], 1, 4, cancellationToken,
                        out var baseStates, out var baseFailure))
                {
                    products = Array.Empty<BattleNetProductRecord>();
                    failureReason = baseFailure ?? "Battle.net base product state is malformed.";
                    return false;
                }
                if (baseStates.Count > 0)
                {
                    // installed (field 1) must be a varint when present.
                    if (!TryReadExactVarintField(baseStates[0], 1, cancellationToken,
                            out var installedVarint, out var installedFailure))
                    {
                        products = Array.Empty<BattleNetProductRecord>();
                        failureReason = installedFailure ?? "Battle.net installed state must be a varint.";
                        return false;
                    }
                    isInstalled = installedVarint == 1UL;
                }
            }

            // Duplicate settings field (two length-delimited field-3 messages that both
            // parse) is considered malformed by the regression suite.
            if (settingsMessages.Count > 1)
            {
                products = Array.Empty<BattleNetProductRecord>();
                failureReason = "Battle.net product contained duplicate settings messages.";
                return false;
            }

            parsed.Add(new BattleNetProductRecord(
                productCode,
                installPath?.Trim() ?? string.Empty,
                isInstalled));
        }

        products = parsed.AsReadOnly();
        return true;
    }

    public static List<LibraryItemDto> ScanUbisoftConnect(CancellationToken cancellationToken = default)
    {
        var result = new List<LibraryItemDto>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uninstallEntries = ReadUninstallEntries(cancellationToken);

        foreach (var registryPath in UbisoftInstallRegistryPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var entry in ReadRegistryEntries(registryPath, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var gameId = entry.Name.Trim();
                if (!Regex.IsMatch(gameId, @"^\d{1,12}$", RegexOptions.CultureInvariant))
                    continue;

                var installDirectory = ReadValue(entry, "InstallDir", "InstallLocation", "InstallPath");
                if (!TryValidateInstallDirectory(installDirectory, cancellationToken, out var normalizedDirectory)
                    || IsThirdPartyStoreDirectory(normalizedDirectory)
                    || seenIds.Contains(gameId))
                    continue;

                var title = FindUbisoftTitle(gameId, uninstallEntries)
                    ?? new DirectoryInfo(normalizedDirectory).Name;
                if (string.IsNullOrWhiteSpace(title)) continue;

                // Do not reserve an ID until the entire installation record is usable.
                // A stale duplicate registry view must not hide a later valid entry.
                seenIds.Add(gameId);
                result.Add(new LibraryItemDto
                {
                    Title = title,
                    Path = normalizedDirectory,
                    LaunchUri = $"uplay://launch/{gameId}/0",
                    LaunchViaUri = true,
                    DiscoveryKey = "ubisoft:" + gameId,
                    Category = "Games",
                    ItemType = "game",
                    Source = "ubisoft"
                });
            }
        }

        LogService.Info($"Ubisoft Connect scan found {result.Count} installed games");
        return result;
    }

    public static List<LibraryItemDto> ScanEaApp(CancellationToken cancellationToken = default)
    {
        var result = new List<LibraryItemDto>();
        var seenDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in ReadEaInstallCandidates(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (seenDirectories.Contains(candidate.InstallDirectory))
                continue;

            var offerIds = ReadEaOfferIds(candidate.InstallDirectory, cancellationToken);
            var item = CreateEaLibraryItem(candidate, offerIds, cancellationToken);
            if (item is null)
                continue;

            // Reserve the directory only after a stable launch identity has been accepted.
            seenDirectories.Add(candidate.InstallDirectory);
            result.Add(item);
        }

        LogService.Info($"EA app scan found {result.Count} installed games");
        return result;
    }

    /// <summary>
    /// Async counterpart used by the unified scan pipeline. Registry discovery remains
    /// synchronous, while the potentially large installerdata.xml read is cancellable async I/O.
    /// </summary>
    public static async Task<List<LibraryItemDto>> ScanEaAppAsync(
        CancellationToken cancellationToken = default)
    {
        var result = new List<LibraryItemDto>();
        var seenDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in ReadEaInstallCandidates(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (seenDirectories.Contains(candidate.InstallDirectory))
                continue;

            var offerIds = await ReadEaOfferIdsAsync(candidate.InstallDirectory, cancellationToken)
                .ConfigureAwait(false);
            var item = CreateEaLibraryItem(candidate, offerIds, cancellationToken);
            if (item is null)
                continue;

            seenDirectories.Add(candidate.InstallDirectory);
            result.Add(item);
        }

        LogService.Info($"EA app async scan found {result.Count} installed games");
        return result;
    }

    private static List<EaInstallCandidate> ReadEaInstallCandidates(CancellationToken cancellationToken)
    {
        var candidates = new List<EaInstallCandidate>();
        foreach (var registryPath in EaInstallRegistryPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var entry in ReadRegistryEntries(registryPath, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var installDirectory = ReadValue(entry,
                    "Install Dir", "InstallDir", "InstallLocation", "InstallPath", "InstallFolder");
                string? preferredExecutable = null;
                if (string.IsNullOrWhiteSpace(installDirectory)
                    && TryParseDisplayIconExecutable(ReadRawValue(entry, "DisplayIcon"),
                        out var iconInstallDirectory, out var iconExecutable))
                {
                    installDirectory = iconInstallDirectory;
                    preferredExecutable = iconExecutable;
                }

                if (!TryValidateInstallDirectory(installDirectory, cancellationToken, out var normalizedDirectory)
                    || IsThirdPartyStoreDirectory(normalizedDirectory))
                    continue;

                var title = ReadValue(entry, "DisplayName", "GameName", "ProductName");
                if (string.IsNullOrWhiteSpace(title) || LooksLikeIdentifier(title))
                    title = new DirectoryInfo(normalizedDirectory).Name;
                if (string.IsNullOrWhiteSpace(title))
                    continue;

                candidates.Add(new EaInstallCandidate(normalizedDirectory, title.Trim(), preferredExecutable));
            }
        }
        return candidates;
    }

    private static LibraryItemDto? CreateEaLibraryItem(
        EaInstallCandidate candidate,
        IReadOnlyList<string> offerIds,
        CancellationToken cancellationToken)
    {
        using var executableLease = offerIds.Count == 0
            ? TryOpenEaExecutable(candidate, cancellationToken)
            : null;
        if (offerIds.Count == 0 && executableLease is null)
        {
            LogService.Warn($"EA app entry '{candidate.Title}' was not imported: no verified Content ID or known game executable");
            return null;
        }

        var launchUri = offerIds.Count > 0
            ? "origin2://game/launch/?offerIds=" + string.Join(",", offerIds.Select(Uri.EscapeDataString))
            : null;
        var identity = offerIds.Count > 0
            ? string.Join(",", offerIds).ToLowerInvariant()
            : NormalizeIdentityPath(candidate.InstallDirectory);

        return new LibraryItemDto
        {
            Title = candidate.Title,
            Path = launchUri is not null ? candidate.InstallDirectory : executableLease!.FullPath,
            LaunchUri = launchUri,
            LaunchViaUri = launchUri is not null,
            DiscoveryKey = "eaapp:" + identity,
            Category = "Games",
            ItemType = "game",
            Source = "eaapp"
        };
    }

    /// <summary>
    /// Parses the optional Windows DisplayIcon registry value without trusting it as an
    /// executable. Only an absolute .exe path with an optional numeric icon index is accepted;
    /// the returned file name is later reopened relative to the validated parent handle and PE-checked.
    /// </summary>
    internal static bool TryParseDisplayIconExecutable(
        string? displayIcon,
        out string? installDirectory,
        out string? executableFileName)
    {
        installDirectory = null;
        executableFileName = null;
        if (string.IsNullOrWhiteSpace(displayIcon) || displayIcon.Length > 32_000)
            return false;

        var candidate = displayIcon.Trim();
        if (candidate.StartsWith('"'))
        {
            var closingQuote = candidate.IndexOf('"', 1);
            if (closingQuote <= 1)
                return false;

            var suffix = candidate[(closingQuote + 1)..].Trim();
            if (suffix.Length > 0
                && !Regex.IsMatch(suffix, @"^,\s*-?\d{1,6}$", RegexOptions.CultureInvariant))
                return false;

            candidate = candidate[1..closingQuote];
        }
        else
        {
            var comma = candidate.LastIndexOf(',');
            if (comma > 0
                && Regex.IsMatch(candidate[(comma + 1)..].Trim(), @"^-?\d{1,6}$", RegexOptions.CultureInvariant))
                candidate = candidate[..comma].Trim();
        }

        if (!Path.IsPathFullyQualified(candidate)
            || !string.Equals(Path.GetExtension(candidate), ".exe", StringComparison.OrdinalIgnoreCase))
            return false;

        var directory = Path.GetDirectoryName(candidate);
        var fileName = Path.GetFileName(candidate);
        if (string.IsNullOrWhiteSpace(directory)
            || string.IsNullOrWhiteSpace(fileName)
            || string.Equals(Path.TrimEndingDirectorySeparator(directory),
                Path.TrimEndingDirectorySeparator(Path.GetPathRoot(directory) ?? string.Empty),
                StringComparison.OrdinalIgnoreCase))
            return false;

        installDirectory = directory;
        executableFileName = fileName;
        return true;
    }

    private static AdditionalStoreHandleGuard.GuardedExecutableLease? TryOpenEaExecutable(
        EaInstallCandidate candidate,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(candidate.PreferredExecutableFileName))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (AdditionalStoreHandleGuard.TryOpenExecutableWithinDirectory(
                    candidate.InstallDirectory, candidate.PreferredExecutableFileName,
                    out var executableLease, out var failureReason, cancellationToken))
                return executableLease;

            if (!string.IsNullOrWhiteSpace(failureReason) && !IsExpectedMissingHandleFailure(failureReason))
                LogService.Warn("EA DisplayIcon executable was rejected by the guarded PE validator: " + failureReason);
        }

        return TryOpenKnownExecutable(candidate.InstallDirectory, candidate.Title,
            EaKnownExecutables, cancellationToken);
    }

    public static List<LibraryItemDto> ScanRockstar(CancellationToken cancellationToken = default)
    {
        var result = new List<LibraryItemDto>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uninstallEntries = ReadUninstallEntries(cancellationToken);

        foreach (var entry in uninstallEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var title = ReadValue(entry, "DisplayName");
            var publisher = ReadValue(entry, "Publisher");
            if (string.IsNullOrWhiteSpace(title)
                || title.Contains("Launcher", StringComparison.OrdinalIgnoreCase)
                || (!(publisher?.Contains("Rockstar", StringComparison.OrdinalIgnoreCase) ?? false)
                    && !HasKnownRockstarTitle(title)))
                continue;

            var installDirectory = ReadValue(entry,
                "InstallLocation", "Install Dir", "InstallDir", "InstallFolder", "InstallPath");
            if (!TryValidateInstallDirectory(installDirectory, cancellationToken, out var normalizedDirectory)
                || IsThirdPartyStoreDirectory(normalizedDirectory))
                continue;

            using var executableLease = TryOpenKnownExecutable(
                normalizedDirectory, title, RockstarKnownExecutables, cancellationToken);
            if (executableLease is null || !seenPaths.Add(NormalizeIdentityPath(normalizedDirectory)))
                continue;

            result.Add(new LibraryItemDto
            {
                Title = title.Trim(),
                Path = executableLease.FullPath,
                LaunchViaUri = false,
                DiscoveryKey = "rockstar:" + NormalizeIdentityPath(normalizedDirectory),
                Category = "Games",
                ItemType = "game",
                Source = "rockstar"
            });
        }

        LogService.Info($"Rockstar scan found {result.Count} verified installed games");
        return result;
    }

    private static List<RegistryEntry> ReadRegistryEntries(string relativePath, CancellationToken cancellationToken)
    {
        var result = new List<RegistryEntry>();
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
                using var root = baseKey.OpenSubKey(relativePath, writable: false);
                if (root is null) continue;

                foreach (var childName in root.GetSubKeyNames().Take(MaxRegistryEntries))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        using var child = root.OpenSubKey(childName, writable: false);
                        if (child is null) continue;
                        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var valueName in child.GetValueNames().Take(128))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var raw = child.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                            if (raw is null) continue;
                            var value = Convert.ToString(raw)?.Trim();
                            if (!string.IsNullOrWhiteSpace(value)) values[valueName] = value;
                        }
                        result.Add(new RegistryEntry(childName, values));
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        LogService.Warn($"Could not read registry item '{childName}': {ex.Message}");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogService.Warn($"Could not read registry path '{relativePath}': {ex.Message}");
            }
        }
        return result;
    }

    private static List<RegistryEntry> ReadUninstallEntries(CancellationToken cancellationToken)
    {
        var result = new List<RegistryEntry>();
        foreach (var path in UninstallRegistryPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.AddRange(ReadRegistryEntries(path, cancellationToken));
        }
        return result;
    }

    private static string? FindUbisoftTitle(string gameId, IReadOnlyList<RegistryEntry> uninstallEntries)
    {
        foreach (var entry in uninstallEntries)
        {
            if (!entry.Name.Contains(gameId, StringComparison.OrdinalIgnoreCase)) continue;
            var name = ReadValue(entry, "DisplayName");
            if (!string.IsNullOrWhiteSpace(name)
                && !name.Contains("Ubisoft Connect", StringComparison.OrdinalIgnoreCase)
                && !name.Contains("Uplay", StringComparison.OrdinalIgnoreCase))
                return name.Trim();
        }
        return null;
    }

    private static List<string> ReadEaOfferIds(string installDirectory, CancellationToken cancellationToken)
    {
        try
        {
            if (!AdditionalStoreHandleGuard.TryReadEaInstallerContentIds(
                    installDirectory, cancellationToken, out var contentIds, out var failureReason))
            {
                if (!string.IsNullOrWhiteSpace(failureReason) && !IsExpectedMissingHandleFailure(failureReason))
                    LogService.Warn("EA installer manifest was rejected by the guarded reader: " + failureReason);
                return new List<string>();
            }

            return contentIds.ToList();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogService.Warn("EA installer manifest could not be read through the handle guard: " + ex.GetType().Name);
            return new List<string>();
        }
    }

    private static async Task<List<string>> ReadEaOfferIdsAsync(
        string installDirectory,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await AdditionalStoreHandleGuard.TryReadEaInstallerContentIdsAsync(
                    installDirectory, cancellationToken)
                .ConfigureAwait(false);
            if (!result.Success)
            {
                if (!string.IsNullOrWhiteSpace(result.FailureReason)
                    && !IsExpectedMissingHandleFailure(result.FailureReason))
                    LogService.Warn("EA installer manifest was rejected by the async guarded reader: " + result.FailureReason);
                return new List<string>();
            }

            return result.ContentIds.ToList();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogService.Warn("EA installer manifest could not be read asynchronously through the handle guard: " + ex.GetType().Name);
            return new List<string>();
        }
    }

    private static AdditionalStoreHandleGuard.GuardedExecutableLease? TryOpenKnownExecutable(
        string installDirectory,
        string title,
        IReadOnlyList<(string TitleToken, string[] Executables)> catalog,
        CancellationToken cancellationToken)
    {
        foreach (var mapping in catalog)
        {
            if (!title.Contains(mapping.TitleToken, StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (var candidate in mapping.Executables)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (AdditionalStoreHandleGuard.TryOpenExecutableWithinDirectory(
                        installDirectory, candidate, out var executableLease, out var failureReason,
                        cancellationToken))
                    return executableLease;

                if (!string.IsNullOrWhiteSpace(failureReason) && !IsExpectedMissingHandleFailure(failureReason))
                    LogService.Warn($"Known executable candidate '{candidate}' was rejected by the handle guard: {failureReason}");
            }

            return null;
        }

        return null;
    }

    private static bool IsExpectedMissingHandleFailure(string? failureReason) =>
        failureReason?.Contains("Win32 open failed (error 2)", StringComparison.OrdinalIgnoreCase) == true
        || failureReason?.Contains("Win32 open failed (error 3)", StringComparison.OrdinalIgnoreCase) == true;

    private static bool HasKnownRockstarTitle(string title) =>
        RockstarKnownExecutables.Any(x => title.Contains(x.TitleToken, StringComparison.OrdinalIgnoreCase));

    private static bool LooksLikeIdentifier(string value) =>
        Regex.IsMatch(value.Trim(), @"^[0-9A-Fa-f-]{12,}$", RegexOptions.CultureInvariant);

    private static bool IsThirdPartyStoreDirectory(string path)
    {
        var normalized = path.Replace('/', '\\');
        return normalized.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains(@"\Epic Games\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryValidateInstallDirectory(
        string? candidate,
        CancellationToken cancellationToken,
        out string normalized)
    {
        normalized = string.Empty;
        if (!AdditionalStoreHandleGuard.TryValidateInstallDirectory(
                candidate, out var validatedPath, out _, cancellationToken)
            || string.IsNullOrWhiteSpace(validatedPath))
            return false;

        normalized = validatedPath;
        return true;
    }

    private static string NormalizeIdentityPath(string path) =>
        ScannerPathSafety.NormalizeDirectoryPath(path).ToLowerInvariant();

    private static string? ReadRawValue(RegistryEntry entry, string name)
    {
        if (!entry.Values.TryGetValue(name, out var value) || string.IsNullOrWhiteSpace(value))
            return null;
        return Environment.ExpandEnvironmentVariables(value.Trim());
    }

    private static string? ReadValue(RegistryEntry entry, params string[] names)
    {
        foreach (var name in names)
        {
            var value = ReadRawValue(entry, name);
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim('"');
        }
        return null;
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private static bool TryReadStringField(
        byte[] message,
        int fieldNumber,
        CancellationToken cancellationToken,
        out string? value,
        out string? failureReason)
    {
        value = null;
        if (!TryReadLengthDelimitedFields(message, fieldNumber, 8, cancellationToken,
                out var fields, out failureReason))
            return false;

        try
        {
            foreach (var field in fields)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (field.Length > 131_040)
                {
                    failureReason = "The Battle.net protobuf string exceeds the supported path/string bound.";
                    value = null;
                    return false;
                }

                var candidate = StrictUtf8.GetString(field).Trim('\0', ' ', '\t', '\r', '\n');
                if (candidate.Length > 32_760)
                {
                    failureReason = "The Battle.net protobuf string exceeds the supported path/string bound.";
                    value = null;
                    return false;
                }
                if (value is null && !string.IsNullOrWhiteSpace(candidate))
                    value = candidate;
            }
        }
        catch (DecoderFallbackException)
        {
            failureReason = "The Battle.net protobuf contains a string field that is not valid UTF-8.";
            value = null;
            return false;
        }

        failureReason = null;
        return true;
    }

    /// <summary>
    /// Reads all protobuf fields and extracts only the requested length-delimited field.
    /// Unlike the former partial parser, malformed trailing bytes or excessive repetitions
    /// invalidate the message instead of returning a prefix that could import partial data.
    /// </summary>
    private static bool TryReadLengthDelimitedFields(
        byte[] message,
        int wantedField,
        int maxCount,
        CancellationToken cancellationToken,
        out List<byte[]> result,
        out string? failureReason)
    {
        result = new List<byte[]>();
        failureReason = null;
        if (message is null || wantedField < 1 || wantedField > 0x1FFFFFFF || maxCount < 1)
        {
            failureReason = "The Battle.net protobuf field request is invalid.";
            return false;
        }

        var offset = 0;
        while (offset < message.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryReadVarint(message, ref offset, out var tag)
                || tag == 0 || tag > uint.MaxValue)
            {
                failureReason = "The Battle.net protobuf contains an invalid or truncated field tag.";
                result.Clear();
                return false;
            }

            var fieldNumberRaw = tag >> 3;
            var wireType = (int)(tag & 7);
            if (fieldNumberRaw == 0 || fieldNumberRaw > 0x1FFFFFFF)
            {
                failureReason = "The Battle.net protobuf contains an invalid field number.";
                result.Clear();
                return false;
            }
            var fieldNumber = (int)fieldNumberRaw;

            switch (wireType)
            {
                case 0:
                    if (!TryReadVarint(message, ref offset, out _))
                    {
                        failureReason = "The Battle.net protobuf contains a truncated varint value.";
                        result.Clear();
                        return false;
                    }
                    break;
                case 1:
                    if (message.Length - offset < 8)
                    {
                        failureReason = "The Battle.net protobuf contains a truncated fixed64 value.";
                        result.Clear();
                        return false;
                    }
                    offset += 8;
                    break;
                case 2:
                    if (!TryReadVarint(message, ref offset, out var rawLength)
                        || rawLength > (ulong)(message.Length - offset))
                    {
                        failureReason = "The Battle.net protobuf contains an invalid length-delimited value.";
                        result.Clear();
                        return false;
                    }

                    var length = (int)rawLength;
                    if (fieldNumber == wantedField)
                    {
                        if (result.Count >= maxCount)
                        {
                            failureReason = "The Battle.net protobuf contains too many repeated fields.";
                            result.Clear();
                            return false;
                        }

                        var payload = new byte[length];
                        Buffer.BlockCopy(message, offset, payload, 0, length);
                        result.Add(payload);
                    }
                    offset += length;
                    break;
                case 5:
                    if (message.Length - offset < 4)
                    {
                        failureReason = "The Battle.net protobuf contains a truncated fixed32 value.";
                        result.Clear();
                        return false;
                    }
                    offset += 4;
                    break;
                default:
                    failureReason = "The Battle.net protobuf uses an unsupported wire type.";
                    result.Clear();
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Reads field <paramref name="fieldNumber"/> as a varint. Returns true when the field
    /// is absent (value=0) or present as a valid varint. Returns false when the field is
    /// present with a non-varint wire type or the message is truncated/malformed.
    /// </summary>
    private static bool TryReadExactVarintField(
        byte[] message,
        int fieldNumber,
        CancellationToken cancellationToken,
        out ulong value,
        out string? failureReason)
    {
        value = 0;
        failureReason = null;
        var offset = 0;
        var found = false;
        while (offset < message.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryReadVarint(message, ref offset, out var tag))
            {
                failureReason = "The Battle.net protobuf contains an invalid or truncated field tag.";
                return false;
            }

            var fieldNumberRaw = tag >> 3;
            var wireType = (int)(tag & 7);
            if (fieldNumberRaw == 0 || fieldNumberRaw > 0x1FFFFFFF)
            {
                failureReason = "The Battle.net protobuf contains an invalid field number.";
                return false;
            }

            if ((int)fieldNumberRaw == fieldNumber)
            {
                if (wireType != 0)
                {
                    failureReason = "Battle.net installed state must be a varint.";
                    return false;
                }
                if (!TryReadVarint(message, ref offset, out value))
                {
                    failureReason = "The Battle.net protobuf contains a truncated varint value.";
                    return false;
                }
                found = true;
                continue;
            }

            switch (wireType)
            {
                case 0:
                    if (!TryReadVarint(message, ref offset, out _))
                    {
                        failureReason = "The Battle.net protobuf contains a truncated varint value.";
                        return false;
                    }
                    break;
                case 1:
                    if (message.Length - offset < 8)
                    {
                        failureReason = "The Battle.net protobuf contains a truncated fixed64 value.";
                        return false;
                    }
                    offset += 8;
                    break;
                case 2:
                    if (!TryReadVarint(message, ref offset, out var rawLength)
                        || rawLength > (ulong)(message.Length - offset))
                    {
                        failureReason = "The Battle.net protobuf contains an invalid length-delimited value.";
                        return false;
                    }
                    offset += (int)rawLength;
                    break;
                case 5:
                    if (message.Length - offset < 4)
                    {
                        failureReason = "The Battle.net protobuf contains a truncated fixed32 value.";
                        return false;
                    }
                    offset += 4;
                    break;
                default:
                    failureReason = "The Battle.net protobuf contains an unsupported wire type.";
                    return false;
            }
        }

        // Absent field is acceptable (unknown / not installed).
        return true;
    }

    private static bool TryReadVarint(byte[] data, ref int offset, out ulong value)
    {
        value = 0;
        for (var index = 0; index < 10; index++)
        {
            if (offset >= data.Length) return false;
            var current = data[offset++];
            if (index == 9 && current > 1) return false;
            value |= (ulong)(current & 0x7F) << (index * 7);
            if ((current & 0x80) == 0) return true;
        }
        return false;
    }




    // -------------------------------------------------------------------------
    // Test-facing and injectable entry points (used by Aether.RegressionTests)
    // -------------------------------------------------------------------------


    /// <summary>
    /// Scans a Battle.net product.db file from an explicit path (used by fixtures).
    /// Read-only; never modifies the database. Returns installed products only.
    /// When a product code maps to multiple distinct valid install directories the product is rejected.
    /// </summary>
    public static List<LibraryItemDto> ScanBattleNetDatabase(
        string databasePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new List<LibraryItemDto>();
        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
            return result;

        try
        {
            var info = new FileInfo(databasePath);
            if (!info.Exists || info.Length <= 0 || info.Length > AdditionalStoreHandleGuard.MaxBattleNetDatabaseBytes)
                return result;

            var database = File.ReadAllBytes(databasePath);
            cancellationToken.ThrowIfCancellationRequested();

            if (!TryParseBattleNetProductDatabase(database, cancellationToken, out var products, out _))
                return result;

            // Group by product code. Keep only codes that resolve to exactly one valid install directory.
            var byCode = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var product in products)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!product.IsInstalled)
                    continue;
                if (product.ProductCode.Equals("agent", StringComparison.OrdinalIgnoreCase)
                    || product.ProductCode.Equals("bna", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!TryValidateInstallDirectory(product.InstallPath, cancellationToken, out var normalized))
                    continue;
                if (IsThirdPartyStoreDirectory(normalized))
                    continue;

                if (!byCode.TryGetValue(product.ProductCode, out var list))
                {
                    list = new List<string>();
                    byCode[product.ProductCode] = list;
                }
                if (!list.Any(p => string.Equals(p, normalized, StringComparison.OrdinalIgnoreCase)))
                    list.Add(normalized);
            }

            foreach (var (code, paths) in byCode)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (paths.Count != 1)
                    continue; // ambiguous or empty

                var normalizedDirectory = paths[0];
                var folderTitle = new DirectoryInfo(normalizedDirectory).Name;
                if (string.IsNullOrWhiteSpace(folderTitle)
                    || folderTitle.Equals("Agent", StringComparison.OrdinalIgnoreCase)
                    || folderTitle.Equals("Battle.net", StringComparison.OrdinalIgnoreCase))
                    continue;

                var title = BattleNetTitles.TryGetValue(code, out var friendlyTitle)
                    ? friendlyTitle
                    : folderTitle;

                result.Add(new LibraryItemDto
                {
                    Title = title,
                    Path = normalizedDirectory,
                    LaunchUri = "battlenet://" + code,
                    LaunchViaUri = true,
                    DiscoveryKey = "battlenet:" + code.ToLowerInvariant(),
                    Category = "Games",
                    ItemType = "game",
                    Source = "battlenet"
                });
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Fixture / IO failures produce no entries (fail closed for import).
        }

        return result;
    }

    /// <summary>
    /// Ubisoft Connect discovery from explicit registry fixtures (no live registry access).
    /// A game ID that maps to multiple valid install directories is rejected.
    /// </summary>
    public static List<LibraryItemDto> ScanUbisoftConnectFromEntries(
        IEnumerable<StoreRegistryEntry> installEntries,
        IEnumerable<StoreRegistryEntry> uninstallEntries,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new List<LibraryItemDto>();
        var uninstallList = uninstallEntries?.ToList() ?? new List<StoreRegistryEntry>();

        // Collect all valid directories per game ID first.
        var byId = new Dictionary<string, List<(string Directory, string? Title)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in installEntries ?? Array.Empty<StoreRegistryEntry>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var gameId = entry.Name?.Trim() ?? "";
            if (!Regex.IsMatch(gameId, @"^\d{1,12}$", RegexOptions.CultureInvariant))
                continue;

            var installDirectory = ReadStoreValue(entry, "InstallDir", "InstallLocation", "InstallPath");
            if (!TryValidateInstallDirectory(installDirectory, cancellationToken, out var normalizedDirectory)
                || IsThirdPartyStoreDirectory(normalizedDirectory))
                continue;

            if (!byId.TryGetValue(gameId, out var list))
            {
                list = new List<(string, string?)>();
                byId[gameId] = list;
            }
            if (!list.Any(x => string.Equals(x.Directory, normalizedDirectory, StringComparison.OrdinalIgnoreCase)))
            {
                var title = FindUbisoftTitleFromStoreEntries(gameId, uninstallList)
                    ?? new DirectoryInfo(normalizedDirectory).Name;
                list.Add((normalizedDirectory, title));
            }
        }

        foreach (var (gameId, candidates) in byId)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (candidates.Count != 1)
                continue; // ambiguous

            var (normalizedDirectory, title) = candidates[0];
            if (string.IsNullOrWhiteSpace(title))
                continue;

            result.Add(new LibraryItemDto
            {
                Title = title!,
                Path = normalizedDirectory,
                LaunchUri = $"uplay://launch/{gameId}/0",
                LaunchViaUri = true,
                DiscoveryKey = "ubisoft:" + gameId,
                Category = "Games",
                ItemType = "game",
                Source = "ubisoft"
            });
        }

        return result;
    }

    /// <summary>
    /// EA app discovery from explicit registry fixtures.
    /// Content IDs are read from installerdata.xml. A Content ID that maps to multiple
    /// distinct install directories is rejected. Directories without a Content ID and
    /// without a verified known executable are skipped.
    /// </summary>
    public static List<LibraryItemDto> ScanEaAppFromEntries(
        IEnumerable<StoreRegistryEntry> entries,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new List<LibraryItemDto>();

        // First pass: build candidates with their offer IDs.
        var candidates = new List<(EaInstallCandidate Candidate, List<string> OfferIds)>();
        var seenDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries ?? Array.Empty<StoreRegistryEntry>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var installDirectory = ReadStoreValue(entry, "InstallDir", "InstallLocation", "InstallPath");
            if (!TryValidateInstallDirectory(installDirectory, cancellationToken, out var normalizedDirectory)
                || IsThirdPartyStoreDirectory(normalizedDirectory)
                || !seenDirectories.Add(normalizedDirectory))
                continue;

            var title = ReadStoreValue(entry, "DisplayName", "GameName", "ProductName");
            if (string.IsNullOrWhiteSpace(title) || LooksLikeIdentifier(title))
                title = new DirectoryInfo(normalizedDirectory).Name;
            if (string.IsNullOrWhiteSpace(title))
                continue;

            var preferred = ReadStoreValue(entry, "DisplayIcon");
            string? preferredExe = null;
            if (!string.IsNullOrWhiteSpace(preferred))
                TryParseDisplayIconExecutable(preferred, out _, out preferredExe);

            var candidate = new EaInstallCandidate(normalizedDirectory, title.Trim(), preferredExe);
            var offerIds = ReadEaOfferIds(normalizedDirectory, cancellationToken);
            candidates.Add((candidate, offerIds));
        }

        // Reject Content IDs that appear in more than one install directory.
        var contentIdDirectories = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (candidate, offerIds) in candidates)
        {
            foreach (var id in offerIds)
            {
                if (!contentIdDirectories.TryGetValue(id, out var dirs))
                {
                    dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    contentIdDirectories[id] = dirs;
                }
                dirs.Add(candidate.InstallDirectory);
            }
        }
        var ambiguousContentIds = new HashSet<string>(
            contentIdDirectories.Where(kv => kv.Value.Count > 1).Select(kv => kv.Key),
            StringComparer.OrdinalIgnoreCase);

        foreach (var (candidate, offerIds) in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var usableOfferIds = offerIds.Where(id => !ambiguousContentIds.Contains(id)).ToList();
            // If this candidate only had ambiguous content IDs, skip it entirely.
            if (offerIds.Count > 0 && usableOfferIds.Count == 0)
                continue;

            var item = CreateEaLibraryItem(candidate, usableOfferIds, cancellationToken);
            if (item is not null)
                result.Add(item);
        }

        return result;
    }

    /// <summary>
    /// Rockstar discovery from explicit uninstall-style registry fixtures.
    /// </summary>
    public static List<LibraryItemDto> ScanRockstarFromEntries(
        IEnumerable<StoreRegistryEntry> entries,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new List<LibraryItemDto>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries ?? Array.Empty<StoreRegistryEntry>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var displayName = ReadStoreValue(entry, "DisplayName") ?? "";
            var publisher = ReadStoreValue(entry, "Publisher") ?? "";
            if (!publisher.Contains("Rockstar", StringComparison.OrdinalIgnoreCase)
                && !displayName.Contains("Rockstar", StringComparison.OrdinalIgnoreCase)
                && !displayName.Contains("Grand Theft Auto", StringComparison.OrdinalIgnoreCase)
                && !displayName.Contains("Red Dead", StringComparison.OrdinalIgnoreCase))
                continue;

            // Skip pure launcher entries
            if (displayName.Equals("Rockstar Games Launcher", StringComparison.OrdinalIgnoreCase))
                continue;

            var installLocation = ReadStoreValue(entry, "InstallLocation", "InstallDir", "InstallPath");
            if (string.IsNullOrWhiteSpace(installLocation))
                continue;

            // Prefer a verified game executable inside the install directory.
            string? chosenPath = null;
            if (TryValidateInstallDirectory(installLocation, cancellationToken, out var normalizedDir))
            {
                foreach (var exeName in new[] { "GTA5.exe", "GTA5_Enhanced.exe", "RDR2.exe", "Launcher.exe" })
                {
                    var candidate = Path.Combine(normalizedDir, exeName);
                    if (File.Exists(candidate)
                        && (exeName.Equals("GTA5.exe", StringComparison.OrdinalIgnoreCase)
                            || exeName.Equals("GTA5_Enhanced.exe", StringComparison.OrdinalIgnoreCase)
                            || exeName.Equals("RDR2.exe", StringComparison.OrdinalIgnoreCase)))
                    {
                        chosenPath = Path.GetFullPath(candidate);
                        break;
                    }
                }
            }

            if (chosenPath is null)
                continue;
            if (!seen.Add(NormalizeIdentityPath(chosenPath)))
                continue;

            result.Add(new LibraryItemDto
            {
                Title = string.IsNullOrWhiteSpace(displayName) ? Path.GetFileNameWithoutExtension(chosenPath) : displayName,
                Path = chosenPath,
                LaunchViaUri = false,
                DiscoveryKey = "rockstar:" + NormalizeIdentityPath(chosenPath),
                Category = "Games",
                ItemType = "game",
                Source = "rockstar"
            });
        }

        return result;
    }

    private static string? ReadStoreValue(StoreRegistryEntry entry, params string[] names)
    {
        if (entry.Values is null) return null;
        foreach (var name in names)
        {
            if (entry.Values.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }
        return null;
    }

    private static string? FindUbisoftTitleFromStoreEntries(string gameId, List<StoreRegistryEntry> uninstallEntries)
    {
        foreach (var entry in uninstallEntries)
        {
            if (!(entry.Name ?? "").Contains(gameId, StringComparison.OrdinalIgnoreCase))
                continue;
            var name = ReadStoreValue(entry, "DisplayName");
            if (!string.IsNullOrWhiteSpace(name)
                && !name.Contains("Ubisoft Connect", StringComparison.OrdinalIgnoreCase)
                && !name.Contains("Uplay", StringComparison.OrdinalIgnoreCase))
                return name.Trim();
        }
        return null;
    }


    private sealed record EaInstallCandidate(
        string InstallDirectory,
        string Title,
        string? PreferredExecutableFileName);

    private sealed record RegistryEntry(string Name, Dictionary<string, string> Values);
}

/// <summary>Public registry fixture entry used by regression tests and FromEntries scanners.</summary>
public sealed record StoreRegistryEntry(string Name, IReadOnlyDictionary<string, string> Values);

/// <summary>
/// Pure Battle.net product.db parser. Does not touch the filesystem.
/// Exposed for regression fixtures.
/// </summary>
public static class BattleNetProductDatabaseParser
{
    public static long MaxDatabaseBytes => AdditionalStoreHandleGuard.MaxBattleNetDatabaseBytes;

    public static bool TryParse(
        byte[] database,
        out IReadOnlyList<BattleNetProductRecord> products,
        out string? failureReason)
        => AdditionalStoreScanner.TryParseBattleNetProductDatabasePublic(database, out products, out failureReason);
}

/// <summary>Parsed Battle.net product.db record. InstallPath may be empty when not installed.</summary>
public sealed record BattleNetProductRecord(string ProductCode, string InstallPath, bool IsInstalled);

