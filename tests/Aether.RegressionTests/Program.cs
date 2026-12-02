using System.Buffers.Binary;
using System.Text;
using System.Diagnostics;
using System.Text.Json;
using Aether.SystemLayer;
using Aether.Core;
using Aether.Launcher;
using Aether.Plugins;
using Aether.Services;

internal static class Program
{
    private static int _passed;
    private static int _failed;
    private static string _dataDirectory = string.Empty;

    private static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Aether regression tests require Windows because the application targets WPF.");
            return 2;
        }

        _dataDirectory = Path.Combine(Path.GetTempPath(), "Aether-Regression-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("AETHER_TEST_MODE", "1");
        Environment.SetEnvironmentVariable("AETHER_TEST_DATA_DIRECTORY", _dataDirectory);

        try
        {
            Directory.CreateDirectory(_dataDirectory);
            Run("Fresh install returns defaults", TestFreshInstallDefaults);
            Run("Settings normalization rejects invalid values", TestSettingsNormalization);
            Run("Corrupt primary restores last valid backup", TestBackupRecovery);
            Run("Oversized settings file restores valid backup", TestOversizedSettingsRecovery);
            Run("Newer valid temporary file is recovered", TestNewerTemporaryRecovery);
            Run("Interrupted startup marker is detected and cleared", TestStartupRecoveryMarker);
            Run("Interrupted game sessions recover only the bounded tail", TestInterruptedGameSessionRecovery);
            Run("Game session history is bounded to 200 records", TestGameSessionHistoryLimit);
            Run("Library import fails closed on ambiguous legacy identities", TestAmbiguousLibraryImportIdentity);
            Run("Cross-store merge preserves data and refuses conflicting user metadata", TestCrossStoreMergeSafetyAndReferences);
            Run("Library import repairs exhausted sort-order range without overflow", TestLibraryImportSortOrderOverflow);
            Run("Steam VDF parser reads legacy and modern library folders", TestSteamVdfLibraryFolderFormats);
            Run("Steam VDF parser handles comments, escapes and nested values", TestSteamVdfEscapesAndComments);
            Run("Steam VDF parser rejects malformed and oversized documents", TestSteamVdfRejectsInvalidDocuments);
            Run("Steam scanner discovers fixture libraries and rejects unsafe manifests", TestSteamScannerFixtureDiscovery);
            Run("Steam install directory resolution rejects traversal", TestSteamInstallDirectoryTraversal);
            Run("Epic scanner discovers valid manifests and rejects unsafe entries", TestEpicScannerFixtureDiscovery);
            Run("Epic scanner rejects ambiguous identities and duplicate JSON properties", TestEpicScannerAmbiguousIdentityAndDuplicateProperties);
            Run("Epic scanner preserves UTF-8 BOM manifest compatibility", TestEpicScannerUtf8BomCompatibility);
            Run("Epic scanner rejects reparse-point path escapes", TestEpicScannerRejectsReparsePointEscape);
            Run("Epic scanner rejects reparse-point ancestors of install and manifest roots", TestEpicScannerRejectsReparsePointRootAncestors);
            Run("Scanner path normalization preserves volume roots and enforces containment", TestScannerPathSafety);
            Run("VK Play scanner discovers only unambiguous fixture executables", TestVkPlayScannerFixtureDiscovery);
            Run("Battle.net protobuf parser and scanner reject malformed data and defer deduplication", TestBattleNetProductDatabaseFixtures);
            Run("Additional store adapters scan isolated registry fixtures safely", TestAdditionalStoreFixtureScanning);
            Run("Store scanner failures are isolated and source tags are validated", TestStoreScannerIsolationDiagnostics);
            Run("Store scanner cancellation propagates without becoming a failure", TestStoreScannerCancellation);
            Run("Game process identity rejects PID reuse", TestGameProcessIdentityPidReuse);
            Run("Resource governor throttles only eligible background processes in the current session", TestResourceGovernorEligibility);
            Run("Resource governor leases are bound to the exact process lifetime", TestResourceGovernorProcessLifetime);
            Run("Resource governor recovery journal rejects unsafe identities and priorities", TestResourceGovernorJournalValidation);
            Run("Resource governor opt-in changes are persisted and status remains accurate", TestResourceGovernorOptInLifecycle);
            Run("Concurrent game targets receive exclusive process ownership", TestConcurrentGameProcessOwnership);
            Run("Ambiguous game targets fail closed", TestAmbiguousGameProcessOwnership);
            Run("Previously verified process survives a temporary image-path access failure", TestPreviouslyVerifiedProcessRetention);
            Run("Process lineage resolves verified children and descendants", TestProcessLineageResolver);
            Run("Process lineage rejects reused parent PID and pre-launch children", TestProcessLineageSafetyGuards);
            Run("Process lineage does not traverse ignored helper processes", TestProcessLineageIgnoredHelpers);
            Run("Process lineage handles boundary timestamps, cycles and invalid limits", TestProcessLineageBoundaryInputs);
            Run("Priority boost rejects mismatched process identity and path", TestPriorityBoostIdentityGuards);
            Run("Plugin catalog and app data stay inside the isolated regression directory", TestMalformedPluginCatalogEntry);
            Run("Plugin catalogue rejects unknown execution modes", TestPluginExecutionModeValidation);
            Run("Plugin catalogue async API honors cancellation", TestPluginCatalogAsyncCancellation);
            Run("Plugin toggle rejects traversal IDs without modifying parent files", TestPluginToggleRejectsPathTraversal);
            Run("Plugin toggle async API rejects traversal IDs", TestPluginToggleAsyncRejectsPathTraversal);
            Run("Plugin toggle async API atomically updates a valid manifest", TestPluginToggleAsyncUpdatesValidManifest);
            Run("Plugin assembly path traversal is rejected", TestPluginAssemblyPathTraversal);
            Run("Plugin worker IPC uses bounded versioned frames", TestPluginWorkerProtocolBounds);
            Run("Plugin initialization is asynchronous and shared between callers; isolated workers start and stop", TestPluginInitializationIsShared);
            Run("Log rotation keeps bounded current and rotated files", TestLogRotation);

            Console.WriteLine();
            Console.WriteLine($"Regression tests: passed={_passed}; failed={_failed}");
            return _failed == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Regression test harness failed: " + ex);
            return 3;
        }
        finally
        {
            try
            {
                Environment.SetEnvironmentVariable("AETHER_TEST_MODE", null);
                Environment.SetEnvironmentVariable("AETHER_TEST_DATA_DIRECTORY", null);
                if (Directory.Exists(_dataDirectory)) Directory.Delete(_dataDirectory, recursive: true);
            }
            catch (Exception cleanupError)
            {
                Console.Error.WriteLine("Temporary test data cleanup failed: " + cleanupError.Message);
            }
        }
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine("[PASS] " + name);
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine("[FAIL] " + name + " — " + ex.Message);
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void TestFreshInstallDefaults()
    {
        var settings = SettingsService.Load();
        Assert(settings.ThemeId == "warface", "Expected the first-run theme default.");
        Assert(settings.Library.Count == 0, "A fresh install should not contain library entries.");
        Assert(!settings.OnlyGameModeEnabled, "Only Game mode must be opt-in on a fresh install.");
        Assert(!settings.ResourceGovernorEnabled, "Background process throttling must require explicit opt-in.");
        Assert(Directory.Exists(SettingsService.AppDir), "The isolated data directory was not created.");
        Assert(string.Equals(Path.GetFullPath(SettingsService.AppDir), Path.GetFullPath(_dataDirectory), StringComparison.OrdinalIgnoreCase),
            "SettingsService escaped the isolated regression data directory.");
    }

    private static void TestSettingsNormalization()
    {
        var settings = new AppSettings
        {
            ThemeId = "unknown-theme",
            PerformanceProfile = "turbo",
            UiScale = double.NaN,
            AutoScanIntervalMinutes = 7,
            OnlyGameModeEnabled = true,
            BackgroundProcessRules = new List<BackgroundProcessRuleDto>
            {
                new() { ProcessName = "YandexMusic", ExecutablePath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "YandexMusic.exe")), Action = "BELOWNORMAL" },
                new() { ProcessName = "Duplicate", ExecutablePath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "yandexmusic.exe")), Action = "belownormal" },
                new() { ProcessName = "Invalid", ExecutablePath = "relative.exe", Action = "belownormal" },
                new() { ProcessName = "UnknownAction", ExecutablePath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Unknown.exe")), Action = "raiseToRealtime" }
            },
            Library = new List<LibraryItemDto>
            {
                new() { Id = "duplicate", Title = "One", Category = "Games" },
                new() { Id = "duplicate", Title = "Two", Category = "Games" }
            }
        };

        SettingsService.Save(settings);
        var loaded = SettingsService.Load();
        Assert(loaded.ThemeId == "warface", "Invalid theme was not normalized.");
        Assert(loaded.PerformanceProfile == "normal", "Invalid performance profile was not normalized.");
        Assert(Math.Abs(loaded.UiScale - 1.0) < 0.0001, "NaN UI scale was not normalized.");
        Assert(loaded.AutoScanIntervalMinutes == 30, "Invalid scan interval was not normalized.");
        Assert(loaded.OnlyGameModeEnabled, "Only Game mode preference was not preserved during settings round-trip.");
        Assert(loaded.BackgroundProcessRules.Count == 2,
            "Background rules must normalize duplicate executable paths and discard relative paths.");
        Assert(loaded.BackgroundProcessRules.Single(rule => rule.ProcessName == "UnknownAction").Action == "keep",
            "Unknown background policy actions must fail closed to Keep.");
        Assert(loaded.Library.Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2,
            "Duplicate library IDs were not repaired.");
    }

    private static void TestBackupRecovery()
    {
        SettingsService.Save(new AppSettings { ThemeId = "warface" });
        SettingsService.Save(new AppSettings { ThemeId = "crimson" });
        var primary = Path.Combine(SettingsService.AppDir, "settings.json");
        var backup = primary + ".bak";
        Assert(File.Exists(backup), "Second save did not create a backup.");

        File.WriteAllText(primary, "{ this is not valid JSON", new UTF8Encoding(false));
        var recovered = SettingsService.Load();
        Assert(recovered.ThemeId == "warface", "The previous valid backup was not restored.");
        Assert(File.Exists(primary), "Recovered primary settings file was not recreated.");
        Assert(Directory.EnumerateFiles(SettingsService.AppDir, "settings.json.corrupt-*").Any(),
            "The corrupt primary was not preserved for diagnostics.");
    }

    private static void TestOversizedSettingsRecovery()
    {
        SettingsService.Save(new AppSettings { ThemeId = "warface" });
        SettingsService.Save(new AppSettings { ThemeId = "crimson" });
        var primary = Path.Combine(SettingsService.AppDir, "settings.json");
        using (var stream = new FileStream(primary, FileMode.Create, FileAccess.Write, FileShare.None))
            stream.SetLength((16L * 1024 * 1024) + 1);

        var recovered = SettingsService.Load();
        Assert(recovered.ThemeId == "warface", "The oversized settings file did not fall back to the valid backup.");
        Assert(Directory.EnumerateFiles(SettingsService.AppDir, "settings.json.corrupt-*").Any(),
            "The oversized settings artifact was not preserved.");
    }

    private static void TestNewerTemporaryRecovery()
    {
        var primary = Path.Combine(SettingsService.AppDir, "settings.json");
        var temporary = primary + ".tmp";
        File.WriteAllText(primary, "{\"themeId\":\"warface\"}", new UTF8Encoding(false));
        File.WriteAllText(temporary, "{\"themeId\":\"crimson\"}", new UTF8Encoding(false));
        var now = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(primary, now.AddMinutes(-2));
        File.SetLastWriteTimeUtc(temporary, now);

        var recovered = SettingsService.Load();
        Assert(recovered.ThemeId == "crimson", "The newer valid temporary settings file was not selected.");
        Assert(!File.Exists(temporary), "The recovered temporary file should have been consumed.");
    }

    private static void TestStartupRecoveryMarker()
    {
        var marker = Path.Combine(SettingsService.AppDir, ".startup-in-progress");
        if (File.Exists(marker)) File.Delete(marker);
        Assert(!StartupRecoveryService.BeginStartup(), "A fresh startup was incorrectly marked as interrupted.");
        Assert(File.Exists(marker), "Startup marker was not created.");
        Assert(StartupRecoveryService.BeginStartup(), "A second startup did not detect the previous marker.");
        StartupRecoveryService.MarkCleanShutdown();
        Assert(!File.Exists(marker), "Clean shutdown did not remove the marker.");
    }

    private static void TestInterruptedGameSessionRecovery()
    {
        var itemId = Guid.NewGuid().ToString("N");
        var now = DateTime.UtcNow;
        SettingsService.Save(new AppSettings
        {
            Library = new List<LibraryItemDto>
            {
                new() { Id = itemId, Title = "Recovery Test Game", PlayTimeSeconds = 100 }
            },
            ActiveGameSessions = new List<ActiveGameSessionDto>
            {
                new()
                {
                    Id = Guid.NewGuid().ToString("N"),
                    LibraryItemId = itemId,
                    Title = "Recovery Test Game",
                    Source = "manual",
                    StartedAtUtc = now.AddMinutes(-10),
                    LastCheckpointUtc = now.AddMinutes(-2),
                    AccumulatedSeconds = 500
                }
            }
        });

        var recovered = SettingsService.Load();
        Assert(recovered.ActiveGameSessions.Count == 0, "Recovered active sessions were not closed.");
        var history = recovered.GameSessionHistory.SingleOrDefault(session => session.LibraryItemId == itemId);
        if (history is null) throw new InvalidOperationException("Recovered session was not added to history.");
        Assert(history.Recovered, "Recovered session was not marked as recovered.");
        Assert(history.DurationSeconds == 545,
            "Recovery should add exactly the bounded 45-second checkpoint tail.");
        var item = recovered.Library.Single(entry => entry.Id == itemId);
        Assert(item.PlayTimeSeconds == 145,
            "Library play time should receive exactly the bounded 45-second recovery tail.");
    }

    private static void TestGameSessionHistoryLimit()
    {
        var settings = new AppSettings();
        for (var index = 0; index < 230; index++)
        {
            settings.GameSessionHistory.Add(new GameSessionHistoryDto
            {
                Title = "Game " + index,
                EndedAtUtc = DateTime.UtcNow.AddMinutes(-index),
                DurationSeconds = index
            });
        }

        SettingsService.TrimGameSessionHistory(settings);
        Assert(settings.GameSessionHistory.Count == 200, "History should be capped at 200 entries.");
        Assert(settings.GameSessionHistory.First().Title == "Game 0", "Most recent history entry was not retained first.");
    }


    private static void TestAmbiguousLibraryImportIdentity()
    {
        var library = new List<LibraryItemDto>
        {
            new()
            {
                Id = "steam-a", Title = "The Same Game", Source = "steam",
                Path = @"C:\Games\SameGame-A", Category = "RPG", IsFavorite = true, SortOrder = 0
            },
            new()
            {
                Id = "steam-b", Title = "The Same Game", Source = "steam",
                Path = @"D:\Games\SameGame-B", Category = "Strategy", IsHidden = true, SortOrder = 1
            }
        };

        var summary = GameLibraryScanner.ImportInto(library, new[]
        {
            new LibraryItemDto
            {
                Id = "incoming", Title = "The Same Game", Source = "steam",
                Path = @"E:\Games\SameGame-New", Category = "Games"
            }
        });

        Assert(library.Count == 2, "An ambiguous legacy title must not create another duplicate or replace an existing record.");
        Assert(summary.Added == 0 && summary.Updated == 0 && summary.Skipped == 1,
            "An ambiguous title-only import must be counted as skipped.");
        Assert(library[0].Id == "steam-a" && library[0].Category == "RPG" && library[0].IsFavorite,
            "The first same-title record was modified despite ambiguous identity.");
        Assert(library[1].Id == "steam-b" && library[1].Category == "Strategy" && library[1].IsHidden,
            "The second same-title record was modified despite ambiguous identity.");

        var duplicateProviderKeys = new List<LibraryItemDto>
        {
            new() { Id = "key-a", Title = "First", Source = "steam", DiscoveryKey = "steam:77", Path = @"C:\A" },
            new() { Id = "key-b", Title = "Second", Source = "steam", DiscoveryKey = "steam:77", Path = @"C:\B" }
        };
        var keySummary = GameLibraryScanner.ImportInto(duplicateProviderKeys, new[]
        {
            new LibraryItemDto { Title = "Incoming", Source = "steam", DiscoveryKey = "steam:77", Path = @"C:\Incoming" }
        });
        Assert(duplicateProviderKeys.Count == 2 && keySummary.Skipped == 1,
            "A duplicated provider discovery key must fail closed instead of selecting the first record.");

        var primaryAndAlternateCollision = new List<LibraryItemDto>
        {
            new() { Id = "key-primary", Title = "Primary", Source = "steam", DiscoveryKey = "steam:88" },
            new()
            {
                Id = "key-alternate", Title = "Alternate", Source = "epic",
                AlternateLaunches = new List<StoreLaunchOptionDto>
                {
                    new() { Source = "steam", DiscoveryKey = "steam:88", Path = @"C:\Steam\Alternate" }
                }
            }
        };
        var combinedKeySummary = GameLibraryScanner.ImportInto(primaryAndAlternateCollision, new[]
        {
            new LibraryItemDto { Title = "Incoming", Source = "steam", DiscoveryKey = "steam:88" }
        });
        Assert(primaryAndAlternateCollision.Count == 2 && combinedKeySummary.Skipped == 1,
            "A provider key shared by a primary record and an alternate launch must be considered ambiguous.");
    }

    private static void TestCrossStoreMergeSafetyAndReferences()
    {
        var crossStoreImport = new List<LibraryItemDto>
        {
            new() { Id = "steam-import", Title = "Same Product", Source = "steam", Developer = "Studio One", Category = "Games", DiscoveryKey = "steam:1" }
        };
        var incompatibleImport = GameLibraryScanner.ImportInto(crossStoreImport, new[]
        {
            new LibraryItemDto { Id = "epic-import", Title = "Same Product", Source = "epic", Developer = "Studio Two", Category = "Games", DiscoveryKey = "epic:1" }
        });
        Assert(incompatibleImport.Added == 1 && crossStoreImport.Count == 2
            && crossStoreImport[0].AlternateLaunches.Count == 0,
            "Cross-store import attached a same-title record despite conflicting developer metadata.");

        var conflicting = new AppSettings
        {
            Library = new List<LibraryItemDto>
            {
                new() { Id = "steam-conflict", Title = "Same Product", Source = "steam", Developer = "Studio One", Category = "Games", SortOrder = 0 },
                new() { Id = "epic-conflict", Title = "Same Product", Source = "epic", Developer = "Studio Two", Category = "Games", SortOrder = 1 }
            }
        };
        var conflictingMap = GameLibraryScanner.MergeExistingCrossStoreDuplicates(conflicting);
        Assert(conflicting.Library.Count == 2 && conflictingMap.Count == 0,
            "Equal titles with conflicting known developers must not be merged.");

        var categoryConflict = new AppSettings
        {
            Library = new List<LibraryItemDto>
            {
                new() { Id = "steam-category", Title = "Another Same Game", Source = "steam", Developer = "Same Studio", Category = "RPG", SortOrder = 0 },
                new() { Id = "epic-category", Title = "Another Same Game", Source = "epic", Developer = "Same Studio", Category = "Racing", SortOrder = 1 }
            }
        };
        var categoryMap = GameLibraryScanner.MergeExistingCrossStoreDuplicates(categoryConflict);
        Assert(categoryConflict.Library.Count == 2 && categoryMap.Count == 0,
            "Conflicting user-defined categories must block automatic cross-store merging.");

        var settings = new AppSettings
        {
            Library = new List<LibraryItemDto>
            {
                new()
                {
                    Id = "steam-primary", Title = "Unified Game", Source = "steam", Path = @"C:\Steam\UnifiedGame",
                    LaunchUri = "steam://rungameid/100", DiscoveryKey = "steam:100", Developer = "Same Studio",
                    Publisher = "Same Publisher", Category = "Games", IsHidden = true, PlayTimeSeconds = 120, SortOrder = 4
                },
                new()
                {
                    Id = "epic-duplicate", Title = "Unified Game", Source = "epic", Path = @"D:\Epic\UnifiedGame",
                    LaunchUri = "com.epicgames.launcher://apps/unified", DiscoveryKey = "epic:UnifiedGame",
                    Developer = "Same Studio", Publisher = "Same Publisher", Category = "RPG",
                    IsFavorite = true, IsHidden = true, PlayTimeSeconds = 80, SortOrder = 9
                }
            },
            ActiveGameSessions = new List<ActiveGameSessionDto>
            {
                new() { Id = "active-1", LibraryItemId = "epic-duplicate", Title = "Unified Game" }
            },
            GameSessionHistory = new List<GameSessionHistoryDto>
            {
                new() { Id = "history-1", LibraryItemId = "epic-duplicate", Title = "Unified Game" }
            },
            Favorites = new List<string> { "epic-duplicate" }
        };

        var remapped = GameLibraryScanner.MergeExistingCrossStoreDuplicates(settings);
        var primary = settings.Library.Single();
        Assert(remapped.TryGetValue("epic-duplicate", out var mapped) && mapped == "steam-primary",
            "The duplicate store entry was not mapped to the stable primary ID.");
        Assert(primary.Category == "RPG" && primary.IsFavorite && primary.IsHidden,
            "A compatible merge did not preserve the custom category/favorite/hidden state.");
        Assert(primary.PlayTimeSeconds == 200, "Play time from the duplicate record was not accumulated.");
        Assert(primary.AlternateLaunches.Any(option => option.Source == "epic" && option.DiscoveryKey == "epic:UnifiedGame"),
            "The duplicate provider launch option was lost.");
        Assert(settings.ActiveGameSessions.Single().LibraryItemId == "steam-primary",
            "Active session references were not remapped with the merged library ID.");
        Assert(settings.GameSessionHistory.Single().LibraryItemId == "steam-primary",
            "History references were not remapped with the merged library ID.");
        Assert(settings.Favorites.SequenceEqual(new[] { "steam-primary" }),
            "Legacy favorite ID references were not remapped and deduplicated.");
    }

    private static void TestLibraryImportSortOrderOverflow()
    {
        var library = new List<LibraryItemDto>
        {
            new() { Id = "late", Title = "Later", Source = "manual", Path = @"C:\Later", SortOrder = int.MaxValue - 1 },
            new() { Id = "early", Title = "Earlier", Source = "manual", Path = @"C:\Earlier", SortOrder = -10 }
        };

        var summary = GameLibraryScanner.ImportInto(library, new[]
        {
            new LibraryItemDto { Id = "new-1", Title = "New Game 1", Source = "steam", Path = @"D:\New Game 1" },
            new LibraryItemDto { Id = "new-2", Title = "New Game 2", Source = "epic", Path = @"E:\New Game 2" }
        });

        var ordered = library.OrderBy(item => item.SortOrder).ToList();
        Assert(summary.Added == 2 && ordered[0].Id == "early" && ordered[1].Id == "late"
            && ordered[2].Id == "new-1" && ordered[3].Id == "new-2",
            "Sort-order overflow repair did not retain the pre-existing display order or discovery order.");
        Assert(ordered.Select(item => item.SortOrder).SequenceEqual(new[] { 0, 1, 2, 3 }),
            "Sort order was not compacted to a safe non-overflowing range after multiple additions.");
    }

    private static void TestSteamVdfLibraryFolderFormats()
    {
        var content = """
            // Legacy string value and modern nested object must both be recognized.
            "LibraryFolders"
            {
                "0" "C:\\Steam"
                "1"
                {
                    "path" "D:\\Steam Library"
                    "label" "Secondary"
                    "apps" { "440" "123456" }
                }
                "2" "E:\\Old Format Library"
            }
            """;

        var paths = SteamVdfParser.Parse(content).GetLibraryFolderPaths();
        Assert(paths.Count == 3, "Expected both legacy and modern Steam library folder entries.");
        Assert(paths[0] == @"C:\Steam", "Legacy library path escapes were not decoded.");
        Assert(paths[1] == @"D:\Steam Library", "Modern nested library path was not read.");
        Assert(paths[2] == @"E:\Old Format Library", "Second legacy library path was not read.");
    }

    private static void TestSteamVdfEscapesAndComments()
    {
        var content = """
            // "name" "This fake value must not be parsed"
            "AppState"
            {
                "name" "Game \"Deluxe\" // Edition"
                "appid" "440"
                "nested" { "name" "Nested value must not override root" }
            }
            """;

        var document = SteamVdfParser.Parse(content);
        Assert(document.GetValue("name") == "Game \"Deluxe\" // Edition",
            "Quoted values with escaped quotes or // characters were parsed incorrectly.");
        Assert(document.GetValue("appid") == "440", "Top-level appid was not read.");
    }

    private static void TestSteamVdfRejectsInvalidDocuments()
    {
        var malformed = new[]
        {
            "\"AppState\" { \"name\" \"Missing close\"",
            "\"AppState\" { \"name\" }",
            "\"name\" \"unterminated",
            "}"
        };
        foreach (var sample in malformed)
        {
            var rejected = false;
            try { SteamVdfParser.Parse(sample); }
            catch (FormatException) { rejected = true; }
            Assert(rejected, "Malformed VDF document was accepted: " + sample);
        }

        var oversizedRejected = false;
        try { SteamVdfParser.Parse(new string('x', SteamVdfParser.MaxDocumentCharacters + 1)); }
        catch (FormatException) { oversizedRejected = true; }
        Assert(oversizedRejected, "Oversized VDF document was accepted.");

        var deep = new StringBuilder();
        for (var index = 0; index <= SteamVdfParser.MaxNestingDepth; index++)
            deep.Append("\"k\" {");
        for (var index = 0; index <= SteamVdfParser.MaxNestingDepth; index++)
            deep.Append('}');
        var depthRejected = false;
        try { SteamVdfParser.Parse(deep.ToString()); }
        catch (FormatException) { depthRejected = true; }
        Assert(depthRejected, "Excessively nested VDF document was accepted.");
    }

    private static void TestSteamScannerFixtureDiscovery()
    {
        var fixtureRoot = Path.Combine(_dataDirectory, "SteamFixture");
        var steamRoot = Path.Combine(fixtureRoot, "Steam");
        var secondRoot = Path.Combine(fixtureRoot, "Secondary Steam Library");
        var steamApps = Path.Combine(steamRoot, "steamapps");
        var secondaryApps = Path.Combine(secondRoot, "steamapps");
        Directory.CreateDirectory(Path.Combine(steamApps, "common", "Fixture Game"));
        Directory.CreateDirectory(Path.Combine(secondaryApps, "common", "Second Fixture"));
        Directory.CreateDirectory(Path.Combine(secondaryApps, "Outside"));

        static string EscapeVdf(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal);
        static string Manifest(uint appId, string name, string installDir) =>
            "\"AppState\" { "
            + "\"appid\" \"" + appId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\" "
            + "\"name\" \"" + name + "\" "
            + "\"installdir\" \"" + installDir + "\" }";

        File.WriteAllText(
            Path.Combine(steamApps, "appmanifest_440.acf"),
            Manifest(440, "Fixture Game", "Fixture Game"),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        File.WriteAllText(Path.Combine(secondaryApps, "appmanifest_730.acf"), Manifest(730, "Second Fixture", "Second Fixture"));
        File.WriteAllText(Path.Combine(secondaryApps, "appmanifest_999.acf"), Manifest(1000, "Wrong AppId", "Second Fixture"));
        File.WriteAllText(Path.Combine(secondaryApps, "appmanifest_1001.acf"), Manifest(1001, "Traversal", "..\\Outside"));
        File.WriteAllText(Path.Combine(secondaryApps, "appmanifest_1002.acf"), "\"AppState\" { \"appid\" \"1002\"");

        var libraryFolders = "\"LibraryFolders\" { "
            + "\"0\" { \"path\" \"" + EscapeVdf(steamRoot) + "\" } "
            + "\"1\" \"" + EscapeVdf(secondRoot) + "\" "
            + "\"2\" { \"path\" \"" + EscapeVdf(secondRoot) + "\" } }";
        File.WriteAllText(
            Path.Combine(steamApps, "libraryfolders.vdf"),
            libraryFolders,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var outsideManifest = Path.Combine(fixtureRoot, "outside-manifest.acf");
        var linkedManifest = Path.Combine(steamApps, "appmanifest_666.acf");
        File.WriteAllText(outsideManifest, Manifest(666, "Linked Outside", "Fixture Game"));
        var symlinkCreated = false;
        try
        {
            File.CreateSymbolicLink(linkedManifest, outsideManifest);
            symlinkCreated = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Console.WriteLine("[SKIP] Steam manifest symlink fixture: " + ex.GetType().Name);
        }

        var discovered = SteamScanner.ScanFromRoot(steamRoot);
        Assert(discovered.Count == 2, "Steam fixture scan should find two valid games and reject invalid manifests.");
        Assert(discovered.Any(item => item.DiscoveryKey == "steam:440" && item.Title == "Fixture Game"),
            "The primary Steam library game was not discovered.");
        Assert(discovered.Any(item => item.DiscoveryKey == "steam:730" && item.Title == "Second Fixture"),
            "The legacy secondary Steam library path was not discovered.");
        Assert(discovered.All(item => !string.Equals(item.DiscoveryKey, "steam:1000", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(item.DiscoveryKey, "steam:1001", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(item.DiscoveryKey, "steam:1002", StringComparison.OrdinalIgnoreCase)),
            "Steam scanner imported an ID-mismatched, traversal, or malformed manifest.");
        if (symlinkCreated)
            Assert(discovered.All(item => !string.Equals(item.DiscoveryKey, "steam:666", StringComparison.OrdinalIgnoreCase)),
                "Steam scanner followed a symbolic-link manifest to an external file.");
    }

    private static void TestSteamInstallDirectoryTraversal()
    {
        var common = Path.Combine(_dataDirectory, "SteamPathBoundary", "steamapps", "common");
        Assert(SteamScanner.TryResolveInstallDirectory(common, "Good Game", out var resolved)
            && resolved == Path.GetFullPath(Path.Combine(common, "Good Game")),
            "A valid relative Steam install directory was rejected.");
        Assert(!SteamScanner.TryResolveInstallDirectory(common, "..\\Outside", out _),
            "Parent-directory traversal escaped steamapps/common.");
        Assert(!SteamScanner.TryResolveInstallDirectory(common, @"C:\Outside", out _),
            "An absolute install directory was accepted.");
        Assert(!SteamScanner.TryResolveInstallDirectory(common, ".", out _),
            "The common directory itself was accepted as an installed game.");
    }


    private static void TestEpicScannerFixtureDiscovery()
    {
        var epicRoot = Path.Combine(_dataDirectory, "EpicFixture");
        var manifests = Path.Combine(epicRoot, "Manifests");
        var install = Path.Combine(epicRoot, "Installed", "Fixture Game");
        var binaries = Path.Combine(install, "Binaries", "Win64");
        Directory.CreateDirectory(manifests);
        Directory.CreateDirectory(binaries);
        var executable = Path.Combine(binaries, "FixtureGame.exe");
        File.WriteAllBytes(executable, new byte[] { 0x4D, 0x5A });

        var traversalInstall = Path.Combine(epicRoot, "Installed", "Traversal Game");
        Directory.CreateDirectory(traversalInstall);
        var outsideExecutable = Path.Combine(epicRoot, "Installed", "Outside.exe");
        File.WriteAllBytes(outsideExecutable, new byte[] { 0x4D, 0x5A });

        static string EpicManifest(
            string title,
            string appName,
            string installLocation,
            string launchExecutable,
            bool incomplete = false,
            bool isApplication = true,
            bool isExecutable = true,
            string? mainGameAppName = null) => JsonSerializer.Serialize(new
            {
                DisplayName = title,
                AppName = appName,
                CatalogNamespace = "sample-namespace",
                CatalogItemId = "sample-catalog-item",
                InstallLocation = installLocation,
                LaunchExecutable = launchExecutable,
                bIsIncompleteInstall = incomplete,
                bIsApplication = isApplication,
                bIsExecutable = isExecutable,
                MainGameAppName = mainGameAppName
            });

        File.WriteAllText(Path.Combine(manifests, "valid.item"),
            EpicManifest("Fixture Game", "FixtureGame", install, Path.Combine("Binaries", "Win64", "FixtureGame.exe")));
        File.WriteAllText(Path.Combine(manifests, "z-duplicate.item"),
            EpicManifest("Duplicate Fixture", "FixtureGameDuplicate", install, Path.Combine("Binaries", "Win64", "FixtureGame.exe")));
        File.WriteAllText(Path.Combine(manifests, "incomplete.item"),
            EpicManifest("Incomplete", "Incomplete", install, Path.Combine("Binaries", "Win64", "FixtureGame.exe"), incomplete: true));
        File.WriteAllText(Path.Combine(manifests, "not-application.item"),
            EpicManifest("Not Application", "NotApplication", install, Path.Combine("Binaries", "Win64", "FixtureGame.exe"), isApplication: false));
        File.WriteAllText(Path.Combine(manifests, "not-executable.item"),
            EpicManifest("Not Executable", "NotExecutable", install, Path.Combine("Binaries", "Win64", "FixtureGame.exe"), isExecutable: false));
        File.WriteAllText(Path.Combine(manifests, "dlc.item"),
            EpicManifest("DLC", "DlcApp", install, Path.Combine("Binaries", "Win64", "FixtureGame.exe"), mainGameAppName: "BaseGame"));
        File.WriteAllText(Path.Combine(manifests, "traversal.item"),
            EpicManifest("Traversal", "Traversal", traversalInstall, Path.Combine("..", "Outside.exe")));
        File.WriteAllText(Path.Combine(manifests, "absolute.item"),
            EpicManifest("Absolute", "Absolute", install, outsideExecutable));
        File.WriteAllText(Path.Combine(manifests, "missing-exe.item"),
            EpicManifest("Missing EXE", "MissingExe", install, "Missing.exe"));
        File.WriteAllText(Path.Combine(manifests, "malformed.item"), "{ not valid json");
        File.WriteAllText(Path.Combine(manifests, "array-root.item"), "[]");
        File.WriteAllText(Path.Combine(manifests, "oversized.item"), new string('x', 1024 * 1024 + 1));
        File.WriteAllText(Path.Combine(manifests, "deep-json.item"),
            "{\"DisplayName\":\"Deep\",\"Nested\":" + new string('[', 40) + "0" + new string(']', 40) + "}");

        var discovered = EpicScanner.ScanManifestsDirectory(manifests);
        Assert(discovered.Count == 1, "Epic fixture scan should import exactly one valid game.");
        var game = discovered.Single();
        Assert(game.Title == "Fixture Game" && game.Source == "epic", "Valid Epic manifest did not produce the expected library item.");
        Assert(game.Path == Path.GetFullPath(executable), "Epic scanner returned the wrong executable path.");
        Assert(game.LaunchUri?.StartsWith("com.epicgames.launcher://apps/", StringComparison.Ordinal) == true,
            "Epic launch URI was not generated from the manifest identifiers.");
    }

    private static void TestEpicScannerAmbiguousIdentityAndDuplicateProperties()
    {
        var root = Path.Combine(_dataDirectory, "EpicAmbiguousFixture");
        var manifests = Path.Combine(root, "Manifests");
        var installA = Path.Combine(root, "Installed", "GameA");
        var installB = Path.Combine(root, "Installed", "GameB");
        var exeA = Path.Combine(installA, "Binaries", "Game.exe");
        var exeB = Path.Combine(installB, "Binaries", "Game.exe");
        Directory.CreateDirectory(manifests);
        Directory.CreateDirectory(Path.GetDirectoryName(exeA)!);
        Directory.CreateDirectory(Path.GetDirectoryName(exeB)!);
        File.WriteAllBytes(exeA, new byte[] { 0x4D, 0x5A });
        File.WriteAllBytes(exeB, new byte[] { 0x4D, 0x5A });

        static string Manifest(string install, string executable) => JsonSerializer.Serialize(new
        {
            DisplayName = "Same Epic Product",
            AppName = "same-app",
            CatalogNamespace = "same-namespace",
            CatalogItemId = "same-catalog-item",
            InstallLocation = install,
            LaunchExecutable = executable,
            bIsApplication = true,
            bIsExecutable = true
        });

        File.WriteAllText(Path.Combine(manifests, "a.item"), Manifest(installA, Path.Combine("Binaries", "Game.exe")));
        File.WriteAllText(Path.Combine(manifests, "b.item"), Manifest(installB, Path.Combine("Binaries", "Game.exe")));

        var discovered = EpicScanner.ScanManifestsDirectory(manifests);
        Assert(discovered.All(item => !string.Equals(item.DiscoveryKey,
                "epic:same-namespace:same-catalog-item:same-app", StringComparison.OrdinalIgnoreCase)),
            "An Epic identity pointing to two installation paths must be rejected rather than choosing one.");

        var duplicateRoot = Path.Combine(_dataDirectory, "EpicDuplicatePropertyFixture");
        var duplicateManifests = Path.Combine(duplicateRoot, "Manifests");
        Directory.CreateDirectory(duplicateManifests);
        var duplicateInstall = Path.Combine(duplicateRoot, "Installed", "Duplicate");
        var duplicateExe = Path.Combine(duplicateInstall, "Game.exe");
        Directory.CreateDirectory(duplicateInstall);
        File.WriteAllBytes(duplicateExe, new byte[] { 0x4D, 0x5A });
        var duplicateJson = "{" +
            "\"DisplayName\":\"Trusted title\",\"AppName\":\"trusted\",\"appname\":\"attacker\"," +
            "\"CatalogNamespace\":\"namespace\",\"CatalogItemId\":\"catalog\"," +
            "\"InstallLocation\":" + JsonSerializer.Serialize(duplicateInstall) + "," +
            "\"LaunchExecutable\":\"Game.exe\",\"bIsApplication\":true,\"bIsExecutable\":true}";
        File.WriteAllText(Path.Combine(duplicateManifests, "duplicate.item"), duplicateJson);
        Assert(EpicScanner.ScanManifestsDirectory(duplicateManifests).Count == 0,
            "Case-insensitive duplicate Epic JSON property names must be rejected.");
    }

    private static void TestEpicScannerUtf8BomCompatibility()
    {
        var root = Path.Combine(_dataDirectory, "EpicBomFixture");
        var manifests = Path.Combine(root, "Manifests");
        var install = Path.Combine(root, "Installed", "Bom Game");
        Directory.CreateDirectory(manifests);
        Directory.CreateDirectory(install);
        var executable = Path.Combine(install, "BomGame.exe");
        File.WriteAllBytes(executable, new byte[] { 0x4D, 0x5A });
        var manifest = JsonSerializer.Serialize(new
        {
            DisplayName = "BOM Game",
            AppName = "bom-game",
            CatalogNamespace = "fixture",
            CatalogItemId = "bom-game",
            InstallLocation = install,
            LaunchExecutable = "BomGame.exe",
            bIsApplication = true,
            bIsExecutable = true
        });
        File.WriteAllText(Path.Combine(manifests, "bom.item"), manifest,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var discovered = EpicScanner.ScanManifestsDirectory(manifests);
        Assert(discovered.Count == 1 && discovered[0].Title == "BOM Game",
            "A valid UTF-8 BOM Epic manifest should remain readable after switching to bounded stream parsing.");
    }

    private static void TestEpicScannerRejectsReparsePointEscape()
    {
        var root = Path.Combine(_dataDirectory, "EpicReparseFixture");
        var manifests = Path.Combine(root, "Manifests");
        var install = Path.Combine(root, "Installed", "Game");
        var outside = Path.Combine(root, "Outside");
        Directory.CreateDirectory(manifests);
        Directory.CreateDirectory(install);
        Directory.CreateDirectory(outside);
        var outsideExe = Path.Combine(outside, "OutsideGame.exe");
        File.WriteAllBytes(outsideExe, new byte[] { 0x4D, 0x5A });

        var link = Path.Combine(install, "LinkedBinaries");
        try
        {
            Directory.CreateSymbolicLink(link, outside);
            var manifest = JsonSerializer.Serialize(new
            {
                DisplayName = "Reparse Escape",
                AppName = "reparse-escape",
                CatalogNamespace = "fixture",
                CatalogItemId = "reparse",
                InstallLocation = install,
                LaunchExecutable = Path.Combine("LinkedBinaries", "OutsideGame.exe"),
                bIsApplication = true,
                bIsExecutable = true
            });
            File.WriteAllText(Path.Combine(manifests, "reparse.item"), manifest);

            Assert(!ScannerPathSafety.IsSafeFileWithinDirectory(Path.Combine(link, "OutsideGame.exe"), install),
                "A file reached through a reparse-point directory must fail containment validation.");
            Assert(EpicScanner.ScanManifestsDirectory(manifests).Count == 0,
                "Epic scanner imported a file reached through a reparse-point directory.");

            var normalExe = Path.Combine(install, "NormalGame.exe");
            File.WriteAllBytes(normalExe, new byte[] { 0x4D, 0x5A });
            var normalManifest = Path.Combine(manifests, "ordinary.item");
            File.WriteAllText(normalManifest, JsonSerializer.Serialize(new
            {
                DisplayName = "Ordinary Game",
                AppName = "ordinary-game",
                CatalogNamespace = "fixture",
                CatalogItemId = "ordinary",
                InstallLocation = install,
                LaunchExecutable = "NormalGame.exe",
                bIsApplication = true,
                bIsExecutable = true
            }));
            File.CreateSymbolicLink(Path.Combine(manifests, "ordinary-link.item"), normalManifest);
            var manifestLinkScan = EpicScanner.ScanManifestsDirectory(manifests);
            Assert(manifestLinkScan.Count == 1 && manifestLinkScan[0].Title == "Ordinary Game",
                "An Epic manifest reparse point must be ignored while the ordinary manifest remains importable.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            // Symlink creation can be disabled by Windows policy. The ordinary-path invariant
            // remains testable and the test reports this environmental limitation explicitly.
            var ordinary = Path.Combine(install, "Ordinary.exe");
            File.WriteAllBytes(ordinary, new byte[] { 0x4D, 0x5A });
            Assert(ScannerPathSafety.IsSafeFileWithinDirectory(ordinary, install),
                "A normal executable below an ordinary install root was rejected.");
            Console.WriteLine("[INFO] Epic reparse-point fixture skipped: " + ex.GetType().Name);
        }
    }

    private static void TestEpicScannerRejectsReparsePointRootAncestors()
    {
        var root = Path.Combine(_dataDirectory, "EpicRootAncestorFixture");
        var physicalManifestParent = Path.Combine(root, "PhysicalManifestParent");
        var physicalManifests = Path.Combine(physicalManifestParent, "Manifests");
        var manifestParentLink = Path.Combine(root, "ManifestParentLink");
        var aliasedManifests = Path.Combine(manifestParentLink, "Manifests");

        var physicalInstallParent = Path.Combine(root, "PhysicalInstallParent");
        var physicalInstall = Path.Combine(physicalInstallParent, "Game");
        var installParentLink = Path.Combine(root, "InstallParentLink");
        var aliasedInstall = Path.Combine(installParentLink, "Game");
        var executable = Path.Combine(physicalInstall, "Binaries", "Game.exe");
        var aliasExecutable = Path.Combine(aliasedInstall, "Binaries", "Game.exe");

        Directory.CreateDirectory(physicalManifests);
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllBytes(executable, new byte[] { 0x4D, 0x5A });

        var manifest = JsonSerializer.Serialize(new
        {
            DisplayName = "Ancestor Reparse Game",
            AppName = "ancestor-reparse-game",
            CatalogNamespace = "fixture",
            CatalogItemId = "ancestor-reparse",
            InstallLocation = aliasedInstall,
            LaunchExecutable = Path.Combine("Binaries", "Game.exe"),
            bIsApplication = true,
            bIsExecutable = true
        });
        File.WriteAllText(Path.Combine(physicalManifests, "ancestor.item"), manifest);

        var installAliasCreated = false;
        try
        {
            Directory.CreateSymbolicLink(installParentLink, physicalInstallParent);
            installAliasCreated = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Console.WriteLine("[INFO] Epic install-root ancestor symlink fixture skipped: " + ex.GetType().Name);
        }

        if (installAliasCreated)
        {
            Assert(ScannerPathSafety.IsSafeDirectoryToTraverse(aliasedInstall),
                "Fixture must expose an ordinary final install directory behind a reparse-point ancestor.");
            Assert(ScannerPathSafety.IsSafeFileWithinDirectory(aliasExecutable, aliasedInstall),
                "Stage 3.17 path checks should not be mistaken for an ancestor-handle traversal check.");
            Assert(EpicScanner.ScanManifestsDirectory(physicalManifests).Count == 0,
                "Epic scanner accepted an executable reached through a reparse-point ancestor of InstallLocation.");
        }

        var manifestAliasCreated = false;
        try
        {
            Directory.CreateSymbolicLink(manifestParentLink, physicalManifestParent);
            manifestAliasCreated = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Console.WriteLine("[INFO] Epic manifest-root ancestor symlink fixture skipped: " + ex.GetType().Name);
        }

        if (manifestAliasCreated)
        {
            Assert(ScannerPathSafety.IsSafeDirectoryToTraverse(aliasedManifests),
                "Fixture must expose an ordinary final manifest directory behind a reparse-point ancestor.");
            Assert(EpicScanner.ScanManifestsDirectory(aliasedManifests).Count == 0,
                "Epic scanner accepted a manifest through a reparse-point ancestor of the manifest root.");
        }

        Assert(WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
                physicalManifests, "ancestor.item", 1024, out var physicalManifestStream, out _, out _),
            "The same manifest must remain readable when reached from its physical non-reparse root.");
        physicalManifestStream?.Dispose();
    }

    private static void TestScannerPathSafety()
    {
        var volumeRoot = Path.GetPathRoot(Path.GetTempPath());
        Assert(!string.IsNullOrWhiteSpace(volumeRoot), "The test machine did not provide a volume root.");
        var normalizedRoot = ScannerPathSafety.NormalizeDirectoryPath(volumeRoot!);
        Assert(string.Equals(normalizedRoot, volumeRoot, StringComparison.OrdinalIgnoreCase),
            "Directory normalization converted a volume root into a drive-relative path.");
        Assert(ScannerPathSafety.TryNormalizeExistingDirectory(volumeRoot, out var existingRoot),
            "An existing volume root was rejected.");
        Assert(string.Equals(existingRoot, volumeRoot, StringComparison.OrdinalIgnoreCase),
            "Existing volume-root normalization lost its root separator.");

        var parent = Path.Combine(_dataDirectory, "scanner-containment");
        var child = Path.Combine(parent, "Game", "Game.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(child)!);
        File.WriteAllText(child, "fixture");
        Assert(ScannerPathSafety.IsStrictlyWithinDirectory(child, parent),
            "A child executable was not recognized as contained by its install directory.");
        Assert(ScannerPathSafety.IsSafeFileWithinDirectory(child, parent),
            "An ordinary executable with no reparse-point ancestors was rejected.");
        Assert(!ScannerPathSafety.IsStrictlyWithinDirectory(Path.Combine(parent + "-sibling", "Game.exe"), parent),
            "A sibling path sharing the install-directory prefix passed containment.");
        Assert(!ScannerPathSafety.IsStrictlyWithinDirectory(parent, parent),
            "The install directory itself must not be treated as a child executable.");
        Assert(!ScannerPathSafety.IsStrictlyWithinDirectory("relative\\Game.exe", parent),
            "A relative candidate path must fail closed.");
        AssertThrows<ArgumentException>(() => ScannerPathSafety.NormalizeDirectoryPath("relative\\folder"),
            "Directory normalization must reject relative paths.");
        Assert(ScannerPathSafety.IsSafeDirectoryToTraverse(parent),
            "An ordinary directory was rejected for traversal.");
        Assert(!ScannerPathSafety.IsSafeDirectoryToTraverse("relative\\directory"),
            "A relative directory path must fail closed.");
        Assert(!ScannerPathSafety.IsSafeFileToRead("relative\\Game.exe"),
            "A relative file path must fail closed.");

        var outside = Path.Combine(_dataDirectory, "scanner-outside");
        Directory.CreateDirectory(outside);
        var outsideExecutable = Path.Combine(outside, "OutsideGame.exe");
        File.WriteAllText(outsideExecutable, "fixture");
        var link = Path.Combine(_dataDirectory, "scanner-junction");
        var fileLink = Path.Combine(_dataDirectory, "scanner-exe-link.exe");
        try
        {
            Directory.CreateSymbolicLink(link, outside);
            Assert(!ScannerPathSafety.IsSafeDirectoryToTraverse(link),
                "A directory symbolic link/reparse point was allowed in recursive traversal.");
            File.CreateSymbolicLink(fileLink, outsideExecutable);
            Assert(!ScannerPathSafety.IsSafeFileToRead(fileLink),
                "A symbolic-link executable was treated as an ordinary file.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Console.WriteLine("[INFO] Symlink fixtures skipped: " + ex.GetType().Name);
        }
    }

    private static void TestVkPlayScannerFixtureDiscovery()
    {
        var libraryRoot = Path.Combine(_dataDirectory, "vkplay-fixtures");
        var gameDirectory = Path.Combine(libraryRoot, "Example Game");
        Directory.CreateDirectory(gameDirectory);
        File.WriteAllText(Path.Combine(gameDirectory, "ExampleGame.exe"), "not-a-real-pe-file");
        File.WriteAllText(Path.Combine(gameDirectory, "unins000.exe"), "installer-fixture");

        var ambiguousDirectory = Path.Combine(libraryRoot, "Ambiguous Game");
        Directory.CreateDirectory(ambiguousDirectory);
        File.WriteAllText(Path.Combine(ambiguousDirectory, "GameClient.exe"), "fixture-a");
        File.WriteAllText(Path.Combine(ambiguousDirectory, "ClientRuntime.exe"), "fixture-b");
        File.WriteAllText(Path.Combine(ambiguousDirectory, "setup.exe"), "installer-fixture");

        var discovered = VkPlayScanner.ScanFromRoots(new[] { libraryRoot, libraryRoot + Path.DirectorySeparatorChar });
        Assert(discovered.Count == 1,
            "VK Play fixture scan should import the unique game executable and skip the ambiguous folder.");
        Assert(discovered[0].Source == "vkplay" && discovered[0].Category == "Games",
            "VK Play fixture scan returned an item with the wrong source or category.");
        Assert(File.Exists(discovered[0].Path),
            "VK Play fixture scan must return an existing launch target after handle validation.");
        Assert(string.Equals(discovered[0].Path, Path.GetFullPath(Path.Combine(gameDirectory, "ExampleGame.exe")), StringComparison.OrdinalIgnoreCase),
            "VK Play fixture scan selected an unexpected executable.");

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        AssertThrows<OperationCanceledException>(
            () => VkPlayScanner.ScanFromRoots(new[] { libraryRoot }, canceled.Token),
            "VK Play fixture scan must propagate cancellation before touching the directory tree.");

        var outsideRoot = Path.Combine(_dataDirectory, "vkplay-outside");
        var outsideGame = Path.Combine(outsideRoot, "OutsideGame");
        Directory.CreateDirectory(outsideGame);
        File.WriteAllText(Path.Combine(outsideGame, "OutsideGame.exe"), "fixture");
        var linkedRoot = Path.Combine(_dataDirectory, "vkplay-linked-root");
        Directory.CreateDirectory(linkedRoot);
        var linkPath = Path.Combine(linkedRoot, "LinkedOutsideGame");
        try
        {
            Directory.CreateSymbolicLink(linkPath, outsideGame);
            var linkedScan = VkPlayScanner.ScanFromRoots(new[] { linkedRoot });
            Assert(linkedScan.Count == 0,
                "VK Play scanner imported an executable through a directory reparse point.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Console.WriteLine("[INFO] VK Play junction traversal fixture skipped: " + ex.GetType().Name);
        }

        var linkedFileRoot = Path.Combine(_dataDirectory, "vkplay-linked-file-root");
        Directory.CreateDirectory(linkedFileRoot);
        try
        {
            File.CreateSymbolicLink(Path.Combine(linkedFileRoot, "OutsideGame.exe"),
                Path.Combine(outsideGame, "OutsideGame.exe"));
            var linkedFileScan = VkPlayScanner.ScanFromRoots(new[] { linkedFileRoot });
            Assert(linkedFileScan.Count == 0,
                "VK Play scanner imported an executable through a file reparse point.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Console.WriteLine("[INFO] VK Play file-symlink fixture skipped: " + ex.GetType().Name);
        }
    }

    private static void TestBattleNetProductDatabaseFixtures()
    {
        var root = Path.Combine(_dataDirectory, "BattleNetFixture");
        var validWow = Path.Combine(root, "World of Warcraft");
        var validDiablo = Path.Combine(root, "Diablo IV");
        Directory.CreateDirectory(validWow);
        Directory.CreateDirectory(validDiablo);
        var missing = Path.Combine(root, "missing-install");

        var database = new List<byte>();
        // A stale product record with no usable path must not reserve the product code.
        database.AddRange(ProtoField(1, BattleNetProduct("wow", true, missing)));
        database.AddRange(ProtoField(1, BattleNetProduct("wow", true, validWow)));
        database.AddRange(ProtoField(1, BattleNetProduct("fenris", true, missing)));
        database.AddRange(ProtoField(1, BattleNetProduct("fenris", true, validDiablo)));
        database.AddRange(ProtoField(1, BattleNetProduct("agent", true, validWow)));
        database.AddRange(ProtoField(1, BattleNetProduct("d3", false, validDiablo)));
        database.AddRange(ProtoField(1, BattleNetProductWithoutInstalledState("sc2", validDiablo)));
        // Unknown scalar/fixed-width fields must be skipped without corrupting known fields.
        database.AddRange(ProtoVarintField(9, 123));
        database.AddRange(ProtoFixed32Field(10, new byte[] { 1, 2, 3, 4 }));

        var databasePath = Path.Combine(root, "product.db");
        File.WriteAllBytes(databasePath, database.ToArray());
        var originalHash = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(databasePath));
        var discovered = AdditionalStoreScanner.ScanBattleNetDatabase(databasePath);
        Assert(discovered.Count == 2,
            "Battle.net fixture should discover two installed products and ignore stale/reserved product records.");
        Assert(discovered.Any(item => item.DiscoveryKey == "battlenet:wow" && item.Title == "World of Warcraft"
            && string.Equals(item.Path, Path.GetFullPath(validWow), StringComparison.OrdinalIgnoreCase)),
            "Battle.net did not use a valid later installation path after an unusable earlier record.");
        Assert(discovered.Any(item => item.DiscoveryKey == "battlenet:fenris" && item.Title == "Diablo IV"
            && string.Equals(item.Path, Path.GetFullPath(validDiablo), StringComparison.OrdinalIgnoreCase)),
            "Battle.net did not skip an invalid earlier ProductInstall record and accept a later valid one.");
        Assert(originalHash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(databasePath))),
            "Battle.net scanner modified its source product database.");
        var ambiguousWowA = Path.Combine(root, "World of Warcraft A");
        var ambiguousWowB = Path.Combine(root, "World of Warcraft B");
        Directory.CreateDirectory(ambiguousWowA);
        Directory.CreateDirectory(ambiguousWowB);
        var ambiguousDatabase = ProtoField(1, BattleNetProduct("wow", true, ambiguousWowA))
            .Concat(ProtoField(1, BattleNetProduct("wow", true, ambiguousWowB))).ToArray();
        var ambiguousDatabasePath = Path.Combine(root, "ambiguous-product.db");
        File.WriteAllBytes(ambiguousDatabasePath, ambiguousDatabase);
        Assert(AdditionalStoreScanner.ScanBattleNetDatabase(ambiguousDatabasePath).Count == 0,
            "Battle.net must reject a product code that maps to multiple valid installation directories.");
        Assert(BattleNetProductDatabaseParser.TryParse(BattleNetProductDatabaseForTest("d3", false, validDiablo), out var notInstalled, out _)
            && notInstalled.Count == 1 && !notInstalled[0].IsInstalled,
            "Battle.net parser did not preserve an explicit not-installed state.");
        Assert(BattleNetProductDatabaseParser.TryParse(BattleNetProductDatabaseForTest("sc2", null, validDiablo), out var unknownInstallState, out _)
            && unknownInstallState.Count == 1 && !unknownInstallState[0].IsInstalled,
            "Battle.net parser must treat a missing installed state as unknown, not installed.");
        Assert(!BattleNetProductDatabaseParser.TryParse(BattleNetProductDatabaseWithMalformedInstalledState(), out _, out _),
            "A malformed installed-state field was accepted.");
        Assert(!BattleNetProductDatabaseParser.TryParse(BattleNetProductDatabaseWithDuplicateSettings(validDiablo), out _, out _),
            "A ProductInstall with duplicate singular settings messages was accepted.");

        var malformedPath = Path.Combine(root, "malformed-product.db");
        var malformed = new List<byte>(database);
        malformed.AddRange(new byte[] { 0x0A, 0x05, 0x01 }); // field 1 claims five bytes but only one follows
        File.WriteAllBytes(malformedPath, malformed.ToArray());
        Assert(AdditionalStoreScanner.ScanBattleNetDatabase(malformedPath).Count == 0,
            "A malformed trailing protobuf field must reject the database instead of returning partial imports.");

        var unsupportedWirePath = Path.Combine(root, "unsupported-wire.db");
        File.WriteAllBytes(unsupportedWirePath, database.Concat(new byte[] { 0x0B }).ToArray());
        Assert(AdditionalStoreScanner.ScanBattleNetDatabase(unsupportedWirePath).Count == 0,
            "An unsupported protobuf wire type must reject the database.");

        var oversizedPath = Path.Combine(root, "oversized-product.db");
        using (var oversized = new FileStream(oversizedPath, FileMode.Create, FileAccess.Write, FileShare.None))
            oversized.SetLength(BattleNetProductDatabaseParser.MaxDatabaseBytes + 1L);
        Assert(AdditionalStoreScanner.ScanBattleNetDatabase(oversizedPath).Count == 0,
            "An oversized Battle.net product database was accepted.");

        Assert(!AdditionalStoreScanner.ScanBattleNetDatabase(Path.Combine(root, "missing.db")).Any(),
            "A missing Battle.net database should produce no entries.");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        AssertThrows<OperationCanceledException>(
            () => AdditionalStoreScanner.ScanBattleNetDatabase(databasePath, canceled.Token),
            "Battle.net scanning must propagate pre-cancellation.");

        var varintOverflow = new byte[] { 0x0A, 0x0A, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x02 };
        Assert(!BattleNetProductDatabaseParser.TryParse(varintOverflow, out _, out _),
            "A protobuf varint that exceeds 64-bit bounds was accepted.");
        Assert(!BattleNetProductDatabaseParser.TryParse(Array.Empty<byte>(), out _, out _),
            "An empty Battle.net database was accepted.");
    }

    private static byte[] BattleNetProduct(string productCode, bool installed, string installDirectory)
    {
        var product = new List<byte>(ProtoStringField(2, productCode));
        product.AddRange(ProtoField(3, ProtoStringField(1, installDirectory)));
        var baseProductState = ProtoVarintField(1, installed ? 1UL : 0UL);
        var cachedProductState = ProtoField(1, baseProductState);
        product.AddRange(ProtoField(4, cachedProductState));
        return product.ToArray();
    }

    private static byte[] BattleNetProductWithoutInstalledState(string productCode, string installDirectory)
    {
        var product = new List<byte>(ProtoStringField(2, productCode));
        product.AddRange(ProtoField(3, ProtoStringField(1, installDirectory)));
        return product.ToArray();
    }

    private static byte[] BattleNetProductDatabaseForTest(string productCode, bool? installed, string installDirectory)
    {
        var product = installed.HasValue
            ? BattleNetProduct(productCode, installed.Value, installDirectory)
            : BattleNetProductWithoutInstalledState(productCode, installDirectory);
        return ProtoField(1, product);
    }

    private static byte[] BattleNetProductDatabaseWithMalformedInstalledState()
    {
        var product = new List<byte>(ProtoStringField(2, "bad-state"));
        product.AddRange(ProtoField(3, ProtoStringField(1, @"C:\Games\BadState")));
        var malformedBaseState = ProtoField(1, new byte[] { 0x01 }); // installed must be a varint, not bytes
        product.AddRange(ProtoField(4, ProtoField(1, malformedBaseState)));
        return ProtoField(1, product.ToArray());
    }

    private static byte[] BattleNetProductDatabaseWithDuplicateSettings(string installDirectory)
    {
        var product = new List<byte>(ProtoStringField(2, "duplicate-settings"));
        product.AddRange(ProtoField(3, ProtoStringField(1, installDirectory)));
        product.AddRange(ProtoField(3, ProtoStringField(1, installDirectory)));
        var baseProductState = ProtoVarintField(1, 1);
        product.AddRange(ProtoField(4, ProtoField(1, baseProductState)));
        return ProtoField(1, product.ToArray());
    }

    private static byte[] ProtoStringField(int fieldNumber, string value) =>
        ProtoField(fieldNumber, Encoding.UTF8.GetBytes(value));

    private static byte[] ProtoField(int fieldNumber, byte[] payload)
    {
        var output = new List<byte>();
        WriteProtoVarint(output, ((ulong)fieldNumber << 3) | 2);
        WriteProtoVarint(output, (ulong)payload.Length);
        output.AddRange(payload);
        return output.ToArray();
    }

    private static byte[] ProtoVarintField(int fieldNumber, ulong value)
    {
        var output = new List<byte>();
        WriteProtoVarint(output, ((ulong)fieldNumber << 3) | 0);
        WriteProtoVarint(output, value);
        return output.ToArray();
    }

    private static byte[] ProtoFixed32Field(int fieldNumber, byte[] payload)
    {
        if (payload.Length != 4) throw new ArgumentException("A protobuf fixed32 payload must contain four bytes.", nameof(payload));
        var output = new List<byte>();
        WriteProtoVarint(output, ((ulong)fieldNumber << 3) | 5);
        output.AddRange(payload);
        return output.ToArray();
    }

    private static void WriteProtoVarint(List<byte> output, ulong value)
    {
        while (value > 0x7F)
        {
            output.Add((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }
        output.Add((byte)value);
    }

    private static void TestAdditionalStoreFixtureScanning()
    {
        var root = Path.Combine(_dataDirectory, "AdditionalStoreFixtures");
        var ubisoftDirectory = Path.Combine(root, "Ubisoft", "Far Cry Fixture");
        var eaDirectory = Path.Combine(root, "EA", "Apex Legends");
        var eaDtdDirectory = Path.Combine(root, "EA", "DTD Rejected");
        var rockstarDirectory = Path.Combine(root, "Rockstar", "Grand Theft Auto V");
        Directory.CreateDirectory(ubisoftDirectory);
        Directory.CreateDirectory(Path.Combine(eaDirectory, "__Installer"));
        Directory.CreateDirectory(Path.Combine(eaDtdDirectory, "__Installer"));
        Directory.CreateDirectory(rockstarDirectory);
        File.WriteAllText(Path.Combine(eaDirectory, "__Installer", "installerdata.xml"),
            "<installer><contentID>OFB-EAST-123456</contentID></installer>", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(eaDtdDirectory, "__Installer", "installerdata.xml"),
            "<!DOCTYPE installer [<!ENTITY x SYSTEM 'file:///does-not-exist'>]><installer><contentID>&x;</contentID></installer>",
            new UTF8Encoding(false));
        File.WriteAllBytes(Path.Combine(rockstarDirectory, "GTA5.exe"), new byte[] { 0x4D, 0x5A });

        static StoreRegistryEntry Entry(string name, params (string Key, string Value)[] values) =>
            new(name, values.ToDictionary(item => item.Key, item => item.Value, StringComparer.OrdinalIgnoreCase));

        var ubisoftEntries = new[]
        {
            Entry("12345", ("InstallDir", Path.Combine(root, "Ubisoft", "missing"))),
            Entry("12345", ("InstallDir", ubisoftDirectory)),
            Entry("12345", ("InstallDir", ubisoftDirectory))
        };
        var uninstallEntries = new[]
        {
            Entry("UbisoftGame_12345", ("DisplayName", "Far Cry Fixture"))
        };
        var ubisoft = AdditionalStoreScanner.ScanUbisoftConnectFromEntries(ubisoftEntries, uninstallEntries);
        Assert(ubisoft.Count == 1 && ubisoft[0].Title == "Far Cry Fixture"
            && ubisoft[0].DiscoveryKey == "ubisoft:12345",
            "Ubisoft fixture should ignore an invalid duplicate before accepting and deduplicating the valid install.");
        var ubisoftAlternateDirectory = Path.Combine(root, "Ubisoft", "Far Cry Fixture Alternate");
        Directory.CreateDirectory(ubisoftAlternateDirectory);
        var ambiguousUbisoft = AdditionalStoreScanner.ScanUbisoftConnectFromEntries(new[]
        {
            Entry("12345", ("InstallDir", ubisoftDirectory)),
            Entry("12345", ("InstallDir", ubisoftAlternateDirectory))
        }, uninstallEntries);
        Assert(ambiguousUbisoft.Count == 0,
            "Ubisoft fixture must reject a game ID that maps to multiple valid install directories.");

        var eaEntries = new[]
        {
            Entry("apex-first-invalid", ("InstallDir", Path.Combine(root, "EA", "missing")), ("DisplayName", "Apex Legends")),
            Entry("apex-valid", ("InstallDir", eaDirectory), ("DisplayName", "Apex Legends")),
            Entry("apex-duplicate", ("InstallDir", eaDirectory), ("DisplayName", "Apex Legends Duplicate")),
            Entry("dtd-invalid", ("InstallDir", eaDtdDirectory), ("DisplayName", "Unlisted Fixture Game"))
        };
        var ea = AdditionalStoreScanner.ScanEaAppFromEntries(eaEntries);
        Assert(ea.Count == 1 && ea[0].LaunchUri?.Contains("OFB-EAST-123456", StringComparison.OrdinalIgnoreCase) == true,
            "EA fixture should accept the valid Content ID, deduplicate its directory and reject DTD-only identity.");
        var eaAlternateDirectory = Path.Combine(root, "EA", "Apex Legends Alternate");
        Directory.CreateDirectory(Path.Combine(eaAlternateDirectory, "__Installer"));
        File.WriteAllText(Path.Combine(eaAlternateDirectory, "__Installer", "installerdata.xml"),
            "<installer><contentID>OFB-EAST-123456</contentID></installer>", new UTF8Encoding(false));
        var ambiguousEa = AdditionalStoreScanner.ScanEaAppFromEntries(new[]
        {
            Entry("apex-one", ("InstallDir", eaDirectory), ("DisplayName", "Apex Legends")),
            Entry("apex-two", ("InstallDir", eaAlternateDirectory), ("DisplayName", "Apex Legends"))
        });
        Assert(ambiguousEa.Count == 0,
            "EA fixture must reject a Content ID that maps to multiple distinct install directories.");

        var rockstarEntries = new[]
        {
            Entry("gta-v", ("DisplayName", "Grand Theft Auto V"), ("Publisher", "Rockstar Games"), ("InstallLocation", rockstarDirectory)),
            Entry("gta-v-duplicate", ("DisplayName", "Grand Theft Auto V"), ("Publisher", "Rockstar Games"), ("InstallLocation", rockstarDirectory)),
            Entry("launcher", ("DisplayName", "Rockstar Games Launcher"), ("Publisher", "Rockstar Games"), ("InstallLocation", rockstarDirectory))
        };
        var rockstar = AdditionalStoreScanner.ScanRockstarFromEntries(rockstarEntries);
        Assert(rockstar.Count == 1 && rockstar[0].Source == "rockstar"
            && string.Equals(rockstar[0].Path, Path.GetFullPath(Path.Combine(rockstarDirectory, "GTA5.exe")), StringComparison.OrdinalIgnoreCase),
            "Rockstar fixture should import the verified game executable once and ignore launcher entries.");

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        AssertThrows<OperationCanceledException>(
            () => AdditionalStoreScanner.ScanUbisoftConnectFromEntries(ubisoftEntries, uninstallEntries, canceled.Token),
            "Ubisoft fixture scanning must propagate cancellation.");
    }

    private static void TestStoreScannerIsolationDiagnostics()
    {
        var laterScannerRan = false;
        var result = GameLibraryScanner.ScanSources(new[]
        {
            new StoreScanRegistration("Broken fixture", "broken", _ =>
                throw new InvalidOperationException("synthetic store failure")),
            new StoreScanRegistration("Steam fixture", "steam", _ =>
            {
                laterScannerRan = true;
                return new List<LibraryItemDto>
                {
                    new() { Id = "valid-steam", Title = "Valid Steam Fixture", Source = "steam", ItemType = "game" },
                    new() { Id = "wrong-source", Title = "Wrong Source Fixture", Source = "epic", ItemType = "game" },
                    null!
                };
            }),
            new StoreScanRegistration("Duplicate Steam fixture", "steam", _ =>
                new List<LibraryItemDto> { new() { Id = "duplicate", Title = "Duplicate", Source = "steam" } }),
            new StoreScanRegistration("Invalid fixture", "bad/source", _ => new List<LibraryItemDto>())
        });

        Assert(laterScannerRan, "A failed provider prevented the next store scanner from running.");
        Assert(result.Items.Count == 1 && result.Items[0].Id == "valid-steam",
            "Provider results with null or mismatched source tags were not rejected.");
        Assert(result.DetectedBySource.GetValueOrDefault("broken") == 0
            && result.DetectedBySource.GetValueOrDefault("steam") == 1,
            "Per-source detection counts did not match accepted results.");
        Assert(result.DiagnosticsBySource["broken"].Status == StoreScanStatus.Failed
            && result.DiagnosticsBySource["broken"].ErrorMessage?.Contains("synthetic store failure", StringComparison.Ordinal) == true,
            "A failed provider did not retain its failure diagnostic.");
        Assert(result.DiagnosticsBySource["steam"].Status == StoreScanStatus.Completed
            && result.DiagnosticsBySource["steam"].RejectedCount == 2,
            "A completed provider did not report rejected source-tagged results.");
        Assert(result.DiagnosticsBySource.Values.All(item => item.DurationMilliseconds >= 0),
            "A provider diagnostic contained a negative duration.");
        Assert(result.Warnings.Any(warning => warning.Contains("duplicate store source key", StringComparison.OrdinalIgnoreCase))
            && result.Warnings.Any(warning => warning.Contains("invalid or empty store source key", StringComparison.OrdinalIgnoreCase)),
            "Duplicate and invalid store registrations were not reported.");
    }

    private static void TestStoreScannerCancellation()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var executed = false;
        AssertThrows<OperationCanceledException>(
            () => GameLibraryScanner.ScanSources(new[]
            {
                new StoreScanRegistration("Never run", "never", _ =>
                {
                    executed = true;
                    return new List<LibraryItemDto>();
                })
            }, canceled.Token),
            "A canceled store scan must propagate OperationCanceledException.");
        Assert(!executed, "A provider ran after the scan cancellation token was already canceled.");
    }

    private static void TestGameProcessIdentityPidReuse()
    {
        var started = new DateTime(2026, 11, 30, 2, 0, 0, DateTimeKind.Utc);
        var identity = GameProcessIdentity.Create(4242, started);
        Assert(identity.Matches(4242, started), "The same PID and creation time should match.");
        Assert(!identity.Matches(4242, started.AddSeconds(1)), "A reused PID with a different creation time must not match.");
        Assert(!identity.Matches(4243, started), "A different PID must not match.");
        Assert(identity.Matches(4242, started.ToLocalTime()), "Equivalent local and UTC timestamps should normalize to the same identity.");
    }

    private static void TestResourceGovernorEligibility()
    {
        var started = new DateTime(2026, 12, 1, 4, 0, 0, DateTimeKind.Utc);
        var protectedGame = GameProcessIdentity.Create(1200, started);
        var background = GameProcessIdentity.Create(1201, started.AddSeconds(1));
        var protectedSet = new HashSet<GameProcessIdentity> { protectedGame };
        var selectedPath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "YandexMusic", "YandexMusic.exe"));
        var otherPath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Other", "YandexMusic.exe"));
        var selectedRule = new BackgroundProcessRuleDto
        {
            ProcessName = "YandexMusic",
            ExecutablePath = selectedPath,
            Action = "belownormal"
        };
        var selectedRules = new[] { selectedRule };
        var noRules = Array.Empty<BackgroundProcessRuleDto>();

        Assert(!ResourceGovernorService.ShouldThrottleCandidate(
            protectedGame.ProcessId, 1, 77, 1, ProcessPriorityClass.Normal,
            "examplegame", selectedPath, protectedGame, protectedSet, selectedRules),
            "A verified game process must never be throttled.");
        Assert(!ResourceGovernorService.ShouldThrottleCandidate(
            background.ProcessId, 1, 77, 1, ProcessPriorityClass.Normal,
            "YandexMusic", selectedPath, background, protectedSet, noRules),
            "Unknown applications must remain unchanged when no explicit rule exists.");
        Assert(ResourceGovernorService.ShouldThrottleCandidate(
            background.ProcessId, 1, 77, 1, ProcessPriorityClass.Normal,
            "YandexMusic", selectedPath, background, protectedSet, selectedRules),
            "An exact user-selected Yandex Music executable may be lowered.");
        Assert(!ResourceGovernorService.ShouldThrottleCandidate(
            background.ProcessId, 1, 77, 1, ProcessPriorityClass.Normal,
            "YandexMusic", otherPath, background, protectedSet, selectedRules),
            "Another executable with the same process name must not inherit the rule.");
        Assert(!ResourceGovernorService.ShouldThrottleCandidate(
            background.ProcessId, 1, 77, 1, ProcessPriorityClass.Normal,
            "Discord", Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Discord.exe")), background,
            protectedSet, new[] { new BackgroundProcessRuleDto { ProcessName = "Discord", ExecutablePath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Discord.exe")), Action = "belownormal" } }),
            "Discord must remain protected even if an explicit lowering rule is supplied.");
        Assert(!ResourceGovernorService.ShouldThrottleCandidate(
            background.ProcessId, 2, 77, 1, ProcessPriorityClass.Normal,
            "YandexMusic", selectedPath, background, protectedSet, selectedRules),
            "Processes belonging to another Windows session must remain untouched.");
        Assert(!ResourceGovernorService.ShouldThrottleCandidate(
            background.ProcessId, 1, 77, 1, ProcessPriorityClass.Normal,
            "YandexMusic", selectedPath, background, protectedSet,
            new[] { new BackgroundProcessRuleDto { ProcessName = "YandexMusic", ExecutablePath = selectedPath, Action = "keep" } }),
            "A Keep rule must leave the exact application untouched.");
        Assert(!ResourceGovernorService.ShouldThrottleCandidate(
            4, 1, 77, 1, ProcessPriorityClass.Normal,
            "System", selectedPath, background, protectedSet, selectedRules),
            "The System process must never be throttled.");
        Assert(!ResourceGovernorService.ShouldThrottleCandidate(
            background.ProcessId, 1, 77, 1, ProcessPriorityClass.Idle,
            "YandexMusic", selectedPath, background, protectedSet, selectedRules),
            "An already-low priority must not be changed.");
        Assert(!ResourceGovernorService.ShouldThrottleCandidate(
            background.ProcessId, 1, 77, 1, ProcessPriorityClass.AboveNormal,
            "YandexMusic", selectedPath, background, protectedSet, selectedRules),
            "An intentionally above-normal process must not be demoted.");
        Assert(!ResourceGovernorService.ShouldThrottleCandidate(
            background.ProcessId, 1, 77, 1, ProcessPriorityClass.High,
            "YandexMusic", selectedPath, background, protectedSet, selectedRules),
            "An intentionally high-priority process must not be demoted.");
    }

    private static void TestResourceGovernorProcessLifetime()
    {
        using var current = Process.GetCurrentProcess();
        var started = current.StartTime.ToUniversalTime();
        var identity = GameProcessIdentity.Create(current.Id, started);
        var staleIdentity = GameProcessIdentity.Create(current.Id, started.AddSeconds(1));

        Assert(ResourceGovernorService.IsSameProcessInstance(current, identity),
            "A pinned Process handle and matching creation timestamp should identify the current process.");
        Assert(!ResourceGovernorService.IsSameProcessInstance(current, staleIdentity),
            "A stale creation timestamp must reject a PID that represents another process lifetime.");
    }

    private static void TestResourceGovernorJournalValidation()
    {
        var executable = Path.Combine(Path.GetTempPath(), "AetherGame.exe");
        var valid = new ResourceGovernorService.JournalEntry(
            1200, new DateTime(2026, 12, 1, 4, 0, 0, DateTimeKind.Utc).Ticks,
            1, executable, "AetherGame", (int)ProcessPriorityClass.Normal);
        Assert(ResourceGovernorService.IsValidJournalEntry(valid),
            "A valid, path-bound Normal-priority rollback entry should be accepted.");
        Assert(!ResourceGovernorService.IsValidJournalEntry(valid with { ProcessId = 4 }),
            "System PID 4 must never be accepted for recovery.");
        Assert(!ResourceGovernorService.IsValidJournalEntry(valid with { ExecutablePath = "AetherGame.exe" }),
            "A relative executable path must never be accepted for recovery.");
        Assert(!ResourceGovernorService.IsValidJournalEntry(valid with { OriginalPriority = (int)ProcessPriorityClass.AboveNormal }),
            "Only Normal-priority background processes may be modified by the governor.");
        Assert(!ResourceGovernorService.IsValidJournalEntry(valid with { OriginalPriority = (int)ProcessPriorityClass.High }),
            "A recovery entry must not restore an unsupported or elevated original priority.");
        Assert(!ResourceGovernorService.IsValidJournalEntry(valid with { SessionId = -1 }),
            "A negative Windows session ID must be rejected.");
    }

    private static void TestResourceGovernorOptInLifecycle()
    {
        Assert(!SettingsService.Current.ResourceGovernorEnabled,
            "The governor should start disabled in the isolated fresh-install profile.");
        var rejectedWithoutRule = false;
        try { ResourceGovernorService.Enabled = true; }
        catch (InvalidOperationException) { rejectedWithoutRule = true; }
        Assert(rejectedWithoutRule && !SettingsService.Current.ResourceGovernorEnabled,
            "The governor must refuse to enable without an explicit BelowNormal rule.");

        SettingsService.Current.BackgroundProcessRules.Add(new BackgroundProcessRuleDto
        {
            ProcessName = "RegressionFixture",
            ExecutablePath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "RegressionFixture.exe")),
            Action = "belownormal"
        });
        Assert(SettingsService.TrySave(), "The explicit test application rule should be persisted before enabling the governor.");
        ResourceGovernorService.Enabled = true;
        Assert(SettingsService.Current.ResourceGovernorEnabled,
            "Enabling the governor should persist the opt-in setting once an explicit app is selected.");
        Assert(ResourceGovernorService.Status.Contains("Ожидание", StringComparison.Ordinal),
            "With no tracked game session, enabled governor status should report that it is waiting.");

        ResourceGovernorService.Enabled = false;
        Assert(!SettingsService.Current.ResourceGovernorEnabled,
            "Disabling the governor should persist the opt-out setting.");
        Assert(ResourceGovernorService.Status == "Снижение фоновой нагрузки выключено",
            "Disabled governor status should not imply that background processes are being modified.");
        SettingsService.Current.BackgroundProcessRules.Clear();
        Assert(SettingsService.TrySave(), "The temporary explicit test rule should be removed from the isolated profile.");
    }

    private static void TestConcurrentGameProcessOwnership()
    {
        var started = new DateTime(2026, 11, 30, 2, 0, 0, DateTimeKind.Utc);
        var rootGame = GameProcessIdentity.Create(810, started.AddSeconds(1));
        var nestedGame = GameProcessIdentity.Create(811, started.AddSeconds(2));
        var exactGame = GameProcessIdentity.Create(812, started.AddSeconds(3));
        var siblingPath = GameProcessIdentity.Create(813, started.AddSeconds(4));
        var ignoredHelper = GameProcessIdentity.Create(814, started.AddSeconds(5));
        var strictFolderSibling = GameProcessIdentity.Create(815, started.AddSeconds(6));
        var processStartedBeforeLateLaunch = GameProcessIdentity.Create(816, started.AddSeconds(7));

        var targets = new[]
        {
            new GameProcessTarget("library-root", @"C:\Games"),
            new GameProcessTarget("nested-game", @"C:\Games\Nested"),
            new GameProcessTarget("exact-game", @"C:\Games\Nested\Game", @"C:\Games\Nested\Game\Bin\Game.exe"),
            new GameProcessTarget("sibling-root", @"C:\Games2"),
            new GameProcessTarget("late-nested", @"C:\Games\Late", LaunchRequestedUtc: started.AddSeconds(20))
        };
        var candidates = new[]
        {
            new GameProcessCandidate(rootGame, @"C:\Games\Alpha\Alpha.exe"),
            new GameProcessCandidate(nestedGame, @"C:\Games\Nested\Other\Other.exe"),
            new GameProcessCandidate(exactGame, @"c:\games\nested\game\bin\game.exe"),
            new GameProcessCandidate(siblingPath, @"C:\Games2\Example\Example.exe"),
            new GameProcessCandidate(ignoredHelper, @"C:\Games\Nested\Game\Bin\CrashReporter.exe", IsIgnoredHelper: true),
            new GameProcessCandidate(strictFolderSibling, @"C:\Games\Nested\Game\Bin\Auxiliary.exe"),
            new GameProcessCandidate(processStartedBeforeLateLaunch, @"C:\Games\Late\AlreadyRunning.exe")
        };

        var assignments = GameProcessMatchResolver.Assign(targets, candidates);
        Assert(assignments["library-root"].Contains(rootGame), "A process in the broad root was not assigned.");
        Assert(assignments["nested-game"].Contains(nestedGame), "A process was not assigned to the deepest matching directory.");
        Assert(assignments["exact-game"].Contains(exactGame), "An exact executable match did not win over containing directories.");
        Assert(assignments["sibling-root"].Contains(siblingPath), "A sibling directory with a common string prefix was not matched by path boundary.");
        Assert(assignments["nested-game"].Contains(strictFolderSibling), "A strict executable target incorrectly captured a different EXE from its folder.");
        Assert(assignments["library-root"].Contains(processStartedBeforeLateLaunch)
            && !assignments["late-nested"].Contains(processStartedBeforeLateLaunch),
            "A process created before a newer launch request was incorrectly stolen from the existing game target.");
        Assert(!assignments.Values.Any(set => set.Contains(ignoredHelper)), "An ignored helper was assigned to a game.");

        var allAssigned = assignments.Values.SelectMany(set => set).ToArray();
        Assert(allAssigned.Length == allAssigned.Distinct().Count(), "One process identity was assigned to more than one game.");
    }

    private static void TestAmbiguousGameProcessOwnership()
    {
        var started = new DateTime(2026, 11, 30, 2, 0, 0, DateTimeKind.Utc);
        var process = GameProcessIdentity.Create(820, started.AddSeconds(1));
        var targets = new[]
        {
            new GameProcessTarget("first", @"C:\Games\Shared"),
            new GameProcessTarget("second", @"C:\Games\Shared")
        };
        var assignments = GameProcessMatchResolver.Assign(
            targets,
            new[] { new GameProcessCandidate(process, @"C:\Games\Shared\Game.exe") });
        Assert(assignments.Values.All(set => set.Count == 0),
            "An equally specific process match must remain unassigned instead of double-counting play time.");

        var duplicatedIdentity = GameProcessIdentity.Create(821, started.AddSeconds(2));
        var duplicatedSnapshotAssignments = GameProcessMatchResolver.Assign(
            new[] { new GameProcessTarget("single", @"C:\Games") },
            new[]
            {
                new GameProcessCandidate(duplicatedIdentity, @"C:\Games\One.exe"),
                new GameProcessCandidate(duplicatedIdentity, @"C:\Games\Two.exe")
            });
        Assert(duplicatedSnapshotAssignments["single"].Count == 0,
            "A repeated process identity with conflicting paths must be discarded.");

        AssertThrows<ArgumentException>(
            () => GameProcessMatchResolver.Assign(
                new[]
                {
                    new GameProcessTarget("duplicate", @"C:\Games\A"),
                    new GameProcessTarget("duplicate", @"C:\Games\B")
                },
                Array.Empty<GameProcessCandidate>()),
            "Duplicate active tracking keys must be rejected.");
    }

    private static void TestPreviouslyVerifiedProcessRetention()
    {
        var started = new DateTime(2026, 11, 30, 2, 0, 0, DateTimeKind.Utc);
        var verified = GameProcessIdentity.Create(830, started.AddSeconds(1));
        var verifiedButAssignedElsewhere = GameProcessIdentity.Create(831, started.AddSeconds(2));
        var noLongerObserved = GameProcessIdentity.Create(832, started.AddSeconds(3));
        var retained = GameProcessMatchResolver.RetainPreviouslyVerified(
            new[] { verified, verifiedButAssignedElsewhere, noLongerObserved },
            new[] { verified, verifiedButAssignedElsewhere },
            new[] { verifiedButAssignedElsewhere });

        Assert(retained.SetEquals(new[] { verified }),
            "Only a previously verified identity still observed by Windows and not assigned elsewhere should be retained.");
    }

    private static void TestProcessLineageResolver()
    {
        var requested = new DateTime(2026, 11, 30, 2, 0, 0, DateTimeKind.Utc);
        var root = GameProcessIdentity.Create(100, requested.AddSeconds(1));
        var child = GameProcessIdentity.Create(200, requested.AddSeconds(2));
        var grandchild = GameProcessIdentity.Create(300, requested.AddSeconds(3));
        var unrelated = GameProcessIdentity.Create(400, requested.AddSeconds(4));
        var nodes = new[]
        {
            new ProcessTreeNode(root, 10),
            new ProcessTreeNode(child, root.ProcessId),
            new ProcessTreeNode(grandchild, child.ProcessId),
            new ProcessTreeNode(unrelated, 999)
        };

        var descendants = ProcessLineageResolver.ResolveDescendants(nodes, new[] { root }, requested);
        Assert(descendants.Contains(child), "A verified direct child was not associated with its game root.");
        Assert(descendants.Contains(grandchild), "A verified grandchild was not associated with its game root.");
        Assert(!descendants.Contains(root), "The root process must not be returned as its own descendant.");
        Assert(!descendants.Contains(unrelated), "An unrelated process was incorrectly associated with the game.");

        var shallow = ProcessLineageResolver.ResolveDescendants(nodes, new[] { root }, requested, maxDepth: 1);
        Assert(shallow.Contains(child) && !shallow.Contains(grandchild),
            "The configured process lineage depth was not enforced.");

        var bounded = ProcessLineageResolver.ResolveDescendants(
            nodes, new[] { root }, requested, maxDepth: 4, maxProcesses: 1);
        Assert(bounded.Count == 1 && bounded.Contains(child),
            "The configured maximum number of descendants was not enforced.");
    }

    private static void TestProcessLineageSafetyGuards()
    {
        var requested = new DateTime(2026, 11, 30, 2, 0, 0, DateTimeKind.Utc);
        var root = GameProcessIdentity.Create(500, requested.AddSeconds(20));
        var childBeforeLaunch = GameProcessIdentity.Create(501, requested.AddSeconds(-20));
        var childBeforeParent = GameProcessIdentity.Create(503, requested.AddSeconds(15));
        var childAfterLaunch = GameProcessIdentity.Create(502, requested.AddSeconds(21));
        var childOfReusedPid = GameProcessIdentity.Create(504, requested.AddSeconds(25));
        var replacementParent = GameProcessIdentity.Create(500, requested.AddSeconds(30));

        var reusedPidNodes = new[]
        {
            new ProcessTreeNode(replacementParent, 1),
            new ProcessTreeNode(childOfReusedPid, root.ProcessId)
        };
        var reusedPidResult = ProcessLineageResolver.ResolveDescendants(
            reusedPidNodes, new[] { root }, requested);
        Assert(reusedPidResult.Count == 0,
            "A child was linked through a parent PID whose current process started after the child.");

        var preLaunchNodes = new[]
        {
            new ProcessTreeNode(root, 1),
            new ProcessTreeNode(childBeforeLaunch, root.ProcessId),
            new ProcessTreeNode(childBeforeParent, root.ProcessId),
            new ProcessTreeNode(childAfterLaunch, root.ProcessId)
        };
        var preLaunchResult = ProcessLineageResolver.ResolveDescendants(
            preLaunchNodes, new[] { root }, requested);
        Assert(!preLaunchResult.Contains(childBeforeLaunch),
            "A process created before the launch request was incorrectly linked.");
        Assert(!preLaunchResult.Contains(childBeforeParent),
            "A child created before its parent was incorrectly linked.");
        Assert(preLaunchResult.Contains(childAfterLaunch),
            "A child created after the launch request was not linked.");

        var ambiguousChild = GameProcessIdentity.Create(childAfterLaunch.ProcessId, requested.AddSeconds(22));
        var ambiguousNodes = new[]
        {
            new ProcessTreeNode(root, 1),
            new ProcessTreeNode(childAfterLaunch, root.ProcessId),
            new ProcessTreeNode(ambiguousChild, root.ProcessId)
        };
        var ambiguousResult = ProcessLineageResolver.ResolveDescendants(
            ambiguousNodes, new[] { root }, requested);
        Assert(ambiguousResult.Count == 0,
            "A duplicated PID in the process snapshot must not be used to build lineage.");
    }

    private static void TestProcessLineageIgnoredHelpers()
    {
        var requested = new DateTime(2026, 11, 30, 2, 0, 0, DateTimeKind.Utc);
        var root = GameProcessIdentity.Create(600, requested.AddSeconds(1));
        var ignoredHelper = GameProcessIdentity.Create(601, requested.AddSeconds(2));
        var helperChild = GameProcessIdentity.Create(602, requested.AddSeconds(3));
        var nodes = new[]
        {
            new ProcessTreeNode(root, 1),
            new ProcessTreeNode(ignoredHelper, root.ProcessId, IsIgnored: true),
            new ProcessTreeNode(helperChild, ignoredHelper.ProcessId)
        };

        var descendants = ProcessLineageResolver.ResolveDescendants(nodes, new[] { root }, requested);
        Assert(!descendants.Contains(ignoredHelper), "An ignored updater/helper was included in the game session.");
        Assert(!descendants.Contains(helperChild), "Lineage traversal continued through an ignored helper.");
    }

    private static void TestProcessLineageBoundaryInputs()
    {
        var launchAtMinimum = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        var root = GameProcessIdentity.Create(700, launchAtMinimum.AddSeconds(1));
        var child = GameProcessIdentity.Create(701, launchAtMinimum.AddSeconds(2));
        var minimumResult = ProcessLineageResolver.ResolveDescendants(
            new[] { new ProcessTreeNode(root, 1), new ProcessTreeNode(child, root.ProcessId) },
            new[] { root },
            launchAtMinimum);
        Assert(minimumResult.Contains(child),
            "A launch timestamp close to DateTime.MinValue should not overflow the clock-skew calculation.");

        // Synthetic cycles must terminate because identities are visited once.
        var cyclicRoot = GameProcessIdentity.Create(710, launchAtMinimum.AddSeconds(20));
        var cyclicChild = GameProcessIdentity.Create(711, launchAtMinimum.AddSeconds(21));
        var cyclicGrandchild = GameProcessIdentity.Create(712, launchAtMinimum.AddSeconds(22));
        var cyclicResult = ProcessLineageResolver.ResolveDescendants(
            new[]
            {
                new ProcessTreeNode(cyclicRoot, cyclicGrandchild.ProcessId),
                new ProcessTreeNode(cyclicChild, cyclicRoot.ProcessId),
                new ProcessTreeNode(cyclicGrandchild, cyclicChild.ProcessId)
            },
            new[] { cyclicRoot },
            launchAtMinimum.AddSeconds(19));
        Assert(cyclicResult.Count == 2 && cyclicResult.Contains(cyclicChild) && cyclicResult.Contains(cyclicGrandchild),
            "A cyclic synthetic snapshot should terminate and return each descendant only once.");

        var replacementRoot = GameProcessIdentity.Create(cyclicRoot.ProcessId, launchAtMinimum.AddSeconds(30));
        var ambiguousParentResult = ProcessLineageResolver.ResolveDescendants(
            new[]
            {
                new ProcessTreeNode(cyclicRoot, 1),
                new ProcessTreeNode(replacementRoot, 1),
                new ProcessTreeNode(cyclicChild, cyclicRoot.ProcessId)
            },
            new[] { cyclicRoot },
            launchAtMinimum.AddSeconds(19));
        Assert(ambiguousParentResult.Count == 0,
            "A duplicated parent PID must make the parent edge ambiguous and fail closed.");

        AssertThrows<ArgumentOutOfRangeException>(
            () => ProcessLineageResolver.ResolveDescendants(
                Array.Empty<ProcessTreeNode>(), new[] { root }, launchAtMinimum,
                launchClockSkew: TimeSpan.FromSeconds(-1)),
            "Negative clock skew must be rejected.");
        AssertThrows<ArgumentOutOfRangeException>(
            () => ProcessLineageResolver.ResolveDescendants(
                Array.Empty<ProcessTreeNode>(), new[] { root }, launchAtMinimum,
                maxDepth: 0),
            "A zero lineage depth must be rejected.");
        AssertThrows<ArgumentOutOfRangeException>(
            () => ProcessLineageResolver.ResolveDescendants(
                Array.Empty<ProcessTreeNode>(), new[] { root }, launchAtMinimum,
                maxProcesses: 0),
            "A zero descendant limit must be rejected.");
    }

    private static void AssertThrows<TException>(Action action, string message)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        throw new InvalidOperationException(message);
    }

    private static void TestPriorityBoostIdentityGuards()
    {
        var settings = SettingsService.Current;
        var previousProfile = settings.PerformanceProfile;
        try
        {
            settings.PerformanceProfile = "max";
            SettingsService.Save();
            using var current = Process.GetCurrentProcess();
            var startedAtUtc = current.StartTime.ToUniversalTime();
            var actualPath = current.MainModule?.FileName;
            Assert(!string.IsNullOrWhiteSpace(actualPath), "The regression process executable path was unavailable.");

            var wrongStart = startedAtUtc.AddSeconds(-1);
            var staleLease = PerformanceService.TryBoostGameProcess(current.Id, wrongStart, actualPath!);
            Assert(staleLease is null, "A stale creation timestamp must not receive a priority boost.");

            var wrongPath = Path.Combine(SettingsService.AppDir, "not-the-current-process.exe");
            var pathMismatchLease = PerformanceService.TryBoostGameProcess(current.Id, startedAtUtc, wrongPath);
            Assert(pathMismatchLease is null, "A mismatched executable path must not receive a priority boost.");
        }
        finally
        {
            SettingsService.Current.PerformanceProfile = previousProfile;
            SettingsService.Save();
        }
    }

    private static void TestMalformedPluginCatalogEntry()
    {
        var pluginRoot = PluginManager.PluginDirectory;
        Assert(Path.GetFullPath(pluginRoot).StartsWith(Path.GetFullPath(_dataDirectory) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase),
            "PluginManager escaped the isolated regression data directory.");
        var pluginFolder = Path.Combine(pluginRoot, "bad-plugin");
        Directory.CreateDirectory(pluginFolder);
        File.WriteAllText(Path.Combine(pluginFolder, "plugin.json"),
            "{\"id\":\"../outside\",\"name\":\"Bad Plugin\",\"version\":\"1.0.0\",\"entryAssembly\":\"bad.dll\",\"entryType\":\"Bad.Entry\",\"enabled\":true}",
            new UTF8Encoding(false));

        var entry = PluginManager.GetCatalog().SingleOrDefault(item => item.Id == "bad-plugin");
        if (entry is null) throw new InvalidOperationException("The invalid plugin folder was not included in the catalog.");
        Assert(!entry.CanToggle, "A plugin with an invalid manifest was incorrectly toggleable.");
        Assert(entry.Status.Contains("Ошибка манифеста", StringComparison.OrdinalIgnoreCase),
            "The catalog did not explain why the plugin was rejected.");

        var asyncEntry = PluginManager.GetCatalogAsync().GetAwaiter().GetResult()
            .SingleOrDefault(item => item.Id == "bad-plugin");
        Assert(asyncEntry is not null && !asyncEntry.CanToggle,
            "The asynchronous catalogue did not preserve validation state for a rejected plugin.");
    }

    private static void TestPluginExecutionModeValidation()
    {
        var pluginRoot = PluginManager.PluginDirectory;
        var pluginFolder = Path.Combine(pluginRoot, "unknown-mode-plugin");
        Directory.CreateDirectory(pluginFolder);
        File.WriteAllBytes(Path.Combine(pluginFolder, "Plugin.dll"), new byte[] { 0x4D, 0x5A, 0x01, 0x02 });
        File.WriteAllText(Path.Combine(pluginFolder, "plugin.json"),
            "{\"id\":\"unknown-mode-plugin\",\"name\":\"Unknown Mode\",\"version\":\"1.0.0\",\"entryAssembly\":\"Plugin.dll\",\"entryType\":\"Example.Entry\",\"enabled\":false,\"executionMode\":\"unknown\"}",
            new UTF8Encoding(false));

        var entry = PluginManager.GetCatalog().SingleOrDefault(item => item.Id == "unknown-mode-plugin");
        Assert(entry is not null && !entry.CanToggle,
            "A plugin with an unknown executionMode was incorrectly accepted.");
        Assert(entry!.Status.Contains("executionMode", StringComparison.OrdinalIgnoreCase),
            "The catalog did not explain the unsupported plugin execution mode.");
    }

    private static void TestPluginCatalogAsyncCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = false;
        try
        {
            _ = PluginManager.GetCatalogAsync(cancellation.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) { cancelled = true; }
        Assert(cancelled, "A pre-cancelled catalogue request performed work instead of cancelling.");
    }

    private static void TestPluginToggleRejectsPathTraversal()
    {
        var pluginRoot = PluginManager.PluginDirectory;
        var parentManifest = Path.Combine(Directory.GetParent(pluginRoot)!.FullName, "plugin.json");
        const string sentinel = "{\"id\":\"parent-marker\",\"enabled\":true}";
        File.WriteAllText(parentManifest, sentinel, new UTF8Encoding(false));

        PluginManager.SetEnabled("..", enabled: false);
        var after = File.ReadAllText(parentManifest, new UTF8Encoding(false));
        Assert(after == sentinel, "A traversal plugin ID modified a file outside the plugin directory.");
    }

    private static void TestPluginToggleAsyncRejectsPathTraversal()
    {
        var pluginRoot = PluginManager.PluginDirectory;
        var parentManifest = Path.Combine(Directory.GetParent(pluginRoot)!.FullName, "async-plugin.json");
        const string sentinel = "{\"id\":\"async-parent-marker\",\"enabled\":true}";
        File.WriteAllText(parentManifest, sentinel, new UTF8Encoding(false));

        var changed = PluginManager.SetEnabledAsync("../outside", enabled: false).GetAwaiter().GetResult();
        Assert(!changed, "The asynchronous plugin toggle accepted a traversal ID.");
        var after = File.ReadAllText(parentManifest, new UTF8Encoding(false));
        Assert(after == sentinel, "The asynchronous traversal attempt modified a file outside the plugin directory.");
    }

    private static void TestPluginToggleAsyncUpdatesValidManifest()
    {
        var pluginRoot = PluginManager.PluginDirectory;
        var pluginFolder = Path.Combine(pluginRoot, "async-good-plugin");
        Directory.CreateDirectory(pluginFolder);
        File.WriteAllBytes(Path.Combine(pluginFolder, "Plugin.dll"), new byte[] { 0x4D, 0x5A, 0x01, 0x02 });
        var manifestPath = Path.Combine(pluginFolder, "plugin.json");
        File.WriteAllText(manifestPath,
            "{\"id\":\"async-good-plugin\",\"name\":\"Async Good Plugin\",\"version\":\"1.0.0\",\"entryAssembly\":\"Plugin.dll\",\"entryType\":\"Example.Entry\",\"enabled\":false}",
            new UTF8Encoding(false));

        var candidate = PluginManager.GetCatalogAsync().GetAwaiter().GetResult()
            .SingleOrDefault(item => item.Id == "async-good-plugin");
        Assert(candidate is not null && candidate.CanToggle,
            "The valid plugin fixture was not accepted by asynchronous catalogue validation.");
        Assert(candidate!.ExecutionMode == "inProcess",
            "A legacy plugin manifest without executionMode did not retain in-process compatibility.");
        var changed = PluginManager.SetEnabledAsync("async-good-plugin", enabled: true).GetAwaiter().GetResult();
        Assert(changed, "The asynchronous toggle did not update a valid plugin manifest.");
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifestPath, new UTF8Encoding(false)));
        Assert(document.RootElement.GetProperty("enabled").GetBoolean(),
            "The asynchronous toggle did not persist enabled=true.");
        var reset = PluginManager.SetEnabledAsync("async-good-plugin", enabled: false).GetAwaiter().GetResult();
        Assert(reset, "The asynchronous toggle could not restore the test plugin to disabled state.");
        Assert(!Directory.EnumerateFiles(pluginFolder, ".plugin.json.*.tmp").Any(),
            "The atomic manifest temporary file was not cleaned up.");
    }

    private static void TestPluginAssemblyPathTraversal()
    {
        var pluginRoot = PluginManager.PluginDirectory;
        var pluginFolder = Path.Combine(pluginRoot, "escape-plugin");
        Directory.CreateDirectory(pluginFolder);
        File.WriteAllText(Path.Combine(pluginFolder, "plugin.json"),
            "{\"id\":\"escape-plugin\",\"name\":\"Escape Plugin\",\"version\":\"1.0.0\",\"entryAssembly\":\"../escape.dll\",\"entryType\":\"Example.Entry\",\"enabled\":true}",
            new UTF8Encoding(false));

        var entry = PluginManager.GetCatalog().SingleOrDefault(item => item.Id == "escape-plugin");
        if (entry is null) throw new InvalidOperationException("The path-traversal plugin folder was not included in the catalog.");
        Assert(!entry.CanToggle, "A plugin assembly path escaping its folder was incorrectly toggleable.");
        Assert(entry.Status.Contains("Ошибка манифеста", StringComparison.OrdinalIgnoreCase),
            "The catalog did not explain why the assembly path was rejected.");
    }

    private static void TestPluginInitializationIsShared()
    {
        var workerExecutable = Environment.GetEnvironmentVariable("AETHER_PLUGIN_WORKER_EXECUTABLE");
        var workerFixtureEnabled = !string.IsNullOrWhiteSpace(workerExecutable) && File.Exists(workerExecutable);
        var workerDataDirectory = Path.Combine(_dataDirectory, "PluginData", "isolated-worker-fixture");
        var initializedMarker = Path.Combine(workerDataDirectory, "initialized.txt");
        var shutdownMarker = Path.Combine(workerDataDirectory, "shutdown.txt");

        if (workerFixtureEnabled)
        {
            var pluginFolder = Path.Combine(PluginManager.PluginDirectory, "isolated-worker-fixture");
            Directory.CreateDirectory(pluginFolder);
            var pluginAssembly = System.Reflection.Assembly.GetExecutingAssembly().Location;
            var copiedAssembly = Path.Combine(pluginFolder, "Aether.RegressionTests.dll");
            File.Copy(pluginAssembly, copiedAssembly, overwrite: true);
            var depsPath = Path.ChangeExtension(pluginAssembly, ".deps.json");
            if (File.Exists(depsPath))
                File.Copy(depsPath, Path.Combine(pluginFolder, "Aether.RegressionTests.deps.json"), overwrite: true);
            File.WriteAllText(Path.Combine(pluginFolder, "plugin.json"),
                "{\"id\":\"isolated-worker-fixture\",\"name\":\"Isolated Worker Fixture\",\"version\":\"1.0.0\",\"entryAssembly\":\"Aether.RegressionTests.dll\",\"entryType\":\"WorkerProcessFixturePlugin\",\"enabled\":true,\"executionMode\":\"isolated\"}",
                new UTF8Encoding(false));
        }
        else
        {
            Console.WriteLine("[SKIP] Isolated worker process fixture — built Aether.exe was not supplied by the runner.");
        }

        var first = PluginManager.InitializeAsync();
        var second = PluginManager.InitializeAsync();
        Assert(ReferenceEquals(first, second), "Concurrent callers started more than one plugin initialization pass.");
        first.GetAwaiter().GetResult();
        Assert(PluginManager.StatusText.StartsWith("Плагины:", StringComparison.Ordinal),
            "Plugin initialization did not publish a terminal status.");

        if (workerFixtureEnabled)
        {
            Assert(File.Exists(initializedMarker), "The isolated plugin worker did not initialize the fixture plugin.");
            var workerPidText = File.ReadAllText(initializedMarker, new UTF8Encoding(false)).Trim();
            Assert(int.TryParse(workerPidText, out var workerPid) && workerPid > 0 && workerPid != Environment.ProcessId,
                "The fixture plugin did not execute in a distinct worker process.");
        }

        PluginManager.ShutdownAllAsync().GetAwaiter().GetResult();
        if (workerFixtureEnabled)
        {
            Assert(File.Exists(shutdownMarker), "The isolated plugin worker did not execute ShutdownAsync before exit.");

            // A worker that reports a plugin shutdown exception must not be counted as a
            // successful stop merely because its process exited and the pipe disconnected.
            const string failurePluginId = "isolated-worker-stop-failure";
            var failureFolder = Path.Combine(PluginManager.PluginDirectory, failurePluginId);
            Directory.CreateDirectory(failureFolder);
            var failureAssembly = System.Reflection.Assembly.GetExecutingAssembly().Location;
            File.Copy(failureAssembly, Path.Combine(failureFolder, "Aether.RegressionTests.dll"), overwrite: true);
            var failureDeps = Path.ChangeExtension(failureAssembly, ".deps.json");
            if (File.Exists(failureDeps))
                File.Copy(failureDeps, Path.Combine(failureFolder, "Aether.RegressionTests.deps.json"), overwrite: true);

            var failureSession = OutOfProcessPluginSession.StartAsync(
                failurePluginId, failureFolder, "Aether.RegressionTests.dll",
                "WorkerProcessFailureFixturePlugin",
                Path.Combine(_dataDirectory, "PluginData", failurePluginId),
                TimeSpan.FromSeconds(10), CancellationToken.None).GetAwaiter().GetResult();
            var failedStopWasReported = false;
            try
            {
                failureSession.StopAsync(TimeSpan.FromSeconds(5), CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("exited with code", StringComparison.Ordinal))
            {
                failedStopWasReported = true;
            }
            finally { failureSession.Dispose(); }
            Assert(failedStopWasReported, "A worker shutdown failure was incorrectly reported as a successful stop.");
        }
    }


    private static void TestPluginWorkerProtocolBounds()
    {
        using (var stream = new MemoryStream())
        {
            var outbound = new PluginWorkerMessage
            {
                Kind = "start",
                ProtocolVersion = 1,
                PluginId = "worker-test",
                EntryType = "Example.Plugin"
            };
            PluginWorkerProtocol.WriteAsync(stream, outbound, CancellationToken.None).GetAwaiter().GetResult();
            Assert(stream.Length > sizeof(int) && stream.Length <= PluginWorkerProtocol.MaximumFrameBytes + sizeof(int),
                "The worker protocol emitted an invalid frame size.");
            stream.Position = 0;
            var inbound = PluginWorkerProtocol.ReadAsync(stream, CancellationToken.None).GetAwaiter().GetResult();
            Assert(inbound is not null && inbound.Kind == "start" && inbound.ProtocolVersion == 1
                   && inbound.PluginId == "worker-test" && inbound.EntryType == "Example.Plugin",
                "The worker protocol did not preserve the bounded message payload.");
        }

        using (var oversized = new MemoryStream())
        {
            var header = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(header, PluginWorkerProtocol.MaximumFrameBytes + 1);
            oversized.Write(header, 0, header.Length);
            oversized.Position = 0;
            AssertThrows<InvalidDataException>(
                () => PluginWorkerProtocol.ReadAsync(oversized, CancellationToken.None).GetAwaiter().GetResult(),
                "The worker protocol accepted a frame larger than 64 KiB.");
        }

        using (var truncated = new MemoryStream(new byte[] { 0x10, 0x00 }))
        {
            AssertThrows<EndOfStreamException>(
                () => PluginWorkerProtocol.ReadAsync(truncated, CancellationToken.None).GetAwaiter().GetResult(),
                "The worker protocol accepted a truncated frame header.");
        }
    }

    private static void TestLogRotation()
    {
        var payload = new string('X', 120_000);
        for (var index = 0; index < 50; index++)
            LogService.Info($"Regression log rotation sample {index}: {payload}");

        var current = LogService.CurrentLogFile;
        Assert(File.Exists(current), "Current log file was not created.");
        Assert(File.Exists(current + ".1"), "Log rotation did not create the first rotated file.");
        var maximumExpected = (5L * 1024 * 1024) + (128L * 1024);
        Assert(new FileInfo(current).Length <= maximumExpected, "Current log exceeded its configured bound.");
    }
}


/// <summary>Test-only plugin loaded by the real Aether worker process during Windows regression runs.</summary>
public sealed class WorkerProcessFixturePlugin : IAetherPlugin
{
    private string? _dataDirectory;

    public string Id => "isolated-worker-fixture";
    public string Name => "Isolated Worker Fixture";

    public Task InitializeAsync(AetherPluginContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _dataDirectory = context.DataDirectory;
        Directory.CreateDirectory(_dataDirectory);
        File.WriteAllText(Path.Combine(_dataDirectory, "initialized.txt"), Environment.ProcessId.ToString(), new UTF8Encoding(false));
        context.LogInfo("Worker fixture initialized in a separate process.");
        return Task.CompletedTask;
    }

    public Task ShutdownAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(_dataDirectory))
            File.WriteAllText(Path.Combine(_dataDirectory, "shutdown.txt"), "stopped", new UTF8Encoding(false));
        return Task.CompletedTask;
    }
}


/// <summary>Test-only worker plugin whose shutdown deliberately fails to validate exit-code propagation.</summary>
public sealed class WorkerProcessFailureFixturePlugin : IAetherPlugin
{
    public string Id => "isolated-worker-stop-failure";
    public string Name => "Isolated Worker Failure Fixture";

    public Task InitializeAsync(AetherPluginContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public Task ShutdownAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException("Expected fixture shutdown failure.");
    }
}
