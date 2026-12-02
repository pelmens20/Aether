#!/usr/bin/env python3
"""Dependency-light structural validation for Aether source files.

This is not a compiler or WPF runtime test. It checks XML/XAML well-formedness,
XAML handler references, balanced C#/PowerShell delimiters, JSON assets and the
recovery/rotation contracts that should be reviewed before a Windows build.
"""
from __future__ import annotations

import json
import re
import sys
from pathlib import Path

try:
    from lxml import etree
    from pygments import lex
    from pygments.lexers import CSharpLexer, PowerShellLexer
    from pygments.token import Token
except ImportError as exc:
    print(f"Missing optional validator dependency: {exc}", file=sys.stderr)
    print("Install with: py -m pip install lxml pygments", file=sys.stderr)
    raise SystemExit(2)

ROOT = Path(__file__).resolve().parents[1]
SRC = ROOT / "src" / "Aether"
checks: list[str] = []
errors: list[str] = []


def check(ok: bool, label: str) -> None:
    (checks if ok else errors).append(label)


def check_delimiters(path: Path, lexer_cls, label: str) -> None:
    source = path.read_text(encoding="utf-8-sig")
    pairs = {")": "(", "]": "[", "}": "{"}
    stack: list[str] = []
    mismatch = None
    try:
        for token_type, value in lex(source, lexer_cls()):
            if token_type in Token.Punctuation:
                for char in value:
                    if char in "([{" and char not in "{}":
                        stack.append(char)
                    elif char == "{":
                        stack.append(char)
                    elif char in ")]}":
                        if not stack or stack[-1] != pairs[char]:
                            mismatch = f"unexpected {char}"
                            break
                        stack.pop()
            if mismatch:
                break
    except Exception as exc:  # defensive: lexer failures should be visible
        mismatch = str(exc)
    check(mismatch is None and not stack,
          f"{label}: {path.relative_to(ROOT)}" + (f" ({mismatch or stack})" if mismatch or stack else ""))


# XAML well-formedness, class/code-behind links, names and event handlers.
event_names = {
    "Click", "Loaded", "Closing", "Closed", "SelectionChanged", "TextChanged",
    "KeyDown", "PreviewKeyDown", "MouseDoubleClick", "PreviewMouseRightButtonDown",
    "Opened", "Checked", "Unchecked", "ValueChanged", "Drop", "DragOver", "MouseUp", "MouseDown"
}
all_xaml_names: dict[Path, set[str]] = {}
for xaml_path in sorted(SRC.rglob("*.xaml")):
    try:
        tree = etree.parse(str(xaml_path))
        root = tree.getroot()
        check(True, f"XAML parse: {xaml_path.relative_to(SRC)}")
    except Exception as exc:
        check(False, f"XAML parse: {xaml_path.relative_to(SRC)} ({exc})")
        continue

    x_class = root.get("{http://schemas.microsoft.com/winfx/2006/xaml}Class")
    names: list[str] = []
    for node in root.iter():
        name = node.get("{http://schemas.microsoft.com/winfx/2006/xaml}Name")
        if name:
            names.append(name)
    name_set = set(names)
    all_xaml_names[xaml_path] = name_set
    check(len(names) == len(name_set), f"Unique x:Name values: {xaml_path.name}")

    if not x_class:
        continue
    code_path = xaml_path.with_suffix(".xaml.cs")
    if not code_path.exists():
        check(False, f"Code-behind exists: {xaml_path.name}")
        continue
    code = code_path.read_text(encoding="utf-8-sig")
    short_class = x_class.split(".")[-1]
    check(bool(re.search(r"\bpartial\s+class\s+" + re.escape(short_class) + r"\b", code)),
          f"XAML class link: {short_class}")
    for node in root.iter():
        for attr_name, handler in node.attrib.items():
            local_name = attr_name.split("}")[-1]
            if local_name in event_names:
                check(bool(re.search(r"\b" + re.escape(handler) + r"\s*\(", code)),
                      f"XAML handler {xaml_path.name}:{handler}")

# C# lexical delimiters.
cs_files = sorted(SRC.rglob("*.cs"))
for cs_path in cs_files:
    check_delimiters(cs_path, CSharpLexer, "C# delimiters")

# JSON assets and example manifests.
json_files = sorted(list(SRC.rglob("*.json")) + list((ROOT / "docs" / "examples").rglob("*.json")))
for json_path in json_files:
    try:
        json.loads(json_path.read_text(encoding="utf-8-sig"))
        check(True, f"JSON: {json_path.relative_to(ROOT)}")
    except Exception as exc:
        check(False, f"JSON: {json_path.relative_to(ROOT)} ({exc})")

# Application icon.
ico_path = SRC / "Assets" / "app.ico"
ico = ico_path.read_bytes() if ico_path.exists() else b""
check(len(ico) >= 22 and ico[:4] == b"\x00\x00\x01\x00", "ICO header and payload")

# Ensure controls dynamically resolved by ShellWindow still exist in its XAML.
shell_xaml = SRC / "Desktop" / "ShellWindow.xaml"
shell_code = (SRC / "Desktop" / "ShellWindow.xaml.cs").read_text(encoding="utf-8-sig")
shell_names = all_xaml_names.get(shell_xaml, set())
for control_name in re.findall(r'FindRequiredControl<[^>]+>\("([^"]+)"\)', shell_code):
    check(control_name in shell_names, f"Shell required control exists: {control_name}")
for control_name in re.findall(r'FindName\("([^"]+)"\)', shell_code):
    check(control_name in shell_names, f"Shell optional control exists: {control_name}")

# Settings recovery invariants.
settings_code = (SRC / "Core" / "SettingsService.cs").read_text(encoding="utf-8-sig")
settings_checks = {
    "settings backup path": "BackupFile = PathFile + \".bak\"" in settings_code,
    "interrupted save temp path": "TemporaryFile = PathFile + \".tmp\"" in settings_code,
    "settings artifact state captured before recovery moves": "var hadSettingsArtifacts = File.Exists(PathFile)" in settings_code,
    "settings primary is validated": "TryReadSettingsFile(PathFile" in settings_code,
    "temporary file is validated": "TryReadSettingsFile(temporaryPath" in settings_code,
    "newer complete temp can recover before primary replacement": "IsFileNewerThan(TemporaryFile, PathFile)" in settings_code,
    "recovery timestamp errors are contained": "Could not read settings recovery timestamp" in settings_code,
    "backup is a recovery candidate": "Path: BackupFile, Source: \"backup\"" in settings_code,
    "valid temp and backup sorted by freshness": "OrderByDescending(candidate => candidate.WriteUtc)" in settings_code,
    "corrupt file is preserved": "PreserveFile(PathFile, \"corrupt\")" in settings_code,
    "settings have a size bound": "MaxSettingsFileBytes = 16L * 1024 * 1024" in settings_code,
    "test data override is gated": 'Environment.GetEnvironmentVariable("AETHER_TEST_MODE")' in settings_code and 'string.Equals(testMode, "1", StringComparison.Ordinal)' in settings_code,
    "durable settings flush": "stream.Flush(flushToDisk: true)" in settings_code,
    "primary replacement follows backup attempt": settings_code.find("File.Move(backupTemporaryPath, BackupFile") < settings_code.find("File.Move(temporaryPath, PathFile"),
    "backup not overwritten during backup recovery": "source.Equals(\"primary\"" in settings_code,
}
for label, ok in settings_checks.items():
    check(ok, label)

# Only Game mode remains opt-in, reacts to tracked sessions, and restores shell work afterwards.
only_game_checks = {
    "Only Game mode is disabled by default": "OnlyGameModeEnabled { get; set; } = false" in settings_code,
    "Fresh-install regression asserts Only Game mode is opt-in": "Only Game mode must be opt-in on a fresh install" in (ROOT / "tests" / "Aether.RegressionTests" / "Program.cs").read_text(encoding="utf-8-sig"),
    "Settings regression asserts Only Game mode round-trip": "Only Game mode preference was not preserved" in (ROOT / "tests" / "Aether.RegressionTests" / "Program.cs").read_text(encoding="utf-8-sig"),
    "Only Game mode control exists in XAML": "x:Name=\"OnlyGameModeButton\"" in shell_xaml.read_text(encoding="utf-8-sig"),
    "Only Game mode control is resolved by name": 'FindRequiredControl<Button>("OnlyGameModeButton")' in shell_code,
    "Only Game mode has an explicit toggle handler": "ToggleOnlyGameMode_Click" in shell_code,
    "Only Game mode requires an active tracked session": "_gameSessionTracker.HasActiveSessions" in shell_code,
    "GameSessionTracker exposes a synchronized active-session state": "public bool HasActiveSessions" in (SRC / "Services" / "GameSessionTracker.cs").read_text(encoding="utf-8-sig") and "lock (_gate)" in (SRC / "Services" / "GameSessionTracker.cs").read_text(encoding="utf-8-sig"),
    "Only Game mode stops nonessential shell timers": all(token in shell_code for token in ("_clockTimer.Stop();", "_monitorTimer.Stop();", "_autoScanTimer.Stop();")),
    "Only Game mode cancels automatic scanning": "_onlyGameModeScanCts.Cancel()" in shell_code,
    "Automatic scan is linked to mode cancellation": "_onlyGameModeScanCts.Token" in shell_code,
    "Startup applies Only Game mode before scheduling automatic scans": shell_code.find('RunStartupStep("only game mode state"') < shell_code.find('RunStartupStep("automatic scan configuration"'),
    "Automatic scan does not restart while Only Game mode is active": "AutoScanEnabled && !_isClosing && !_onlyGameModeActive" in shell_code,
    "Automatic scan due-at-start uses the cancellable path": "_ = RunAutomaticLibraryScanAsync();" in shell_code,
    "Only Game mode restores shell timers": all(token in shell_code for token in ("_clockTimer.Start();", "_monitorTimer.Start();", "ConfigureAutoScan(scanIfDue: false);")),
    "Only Game mode preserves the previous window state": "_onlyGameModePreviousWindowState = WindowState" in shell_code,
    "Game launch defers window minimization to confirmed Only Game mode": "&& !SettingsService.Current.OnlyGameModeEnabled" in shell_code,
    "Only Game mode restores the shell window only when it minimized it": "_onlyGameModeMinimizedWindow && WindowState == WindowState.Minimized" in shell_code,
}
for label, ok in only_game_checks.items():
    check(ok, label)

# Stage 3.9 process lifetime identity and safe priority management.
process_identity_code = (SRC / "Services" / "GameProcessIdentity.cs").read_text(encoding="utf-8-sig")
process_tracker_code = (SRC / "Services" / "GameSessionTracker.cs").read_text(encoding="utf-8-sig")
performance_code = (SRC / "System" / "PerformanceService.cs").read_text(encoding="utf-8-sig")
process_checks = {
    "Game process identity includes PID and UTC creation time": "record struct GameProcessIdentity(int ProcessId, long StartTimeUtcTicks)" in process_identity_code,
    "Game process identity rejects reused PIDs": "ProcessId != processId" in process_identity_code and "StartTimeUtcTicks == utc.Ticks" in process_identity_code,
    "Tracker captures PID, creation time, executable path and parent PID": all(token in process_tracker_code for token in ("new ProcessProbe(", "parentProcessId", "startedAtUtc", "fullModulePath")),
    "Tracker pins a process handle before reading its identity": "_ = process.Handle;" in process_tracker_code,
    "Tracker uses process ancestry only as a session-lifetime signal": "ResolveActiveGameProcesses(state, scan, directMatches, assignments, now)" in process_tracker_code and "Descendants extend session lifetime" in process_tracker_code,
    "Priority boost remains restricted to assigned direct game matches": "UpdateGameProcessPriorities(state, directMatches, now)" in process_tracker_code and "activeProcesses.Where(process => process.IsDirectGameMatch)" not in process_tracker_code,
    "Known child identities survive parent exit between process polls": "KnownLineageLastSeenUtc[process.Identity] = observedAtUtc" in process_tracker_code and "state.KnownLineageLastSeenUtc.ContainsKey(process.Identity)" in process_tracker_code,
    "Remembered child process identities have a hard cap": "MaxRememberedLineageProcesses = 256" in process_tracker_code and "maxProcesses: MaxRememberedLineageProcesses" in process_tracker_code,
    "Windows parent PID snapshot uses Toolhelp": "CreateToolhelp32Snapshot" in (SRC / "Services" / "WindowsProcessTreeSnapshot.cs").read_text(encoding="utf-8-sig"),
    "Process lineage resolver validates parent/child creation ordering": "child.Identity.StartTimeUtcTicks < parentIdentity.StartTimeUtcTicks" in (SRC / "Services" / "ProcessLineageResolver.cs").read_text(encoding="utf-8-sig"),
    "Tracker does not invent process start timestamps when access fails": "Without a stable creation time" in process_tracker_code,
    "Max profile boost is applied only to verified tracked game processes": "PerformanceService.TryBoostGameProcess(" in process_tracker_code,
    "Process priority lease restores when process disappears": "ProcessExitGrace" in process_tracker_code and "lease.Dispose()" in process_tracker_code,
    "Switching away from Max rolls back active game process boosts": "A switch to Normal/Quiet rolls back boosts" in process_tracker_code and "state.PriorityLeases.Clear();" in process_tracker_code,
    "Process priority leases restore on session completion": "RestoreGameProcessPriorities(state);" in process_tracker_code,
    "Priority boost rechecks PID and process creation time": "Process.GetProcessById(processId)" in performance_code and "actualStartedAtUtc.Ticks != expectedStartTicks" in performance_code,
    "Priority boost rechecks executable path": "actualPath, expectedPath, StringComparison.OrdinalIgnoreCase" in performance_code,
    "Priority restore avoids overriding a later external priority change": "process.PriorityClass == ProcessPriorityClass.AboveNormal" in performance_code,
    "Direct launcher process is no longer boosted blindly": "BoostProcess(gameProcess)" not in shell_code,
    "Regression covers PID reuse and mismatch guards": "TestGameProcessIdentityPidReuse" in (ROOT / "tests" / "Aether.RegressionTests" / "Program.cs").read_text(encoding="utf-8-sig") and "TestPriorityBoostIdentityGuards" in (ROOT / "tests" / "Aether.RegressionTests" / "Program.cs").read_text(encoding="utf-8-sig"),
}
for label, ok in process_checks.items():
    check(ok, label)

# Stage 3.11: lineage boundary hardening and reproducible Windows build pipeline.
lineage_code = (SRC / "Services" / "ProcessLineageResolver.cs").read_text(encoding="utf-8-sig")
regression_code = (ROOT / "tests" / "Aether.RegressionTests" / "Program.cs").read_text(encoding="utf-8-sig")
runner_code = (ROOT / "tests" / "Run-Aether-RegressionTests.ps1").read_text(encoding="utf-8-sig")
doctor_code = (ROOT / "tests" / "Invoke-AetherDoctor.ps1").read_text(encoding="utf-8-sig")
workflow_path = ROOT / ".github" / "workflows" / "windows-ci.yml"
workflow_code = workflow_path.read_text(encoding="utf-8-sig") if workflow_path.exists() else ""
lineage_hardening_checks = {
    "Lineage launch skew calculation clamps at DateTime.MinValue": "requestedUtc.Ticks < skew.Ticks" in lineage_code and "DateTime.MinValue.Ticks" in lineage_code,
    "Regression covers DateTime boundary, cycles and ambiguous parent PID": "TestProcessLineageBoundaryInputs" in regression_code and "DateTime.MinValue" in regression_code and "A duplicated parent PID" in regression_code,
    "Regression covers invalid lineage limits and clock skew": all(token in regression_code for token in ("Negative clock skew must be rejected", "A zero lineage depth must be rejected", "A zero descendant limit must be rejected")),
    "Regression runner performs explicit restore": "dotnet restore" in runner_code,
    "Regression runner performs clean build": "--no-incremental" in runner_code and "dotnet build" in runner_code,
    "Regression runner supports no-build mode": "[switch]$NoBuild" in runner_code and "--no-build --no-restore" in runner_code,
    "Doctor restores the complete solution": "$solutionFile = Join-Path $repoRoot 'Aether.sln'" in doctor_code and "dotnet restore $buildTarget" in doctor_code,
    "Doctor builds the complete solution": "dotnet build $buildTarget -c Release --no-restore --no-incremental" in doctor_code,
    "Doctor avoids rebuilding regression project after solution build": "-NoBuild:$Build" in doctor_code,
    "Windows CI workflow exists": workflow_path.exists(),
    "Windows CI uses .NET 8 SDK": "dotnet-version: 8.0.x" in workflow_code,
    "Windows CI builds solution in Release": "dotnet build Aether.sln --configuration Release --no-restore --no-incremental" in workflow_code,
    "Windows CI runs isolated regression suite": "Run-Aether-RegressionTests.ps1" in workflow_code and "-NoBuild" in workflow_code,
    "Windows CI retains regression logs": "actions/upload-artifact@v4" in workflow_code and "retention-days: 14" in workflow_code,
}
for label, ok in lineage_hardening_checks.items():
    check(ok, label)


# Stage 3.12: exclusive process ownership across concurrent and overlapping game targets.
match_resolver_code = (SRC / "Services" / "GameProcessMatchResolver.cs").read_text(encoding="utf-8-sig")
stage312_checks = {
    "Process matching resolver exists and is used by tracker": "GameProcessMatchResolver.Assign" in process_tracker_code and "public static class GameProcessMatchResolver" in match_resolver_code,
    "One process identity is assigned to at most one target": "bestCount == 1" in match_resolver_code and "mutableAssignments[winner.Key].Add(candidate.Identity)" in match_resolver_code,
    "Exact executable match outranks directory matching": "new MatchRank(2," in match_resolver_code and "new MatchRank(1," in match_resolver_code,
    "Known executable targets do not broaden to every EXE in the folder": "Do not silently broaden it to" in match_resolver_code,
    "Most-specific install directory wins among directory targets": "DirectorySpecificity.CompareTo" in match_resolver_code,
    "Ambiguous ownership fails closed": "bestCount == 1" in match_resolver_code,
    "Ignored helper processes cannot become direct roots": "entries[0].IsIgnoredHelper" in match_resolver_code,
    "Process start time is considered during ownership arbitration": "candidate.Identity.StartTimeUtcTicks < target.LaunchFloorTicks" in match_resolver_code,
    "Duplicate process identities in malformed snapshots are discarded": "group.Count" in match_resolver_code or "entries.Length != 1" in match_resolver_code,
    "Previously verified identities can survive a temporary MainModule access failure": "RetainPreviouslyVerified" in process_tracker_code and "ObservedProcessIdentities" in process_tracker_code and "identity before MainModule" in process_tracker_code,
    "Previously verified identity retention does not authorize priority boost": "UpdateGameProcessPriorities(state, directMatches, now)" in process_tracker_code,
    "Remembered direct process identities have a hard cap": "MaxRememberedDirectProcesses = 128" in process_tracker_code,
    "Tracker excludes pre-launch direct matches from session and priority": "SubtractSaturatingUtc(state.LaunchRequestedUtc" in process_tracker_code and "process.StartedAtUtc >= launchFloor" in process_tracker_code,
    "Concurrent process snapshot enumeration is briefly shared using monotonic time": "ProcessSnapshotCacheLifetime" in process_tracker_code and "lock (ProcessSnapshotGate)" in process_tracker_code and "Stopwatch.GetElapsedTime" in process_tracker_code,
    "Drive-root install directories are normalized without dropping the root separator": "NormalizeDirectoryPath(installDirectory)" in process_tracker_code and "Path.GetPathRoot(fullPath)" in process_tracker_code,
    "Regression covers concurrent exclusive process ownership": "TestConcurrentGameProcessOwnership" in regression_code,
    "Regression covers ambiguous target ownership": "TestAmbiguousGameProcessOwnership" in regression_code,
    "Regression covers duplicate process identities in one snapshot": "A repeated process identity with conflicting paths must be discarded" in regression_code,
    "Regression covers temporary MainModule access failures": "TestPreviouslyVerifiedProcessRetention" in regression_code,
}
for label, ok in stage312_checks.items():
    check(ok, label)

# Stage 3.13: bounded Steam VDF parsing and fixture-driven scanner validation.
steam_parser_code = (SRC / "Launcher" / "SteamVdfParser.cs").read_text(encoding="utf-8-sig")
steam_scanner_code = (SRC / "Launcher" / "SteamScanner.cs").read_text(encoding="utf-8-sig")
stage313_checks = {
    "Steam VDF parser handles quoted values and escapes": "ReadQuotedToken" in steam_parser_code and "var escaped = _content[_position++]" in steam_parser_code and "StringBuilder" in steam_parser_code,
    "Steam VDF parser skips line comments": "SkipTrivia" in steam_parser_code and "_content[_position + 1] == '/'" in steam_parser_code,
    "Steam VDF parser enforces document, nesting and entry bounds": all(token in steam_parser_code for token in ("MaxDocumentCharacters", "MaxNestingDepth", "MaxEntries")),
    "Steam scanner reads legacy and modern library folder formats": "GetLibraryFolderPaths()" in steam_scanner_code and "libraryfolders.vdf" in steam_scanner_code,
    "Steam scanner bounds manifest file sizes": "MaxLibraryFoldersBytes" in steam_scanner_code and "MaxAppManifestBytes" in steam_scanner_code and "ReadBoundedTextFile" in steam_scanner_code,
    "Steam scanner caps library and manifest enumeration": "MaxLibraries = 128" in steam_scanner_code and "MaxAppManifestsPerLibrary = 10_000" in steam_scanner_code and "Take(MaxLibraries)" in steam_scanner_code,
    "Steam scanner verifies manifest filename AppID": "ManifestFileMatchesAppId(manifest, appId)" in steam_scanner_code,
    "Steam scanner rejects absolute and traversing install directories": "Path.IsPathRooted(relative)" in steam_scanner_code and "!IsWithinDirectory(candidate, common)" in steam_scanner_code,
    "Steam scanner exposes deterministic root scan for fixtures": "ScanFromRoot(string steamPath" in steam_scanner_code,
    "Regression covers both Steam library folder formats": "TestSteamVdfLibraryFolderFormats" in regression_code,
    "Regression covers VDF comments and escaped quotes": "TestSteamVdfEscapesAndComments" in regression_code,
    "Regression covers malformed, oversized and deeply nested VDF": "TestSteamVdfRejectsInvalidDocuments" in regression_code,
    "Regression covers Steam discovery and manifest path safety": "TestSteamScannerFixtureDiscovery" in regression_code and "appmanifest_999.acf" in regression_code and "Traversal" in regression_code,
    "Regression covers install directory traversal": "TestSteamInstallDirectoryTraversal" in regression_code,
    "Epic scanner has a deterministic manifest-directory seam": "ScanManifestsDirectory(" in (SRC / "Launcher" / "EpicScanner.cs").read_text(encoding="utf-8-sig"),
    "Epic scanner bounds manifest size and requires object roots": "MaxManifestBytes" in (SRC / "Launcher" / "EpicScanner.cs").read_text(encoding="utf-8-sig") and "ValueKind != JsonValueKind.Object" in (SRC / "Launcher" / "EpicScanner.cs").read_text(encoding="utf-8-sig"),
    "Epic scanner caps manifest enumeration": "MaxManifestsPerScan = 4096" in (SRC / "Launcher" / "EpicScanner.cs").read_text(encoding="utf-8-sig") and "Take(MaxManifestsPerScan)" in (SRC / "Launcher" / "EpicScanner.cs").read_text(encoding="utf-8-sig"),
    "Epic scanner rejects path traversal and absolute executable values": "Path.IsPathRooted(launchExecutable)" in (SRC / "Launcher" / "EpicScanner.cs").read_text(encoding="utf-8-sig") and "IsSafeFileWithinDirectory(executable, normalizedInstall)" in (SRC / "Launcher" / "EpicScanner.cs").read_text(encoding="utf-8-sig"),
    "Regression covers Epic manifest acceptance and rejection rules": "TestEpicScannerFixtureDiscovery" in regression_code and all(token in regression_code for token in ("incomplete.item", "dlc.item", "traversal.item", "oversized.item", "deep-json.item")),
}
for label, ok in stage313_checks.items():
    check(ok, label)

# Stage 3.14: fail-closed library import identity and safe cross-store merge.
library_scanner_code = (SRC / "Launcher" / "GameLibraryScanner.cs").read_text(encoding="utf-8-sig")
stage314_checks = {
    "Library import skips ambiguous identities instead of taking the first match": "FindExisting(library, incoming, out var ambiguousIdentity)" in library_scanner_code and "if (ambiguousIdentity)" in library_scanner_code,
    "Provider discovery key matches are unique across primary and alternate launch records": "FindUniqueMatch(library.Where(x =>" in library_scanner_code and "x.AlternateLaunches?.Any(option =>" in library_scanner_code,
    "Launch URI and path matching fail closed on duplicate candidates": library_scanner_code.count("FindUniqueMatch(library.Where(x =>") >= 3 and "out ambiguous" in library_scanner_code,
    "Legacy same-source title fallback requires a unique record": "legacyTitleMatch = FindUniqueMatch" in library_scanner_code,
    "Cross-store merge rejects conflicting developer and publisher metadata": "HasConflictingMetadata(items, item => item.Developer)" in library_scanner_code and "HasConflictingMetadata(items, item => item.Publisher)" in library_scanner_code,
    "Cross-store merge rejects conflicting user categories": "customCategories <= 1" in library_scanner_code and "CanSafelyMergeCrossStoreGroup" in library_scanner_code,
    "Cross-store merge remaps active and historical session references": "session.LibraryItemId = activeId" in library_scanner_code and "session.LibraryItemId = historyId" in library_scanner_code,
    "Cross-store merge remaps and deduplicates legacy favorite IDs": "settings.Favorites = settings.Favorites" in library_scanner_code and "Distinct(StringComparer.OrdinalIgnoreCase)" in library_scanner_code,
    "Sort-order overflow is repaired without integer addition overflow": "GetNextSortOrder(library)" in library_scanner_code and "maximum < int.MaxValue" in library_scanner_code and "checked((int)nextSortOrder++)" in library_scanner_code and "CompactSortOrder(library)" in library_scanner_code,
    "Regression covers ambiguous legacy titles and duplicate provider keys": "TestAmbiguousLibraryImportIdentity" in regression_code and "duplicated provider discovery key" in regression_code,
    "Regression covers provider key collision across primary and alternate launch": "provider key shared by a primary record and an alternate launch" in regression_code,
    "Regression covers metadata/category conflicts and reference remapping": "TestCrossStoreMergeSafetyAndReferences" in regression_code and "conflicting known developers" in regression_code and "Active session references" in regression_code,
    "Regression covers sort-order overflow repair": "TestLibraryImportSortOrderOverflow" in regression_code and "int.MaxValue" in regression_code,
}
for label, ok in stage314_checks.items():
    check(ok, label)

# Stage 3.15: safe scanner traversal, root-preserving path normalization and VK Play fixtures.
path_safety_code = (SRC / "Launcher" / "ScannerPathSafety.cs").read_text(encoding="utf-8-sig")
vk_play_code = (SRC / "Launcher" / "VkPlayScanner.cs").read_text(encoding="utf-8-sig")
additional_store_code = (SRC / "Launcher" / "AdditionalStoreScanner.cs").read_text(encoding="utf-8-sig")
stage315_checks = {
    "Shared scanner path safety helper exists": "public static class ScannerPathSafety" in path_safety_code,
    "Directory normalization uses root-preserving API": "Path.TrimEndingDirectorySeparator(Path.GetFullPath" in path_safety_code,
    "Existing scanner paths must be absolute and exist": "Path.IsPathRooted(expanded)" in path_safety_code and "Directory.Exists(expanded)" in path_safety_code,
    "Path normalization rejects relative paths": "Directory path must be absolute." in path_safety_code,
    "Containment rejects relative candidates and roots": "!Path.IsPathRooted(candidatePath)" in path_safety_code and "!Path.IsPathRooted(directoryPath)" in path_safety_code,
    "Recursive scanner traversal rejects reparse-point directories": "FileAttributes.ReparsePoint" in path_safety_code and "IsSafeDirectoryToTraverse" in path_safety_code and "!Path.IsPathRooted(directoryPath)" in path_safety_code,
    "Scanner file reads reject reparse points": "IsSafeFileToRead" in path_safety_code and "FileAttributes.ReparsePoint" in path_safety_code and "!Path.IsPathRooted(filePath)" in path_safety_code,
    "Scanner containment avoids sibling-prefix matches": "IsStrictlyWithinDirectory" in path_safety_code and "root + Path.DirectorySeparatorChar" in path_safety_code,
    "VK Play exposes deterministic root-only fixture scan": "public static List<LibraryItemDto> ScanFromRoots" in vk_play_code,
    "VK Play root normalization uses shared safety helper": "ScannerPathSafety.TryNormalizeExistingDirectory(candidate" in vk_play_code,
    "VK Play recursive shortcut traversal rejects reparse points": vk_play_code.count("Where(ScannerPathSafety.IsSafeDirectoryToTraverse)") >= 2,
    "VK Play rechecks queued child directories before traversal": vk_play_code.count("current.Depth > 0 && !ScannerPathSafety.IsSafeDirectoryToTraverse(current.Path)") >= 2,
    "VK Play executable targets reject reparse-point files": "ScannerPathSafety.IsSafeFileToRead(path)" in vk_play_code,
    "VK Play shortcut enumeration rejects reparse-point files": vk_play_code.count(".Where(ScannerPathSafety.IsSafeFileToRead)") >= 2,
    "VK Play path containment delegates to shared helper": "ScannerPathSafety.IsStrictlyWithinDirectory(filePath, directoryPath)" in vk_play_code,
    "Additional store paths preserve drive/share roots": "ScannerPathSafety.TryNormalizeExistingDirectory(candidate, out normalized)" in additional_store_code and "ScannerPathSafety.NormalizeDirectoryPath(path)" in additional_store_code,
    "Ubisoft registry identity candidates are collected only after safe path validation": additional_store_code.index("TryNormalizeExistingDirectory(installDirectory, out var normalizedDirectory)", additional_store_code.index("ScanUbisoftConnectFromEntries")) < additional_store_code.index("candidatesById.TryGetValue(gameId", additional_store_code.index("ScanUbisoftConnectFromEntries")),
    "EA registry directory is reserved only after a valid launch identity": additional_store_code.index("offerIds.Count == 0 && launchExe is null") < additional_store_code.index("seenDirectories.Add(normalizedDirectory)"),
    "Registry scanner cancellation is not swallowed by per-entry error handling": bool(re.search(r"catch \(OperationCanceledException\)\s*\{\s*throw;\s*\}\s*catch \(Exception ex\)", additional_store_code)),
    "Registry value enumeration is bounded and cancellable": "child.GetValueNames().Take(128)" in additional_store_code and bool(re.search(r"cancellationToken.ThrowIfCancellationRequested\(\);\s*var raw = child.GetValue", additional_store_code)),
    "Production VK Play scan shares target deduplication with shortcuts": "ScanFromRoots(roots, seenTargets, cancellationToken)" in vk_play_code,
}
for label, ok in stage315_checks.items():
    check(ok, label)

# Stage 3.16: additional-store adapters, bounded Battle.net protobuf parsing and registry-view coverage.
battlenet_parser_code = (SRC / "Launcher" / "BattleNetProductDatabaseParser.cs").read_text(encoding="utf-8-sig")
regression_code = (ROOT / "tests" / "Aether.RegressionTests" / "Program.cs").read_text(encoding="utf-8-sig")
stage316_checks = {
    "Battle.net protobuf parser is isolated from registry and file IO": "public static class BattleNetProductDatabaseParser" in battlenet_parser_code and "TryParse(" in battlenet_parser_code,
    "Battle.net parser bounds database, product, settings and field counts": all(token in battlenet_parser_code for token in ("MaxDatabaseBytes", "MaxProducts", "MaxSettingsPerProduct", "MaxFieldsPerMessage")),
    "Battle.net parser validates protobuf field tags, wire types and varints": all(token in battlenet_parser_code for token in ("MaxProtobufFieldNumber", "TryReadVarint", "unsupported protobuf wire type", "truncated length-delimited field")) or ("unsupported protobuf wire type" in battlenet_parser_code and "TryReadVarint" in battlenet_parser_code and "MaxProtobufFieldNumber" in battlenet_parser_code),
    "Battle.net parser uses strict UTF-8 and rejects control characters": "new(false, true)" in battlenet_parser_code and "contains control characters" in battlenet_parser_code,
    "Battle.net parser follows ProductInstall settings/cached-state schema fields": all(token in battlenet_parser_code for token in ("ProductInstall.settings", "fieldNumber: 4", "TryReadInstalledState", "TryReadBooleanField")),
    "Battle.net parser accepts only one optional settings message": "MaxSettingsPerProduct = 1" in battlenet_parser_code and "multiple settings messages" in battlenet_parser_code,
    "Battle.net parser treats missing installed state as not installed": "Missing state is unknown, never evidence of installation" in battlenet_parser_code and "hasInstalledField && isInstalled" in battlenet_parser_code,
    "Battle.net scanner requires explicit installed=true": "!product.IsInstalled" in additional_store_code,
    "Battle.net scanner rejects product codes with multiple valid install paths": "ambiguousCodes" in additional_store_code and "multiple valid install directories" in additional_store_code,
    "Ubisoft scanner rejects ambiguous game-ID path mappings": "candidatesById" in additional_store_code and "candidate.Value.Count != 1" in additional_store_code,
    "EA scanner canonicalizes Content ID identity and rejects path conflicts": "OrderBy(value => value, StringComparer.OrdinalIgnoreCase)" in additional_store_code and "ambiguousOfferIdentities" in additional_store_code,
    "Registry values have an explicit character bound": "MaxRegistryValueCharacters = 32 * 1024" in additional_store_code and "value.Length <= MaxRegistryValueCharacters" in additional_store_code,
    "Battle.net scanner fixtures cover false, missing and malformed installed states": all(token in regression_code for token in ("BattleNetProductDatabaseForTest(\"d3\", false", "BattleNetProductDatabaseForTest(\"sc2\", null", "BattleNetProductDatabaseWithMalformedInstalledState", "BattleNetProductDatabaseWithDuplicateSettings")),
    "Regression covers ambiguous Battle.net product paths": "multiple valid installation directories" in regression_code,
    "Regression covers ambiguous Ubisoft and EA identities": "ambiguousUbisoft.Count == 0" in regression_code and "ambiguousEa.Count == 0" in regression_code,
    "Battle.net database is read through a bounded shared-read handle": "ScanBattleNetDatabase(" in additional_store_code and "FileShare.Read" in additional_store_code and "BattleNetProductDatabaseParser.MaxDatabaseBytes" in additional_store_code,
    "Battle.net malformed database fails closed rather than returning partial imports": "TryParse(data, out var products, out var parseError)" in additional_store_code and "product.db is malformed; scan skipped" in additional_store_code,
    "Battle.net product candidates are collected only after installed-state and safe-path validation": additional_store_code.index("!product.IsInstalled") < additional_store_code.index("TryNormalizeExistingDirectory(installPath, out var normalizedDirectory)") < additional_store_code.index("candidatesByCode.Add(productCode"),
    "Battle.net scanner examines subsequent settings paths before dropping a product": "foreach (var installPath in product.InstallDirectories)" in additional_store_code,
    "Registry adapters explicitly inspect 64-bit and 32-bit views": "RegistryView.Registry64" in additional_store_code and "RegistryView.Registry32" in additional_store_code,
    "Registry paths avoid hard-coded WOW6432Node duplication": "WOW6432Node" not in additional_store_code,
    "Registry enumeration has a global per-path cap and checks cancellation": "MaxRegistryEntries - result.Count" in additional_store_code and "cancellationToken.ThrowIfCancellationRequested();" in additional_store_code,
    "Ubisoft fixture seam accepts a supplied registry snapshot": "ScanUbisoftConnectFromEntries" in additional_store_code and "IEnumerable<StoreRegistryEntry> uninstallEntries" in additional_store_code,
    "EA fixture seam accepts a supplied registry snapshot": "ScanEaAppFromEntries" in additional_store_code,
    "Rockstar fixture seam accepts a supplied uninstall snapshot": "ScanRockstarFromEntries" in additional_store_code,
    "Known store executables must be ordinary files within the install directory": "ScannerPathSafety.IsSafeFileToRead(path)" in additional_store_code and "ScannerPathSafety.IsStrictlyWithinDirectory(path, installDirectory)" in additional_store_code,
    "EA XML manifest is bounded, DTD-prohibited and read from one handle": "DtdProcessing = DtdProcessing.Prohibit" in additional_store_code and "XmlResolver = null" in additional_store_code and "XmlReader.Create(stream, settings)" in additional_store_code,
    "Regression covers Battle.net protobuf fixtures and malformed data": "TestBattleNetProductDatabaseFixtures" in regression_code and all(token in regression_code for token in ("malformed-product.db", "oversized-product.db", "unsupported-wire.db", "BattleNetProduct(")),
    "Regression covers Ubisoft, EA and Rockstar registry fixtures": "TestAdditionalStoreFixtureScanning" in regression_code and all(token in regression_code for token in ("ScanUbisoftConnectFromEntries", "ScanEaAppFromEntries", "ScanRockstarFromEntries")),
    "Regression covers Battle.net source immutability and cancellation": "source product database" in regression_code and "Battle.net scanning must propagate pre-cancellation" in regression_code,
    "Game library scanner exposes provider registrations and per-source diagnostics": all(token in library_scanner_code for token in ("StoreScanRegistration", "StoreScanDiagnostic", "DiagnosticsBySource", "DurationMilliseconds")),
    "Game library scanner validates source IDs and scanner output tags": "IsValidSourceKey(source)" in library_scanner_code and "item.Source, source" in library_scanner_code,
    "Game library scanner continues after individual provider exceptions": "scan failed; other scanners will continue" in library_scanner_code and "StoreScanStatus.Failed" in library_scanner_code,
    "Game library scanner records cancellation and rethrows it": "StoreScanStatus.Canceled" in library_scanner_code and "when (cancellationToken.IsCancellationRequested)" in library_scanner_code,
    "Regression covers provider failure isolation, duplicates and source mismatch": "TestStoreScannerIsolationDiagnostics" in regression_code and "synthetic store failure" in regression_code,
    "Regression covers pre-canceled provider scanning": "TestStoreScannerCancellation" in regression_code and "A provider ran after the scan cancellation token was already canceled" in regression_code,
    "Shell scan summary identifies failed providers": "ошибки сканеров:" in (SRC / "Desktop" / "ShellWindow.xaml.cs").read_text(encoding="utf-8-sig") and "StoreScanStatus.Failed" in (SRC / "Desktop" / "ShellWindow.xaml.cs").read_text(encoding="utf-8-sig"),
}
for label, ok in stage316_checks.items():
    check(ok, label)

# Stage 3.17: Epic manifest hardening against reparse-point escapes and ambiguous identity.
epic_scanner_code = (SRC / "Launcher" / "EpicScanner.cs").read_text(encoding="utf-8-sig")
stage317_checks = {
    "Shared path safety rejects reparse points in every path component": "IsSafeFileWithinDirectory" in path_safety_code and "FileAttributes.ReparsePoint" in path_safety_code and "Path.GetRelativePath" in path_safety_code,
    "Epic manifest directory must be an ordinary directory": "IsSafeDirectoryToTraverse(manifestsDirectory)" in epic_scanner_code,
    "Epic manifest files are opened and parsed from the same bounded guarded handle": "TryOpenReadFileWithinDirectory(" in epic_scanner_code and "Path.GetFileName(manifest)" in epic_scanner_code and "JsonDocument.Parse(stream" in epic_scanner_code and "new FileStream(manifest" not in epic_scanner_code,
    "Epic JSON parsing has a depth bound, rejects comments/trailing commas and keeps BOM compatibility": "MaxDepth = 32" in epic_scanner_code and "JsonCommentHandling.Disallow" in epic_scanner_code and "AllowTrailingCommas = false" in epic_scanner_code and "SkipOptionalUtf8Bom(stream)" in epic_scanner_code,
    "Epic manifest rejects duplicate case-insensitive property names": "HasUniquePropertyNames(root)" in epic_scanner_code and "StringComparer.OrdinalIgnoreCase" in epic_scanner_code,
    "Epic executable is contained and held by a handle lease during candidate validation": "IsSafeFileWithinDirectory(executable, normalizedInstall)" in epic_scanner_code and "TryOpenFileHandleWithinDirectory(" in epic_scanner_code and "installLocation,\n                        launchExecutable" in epic_scanner_code and "using var heldExecutableLease" in epic_scanner_code and "launchExecutable.Contains(':')" in epic_scanner_code,
    "Epic stable discovery key and URI require complete bounded catalog identity": "HasCompleteCatalogIdentity(catalogNamespace, catalogItemId, appName)" in epic_scanner_code and "catalogNamespace.Length <= 128" in epic_scanner_code and "catalogItemId.Length <= 128" in epic_scanner_code and "appName.Length <= 128" in epic_scanner_code,
    "Epic duplicate stable identity mapping to different executables is rejected": "ambiguousIdentities.Add(discoveryKey)" in epic_scanner_code and "maps to multiple executable paths" in epic_scanner_code,
    "Regression covers ambiguous Epic identity and duplicate properties": "TestEpicScannerAmbiguousIdentityAndDuplicateProperties" in regression_code and "Case-insensitive duplicate Epic JSON property names" in regression_code,
    "Regression covers Epic reparse-point escape": "TestEpicScannerRejectsReparsePointEscape" in regression_code and "reparse-point directory" in regression_code and "ordinary-link.item" in regression_code,
    "Regression covers UTF-8 BOM Epic manifests": "TestEpicScannerUtf8BomCompatibility" in regression_code and "encoderShouldEmitUTF8Identifier: true" in regression_code,
    "Regression covers shared safe file containment": "IsSafeFileWithinDirectory(child, parent)" in regression_code,
}
for label, ok in stage317_checks.items():
    check(ok, label)

# Stage 3.18.2: EpicScanner adopts the handle-based filesystem guard.
handle_guard_code = (SRC / "Launcher" / "WindowsHandleFileGuard.cs").read_text(encoding="utf-8-sig")
stage3182_checks = {
    "Epic manifest root original spelling is preserved for atomic root validation": "requestedManifestsDirectory" in epic_scanner_code and "Path.GetFullPath(requestedManifestsDirectory)" in epic_scanner_code,
    "Epic scanner never falls back to path-based manifest FileStream": "TryOpenReadFileWithinDirectory(" in epic_scanner_code and "new FileStream(manifest" not in epic_scanner_code,
    "Epic scanner rejects manifest roots with reparse-point ancestors": "requestedManifestsDirectory" in epic_scanner_code and "TryOpenReadFileWithinDirectory(" in epic_scanner_code,
    "Epic executable verification traverses the original install-location root": "installLocation,\n                        launchExecutable" in epic_scanner_code and "using var heldExecutableLease" in epic_scanner_code,
    "File identity uses the full FILE_ID_INFO 128-bit identifier": "FileIdInfoClass = 18" in handle_guard_code and "struct FileIdInformation" in handle_guard_code and "struct FileId128" in handle_guard_code,
    "Read and attribute handles are compared by volume and both 64-bit halves": "candidateIdentity != GetFileIdentity(readHandle)" in handle_guard_code and "information.VolumeSerialNumber" in handle_guard_code and "information.FileId.High" in handle_guard_code and "information.FileId.Low" in handle_guard_code,
    "Guarded stream honors cancellation even when already at the byte cap": handle_guard_code.count("cancellationToken.ThrowIfCancellationRequested();") >= 2,
    "Regression covers reparse-point ancestors of install and manifest roots": "TestEpicScannerRejectsReparsePointRootAncestors" in regression_code and "ManifestParentLink" in regression_code and "InstallParentLink" in regression_code,
    "Regression registers the root-ancestor integration scenario": 'Run("Epic scanner rejects reparse-point ancestors of install and manifest roots", TestEpicScannerRejectsReparsePointRootAncestors)' in regression_code,
}
for label, ok in stage3182_checks.items():
    check(ok, label)

# Log bounds and retention.
logger_code = (SRC / "Services" / "LogService.cs").read_text(encoding="utf-8-sig")
check("Log directory follows isolated SettingsService data root", 'Path.Combine(SettingsService.AppDir, "logs")' in logger_code)
for label, ok in {
    "log size bound": "MaxLogFileBytes = 5L * 1024 * 1024" in logger_code,
    "bounded rotations": "RetainedRotations = 3" in logger_code and "RotateIfNeeded" in logger_code,
    "log entry size bound": "MaxEntryCharacters = 128 * 1024" in logger_code,
    "log retention": "now.AddDays(-14)" in logger_code,
    "logger isolates failures": "catch { /* diagnostics must never crash the application */ }" in logger_code,
}.items():
    check(ok, label)

# PowerShell validator syntax, smoke-test close contract and target commands.
ps_path = ROOT / "tests" / "Validate-Aether.ps1"
ps_text = ps_path.read_text(encoding="utf-8-sig")
check_delimiters(ps_path, PowerShellLexer, "PowerShell delimiters")
for helper_name in ("Invoke-AetherDoctor.ps1", "Collect-AetherDiagnostics.ps1", "Run-Aether-RegressionTests.ps1"):
    helper_path = ROOT / "tests" / helper_name
    check(helper_path.exists(), f"Operations helper exists: {helper_name}")
    if helper_path.exists():
        check_delimiters(helper_path, PowerShellLexer, "PowerShell delimiters")
for label, ok in {
    "smoke test has bounded duration": "ValidateRange(3, 300)" in ps_text,
    "smoke test starts safe mode": "--safe-mode" in ps_text,
    "smoke test requests graceful close": ".CloseMainWindow()" in ps_text,
    "smoke test waits for process exit": "WaitForExit(7000)" in ps_text,
    "smoke test checks clean marker": "Clean shutdown removed the startup recovery marker" in ps_text,
    "smoke test does not manually clear marker": "Remove-Item -LiteralPath $recoveryMarker" not in ps_text,
    "settings recovery checks in PowerShell validator": "Settings backup and interrupted-save recovery paths" in ps_text,
}.items():
    check(ok, label)


# Regression checks for the latest Windows build failures.
startup_recovery_code = (SRC / "Desktop" / "StartupRecoveryWindow.cs").read_text(encoding="utf-8-sig")
diagnostic_code = (SRC / "Services" / "DiagnosticReportService.cs").read_text(encoding="utf-8-sig")
plugin_manager_code = (SRC / "Plugins" / "PluginManager.cs").read_text(encoding="utf-8-sig")
check("StartupRecoveryWindow explicitly imports System.IO", "using System.IO;" in startup_recovery_code)
check("DiagnosticReportService explicitly imports System.IO", "using System.IO;" in diagnostic_code)
check("Settings recovery error uses a supported logger overload", 'LogService.Error("Primary settings file is invalid: " + primaryError);' in settings_code)
check("Plugin manager converts nullable manifest DTO to a validated model", "private sealed record ValidatedPluginManifest" in plugin_manager_code and "private static ValidatedPluginManifest ValidateManifest(" in plugin_manager_code)
check("Plugin manager validates manifest IDs through one helper", plugin_manager_code.count("ValidateManifest(manifest") >= 3)
check("Plugin manager never looks up an unvalidated manifest ID", "IsLoaded(manifest.Id)" not in plugin_manager_code)
check("Plugin manager uses validated identity for initialization", "new AetherPluginContext(validated.Id, folder)" in plugin_manager_code)
check("Plugin manager validates nullable names and assembly fields", "manifest.Name?.Trim()" in plugin_manager_code and "manifest.EntryAssembly?.Trim()" in plugin_manager_code)

# Operational tooling protects the exact project root and supports sanitized export.
doctor_code = (ROOT / "tests" / "Invoke-AetherDoctor.ps1").read_text(encoding="utf-8-sig")
collector_code = (ROOT / "tests" / "Collect-AetherDiagnostics.ps1").read_text(encoding="utf-8-sig")
for label, ok in {
    "Doctor accepts repository or direct project root": "src\\Aether\\Aether.csproj" in doctor_code and "Aether.csproj" in doctor_code,
    "Doctor checks repeated Stage 3.8.3 compiler errors": "StartupRecoveryWindow has System.IO import" in doctor_code and "SettingsService uses valid logger call" in doctor_code,
    "Doctor records restore and build output": "dotnet restore" in doctor_code and "dotnet build" in doctor_code,
    "Doctor runs dependency-light validator": "Validate-Aether-Static.py" in doctor_code,
    "Doctor can run Windows regression tests": "RunRegressionTests" in doctor_code and "Run-Aether-RegressionTests.ps1" in doctor_code,
    "Diagnostic collector never copies settings file": "settings.json" in collector_code and "itself is never copied" in collector_code,
    "Diagnostic collector redacts game titles": "settings.library" in collector_code and "Add-RedactionValue ([string]$item.title)" in collector_code,
    "Diagnostic collector redacts user and project paths": "$env:USERPROFILE" in collector_code and "$ProjectRoot" in collector_code,
    "Diagnostic collector excludes caches and plugin DLLs": "plugin DLLs" in collector_code and "caches" in collector_code,
}.items():
    check(ok, label)
runner_script = (ROOT / "tests" / "Run-Aether-RegressionTests.ps1").read_text(encoding="utf-8-sig")
check("Regression PowerShell runner resolves repository or project root", "Aether.sln" in runner_script and "Aether.RegressionTests.csproj" in runner_script)
check("Regression runner records output and exit code", "regression-" in runner_script and "Exit code:" in runner_script)
sln_text = (ROOT / "Aether.sln").read_text(encoding="utf-8-sig")
check("Regression project is included in solution configurations", "Aether.RegressionTests" in sln_text and "B2C3D4E5-F607-4890-ABCD-EF1234567891}.Release|Any CPU.Build.0" in sln_text)
check("Stage 3.8.5 regression runbook exists", (ROOT / "docs" / "13_STAGE3_8_5_TESTING.md").exists())

# Windows-only integration regression runner (no third-party NuGet test framework required).
test_project = ROOT / "tests" / "Aether.RegressionTests" / "Aether.RegressionTests.csproj"
test_program = ROOT / "tests" / "Aether.RegressionTests" / "Program.cs"
check(test_project.exists(), "Windows regression-test project exists")
check(test_program.exists(), "Windows regression-test runner exists")
if test_project.exists():
    test_project_text = test_project.read_text(encoding="utf-8-sig")
    check("net8.0-windows10.0.19041.0" in test_project_text, "Regression runner targets the application Windows TFM")
    check("Aether.csproj" in test_project_text and "ProjectReference" in test_project_text, "Regression runner references the application project")
    check("PackageReference" not in test_project_text, "Regression runner has no external NuGet dependencies")
if test_program.exists():
    test_program_text = test_program.read_text(encoding="utf-8-sig")
    check_delimiters(test_program, CSharpLexer, "Regression runner C# delimiters")
    for test_name in (
        "TestFreshInstallDefaults", "TestSettingsNormalization", "TestBackupRecovery",
        "TestOversizedSettingsRecovery", "TestNewerTemporaryRecovery", "TestStartupRecoveryMarker",
        "TestInterruptedGameSessionRecovery", "TestGameSessionHistoryLimit",
        "TestAmbiguousLibraryImportIdentity", "TestCrossStoreMergeSafetyAndReferences", "TestLibraryImportSortOrderOverflow",
        "TestSteamVdfLibraryFolderFormats", "TestSteamVdfEscapesAndComments",
        "TestSteamVdfRejectsInvalidDocuments", "TestSteamScannerFixtureDiscovery",
        "TestSteamInstallDirectoryTraversal", "TestEpicScannerFixtureDiscovery",
        "TestEpicScannerAmbiguousIdentityAndDuplicateProperties", "TestEpicScannerUtf8BomCompatibility",
        "TestEpicScannerRejectsReparsePointEscape", "TestEpicScannerRejectsReparsePointRootAncestors",
        "TestScannerPathSafety", "TestVkPlayScannerFixtureDiscovery",
        "TestBattleNetProductDatabaseFixtures", "TestAdditionalStoreFixtureScanning",
        "TestStoreScannerIsolationDiagnostics", "TestStoreScannerCancellation",
        "TestGameProcessIdentityPidReuse", "TestConcurrentGameProcessOwnership",
        "TestAmbiguousGameProcessOwnership", "TestPreviouslyVerifiedProcessRetention", "TestProcessLineageResolver",
        "TestProcessLineageSafetyGuards", "TestProcessLineageIgnoredHelpers",
        "TestPriorityBoostIdentityGuards",
        "TestMalformedPluginCatalogEntry", "TestPluginAssemblyPathTraversal", "TestLogRotation"):
        check(test_name in test_program_text, f"Regression scenario exists: {test_name}")
    check('AETHER_TEST_MODE", "1"' in test_program_text and "AETHER_TEST_DATA_DIRECTORY" in test_program_text,
          "Regression runner opts into isolated temporary application data")

# Project/diagnostics documentation.
csproj = (SRC / "Aether.csproj").read_text(encoding="utf-8-sig")
check("net8.0-windows" in csproj and "<UseWPF>true</UseWPF>" in csproj, ".NET 8 WPF target")
check((ROOT / "docs" / "11_DATA_RECOVERY.md").exists(), "Data recovery runbook exists")
recovery_ui = (SRC / "Desktop" / "StartupRecoveryWindow.cs").read_text(encoding="utf-8-sig")
check("OpenDataDirectory" in recovery_ui and "Открыть папку данных" in recovery_ui, "Recovery window can open the data/backup directory")
report_code = (SRC / "Services" / "DiagnosticReportService.cs").read_text(encoding="utf-8-sig")
check("Settings backup available:" in report_code and "Pending settings save available:" in report_code, "Diagnostic report includes recovery artifact status without paths")

print(f"XAML={len(list(SRC.rglob('*.xaml')))}; handlers checked; C#={len(cs_files)}; JSON={len(json_files)}")
print(f"PASS={len(checks)} FAIL={len(errors)}")
for item in checks:
    print("[PASS]", item)
for item in errors:
    print("[FAIL]", item)
raise SystemExit(1 if errors else 0)
