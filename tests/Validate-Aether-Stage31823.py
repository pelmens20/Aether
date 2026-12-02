#!/usr/bin/env python3
"""Stage 3.18.23 validation for verified game boost and reversible background scheduling."""
from __future__ import annotations

import hashlib
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parents[1]
checks: list[tuple[str, bool]] = []


def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))


def read(relative: str) -> str:
    return (ROOT / relative).read_text(encoding="utf-8-sig")


resource = read("src/Aether/System/ResourceGovernorService.cs")
tracker = read("src/Aether/Services/GameSessionTracker.cs")
performance = read("src/Aether/System/PerformanceService.cs")
launcher = read("src/Aether/Launcher/ProcessLaunchService.cs")
shell = read("src/Aether/Desktop/ShellWindow.xaml.cs")
xaml = read("src/Aether/Desktop/ShellWindow.xaml")
settings = read("src/Aether/Core/SettingsService.cs")
regression = read("tests/Aether.RegressionTests/Program.cs")
static_runner = read("tests/Validate-Aether-Static.py")
workflow = read(".github/workflows/plugin-worker-environment.yml")
windows_workflow = read(".github/workflows/windows-ci.yml")
roadmap = read("docs/06_ROADMAP.md")
launcher_docs = read("docs/04_LAUNCHER.md")
stage_docs = read("docs/47_STAGE3_18_23_GAME_RESOURCE_GOVERNOR_RU.md")

# Game boost must be rooted in the confirmed executable, not the process returned by Start/ShellExecute.
check("Game priority boost remains limited to verified game PID/start-time/path", all(
    token in performance for token in (
        "TryBoostGameProcess", "expectedStartedAtUtc", "process.StartTime.ToUniversalTime()",
        "process.MainModule?.FileName", "expectedPath", "ProcessPriorityClass.AboveNormal",
        "_ = process.Handle;", "process.SessionId != current.SessionId",
    )))
check("Legacy launcher no longer boosts Process.Start or URI-handler results", "BoostProcess" not in launcher)
check("Unverified PerformanceService.BoostProcess API has been removed", "BoostProcess" not in performance)
check("Tracker sends confirmed active game identities to the governor", "ResourceGovernorService.UpdateGameSession(" in tracker and "activeProcesses.Select(process => process.Identity)" in tracker)
check("Tracker releases governor state on game completion and tracking removal", tracker.count("ResourceGovernorService.EndGameSession(state.Key)") >= 3)

# Background governor is explicitly opt-in and limited to normal-priority tasks.
check("Background governor is disabled by default", "public bool ResourceGovernorEnabled { get; set; } = false;" in settings)
check("Governor startup status and persisted opt-in are covered", "Ожидание подтверждённой игровой сессии" in resource and "settings.ResourceGovernorEnabled = previousValue" in resource and "SettingsService.TrySave()" in resource and "TestResourceGovernorOptInLifecycle" in regression)
check("Settings service reports atomic persistence success without breaking existing Save callers", "public static bool TrySave(AppSettings? settings = null)" in settings and "public static void Save(AppSettings? settings = null)" in settings and "return false;" in settings and "return true;" in settings)
check("Governor only demotes Normal to BelowNormal", "currentPriority != ProcessPriorityClass.Normal" in resource and "process.PriorityClass = ProcessPriorityClass.BelowNormal" in resource)
check("Governor only demotes Normal-priority tasks and preserves explicit user scheduling", "currentPriority != ProcessPriorityClass.Normal" in resource and all(token in regression for token in ("ProcessPriorityClass.Idle", "ProcessPriorityClass.AboveNormal", "ProcessPriorityClass.High")))
check("Governor is restricted to the current Windows session", "processSessionId != currentSessionId" in resource and "current.SessionId" in resource)
check("System PIDs, Aether itself and game identities are excluded", "processId <= 4 || processId == currentProcessId" in resource and "protectedGameProcesses.Contains(identity)" in resource and '"aether"' in resource)
check("Known shell, audio, game-client and overlay process names are allow-listed", all(
    f'"{name}"' in resource for name in ("steam", "discord", "audiodg", "obs", "explorer", "nvcontainer")))
check("Process handle is pinned before capturing identity and applying priority", "_ = process.Handle;" in resource and "GameProcessIdentity.Create(processId, startedAtUtc)" in resource)
check("Governor refresh interval is bounded to eight seconds", "TimeSpan.FromSeconds(8)" in resource)
check("Multiple game sessions are aggregated before restoring background priorities", "Dictionary<string, HashSet<GameProcessIdentity>>" in resource and "ActiveGameSessions.Count == 0" in resource)

# Rollback is crash-aware and fail-closed.
check("Rollback journal binds PID, creation ticks, session ID and executable path", all(
    token in resource for token in ("StartTimeUtcTicks", "SessionId", "ExecutablePath", "OriginalPriority")))
check("Rollback journal has byte and entry limits", "MaximumJournalBytes" in resource and "MaximumJournalEntries" in resource)
check("Rollback journal is flushed and atomically replaced", "stream.Flush(flushToDisk: true)" in resource and "File.Move(temporaryPath, JournalPath, overwrite: true)" in resource)
check("Journal is persisted before the process priority setter is reached", resource.index("if (!PersistJournalLocked())") < resource.index("if (lease.TryApply())"))
check("Journal persistence failure fails closed before applying priority", "no new priority changes are allowed" in resource and "OriginalPriorities.Remove(identity);\n                    lease.Dispose();" in resource)
check("Recovery rejects PID reuse, different session and different EXE path", all(
    token in resource for token in ("entry.Identity.Matches(process.Id, process.StartTime.ToUniversalTime())", "process.SessionId != entry.SessionId", "entry.ExecutablePath", "Path.GetFullPath(actualPath)")))
check("Recovery preserves externally changed priorities", "process.PriorityClass == ProcessPriorityClass.BelowNormal" in resource and "Preserve priority changes made by the user or another optimizer" in resource)
check("Access-denied restorations remain journaled for retry", "NeedsRecovery = true" in resource and "DeferredRecoveryEntries" in resource)
on_loaded = shell[shell.index("private void OnLoaded"):]
check("Startup retries recovery even in Safe Mode", "ResourceGovernorService.RecoverInterruptedLeases" in on_loaded and on_loaded.index("ResourceGovernorService.RecoverInterruptedLeases") < on_loaded.index("if (!_safeMode)"))
check("Normal shell shutdown explicitly releases all background leases", "ResourceGovernorService.Release(\"Aether shutdown\")" in shell)

# User-facing controls and documentation must make the real boundaries clear.
check("XAML exposes an explicit background-throttling control and status", "x:Name=\"ResourceGovernorButton\"" in xaml and "x:Name=\"ResourceGovernorStatusText\"" in xaml)
check("UI control toggles the opt-in governor", "ToggleResourceGovernor_Click" in xaml and "ResourceGovernorService.Enabled = !ResourceGovernorService.Enabled" in shell)
check("Regression suite covers eligibility, process identity and journal validation", all(
    label in regression for label in (
        "TestResourceGovernorEligibility", "TestResourceGovernorProcessLifetime",
        "TestResourceGovernorJournalValidation", "TestResourceGovernorOptInLifecycle",
    )))
check("Docs state the governor does not suspend or terminate processes", "не приостанавливается" in stage_docs and "не завершается" in stage_docs)
check("Docs explicitly reject a guaranteed FPS claim", "не гарантируют" in stage_docs and "FPS" in stage_docs and "прирост FPS может отсутствовать" in stage_docs)
check("Roadmap records the implemented feature and outstanding Windows acceptance", "Stage 3.18.23" in roadmap and "Windows-приёмка" in roadmap)
check("Launcher docs explain the separate opt-in and recovery journal", "Stage 3.18.23" in launcher_docs and "rollback-журнал" in launcher_docs)

# Cumulative validation and Windows CI.
check("Cumulative static gate runs Stage 3.18.23", '"tests/Validate-Aether-Stage31823.py"' in static_runner)
check("Dedicated Windows workflow runs Stage 3.18.23 validator", "Run Stage 3.18.23 game resource governor validator" in workflow and "tests/Validate-Aether-Stage31823.py" in workflow)
check("Main Windows CI builds and runs the C# regression suite", "dotnet build Aether.sln" in windows_workflow and "Run isolated Windows regression suite" in windows_workflow)
check("Historical manifest validators accept Stage 3.18.23 overrides", all(
    token in read(f"tests/Validate-Aether-Stage318{stage}.py")
    for stage, token in ((12, "range(13, 24)"), (13, "range(14, 24)"), (14, "range(15, 24)"))))
check("Manifest-chain validator resolves stages 12 through 23", "STAGES = tuple(range(12, 24))" in read("tests/Validate-Aether-Stage31818.py"))

# Verify this stage's incremental manifest against the actual changed files.
manifest_path = ROOT / "STAGE-3.18.23-MANIFEST.txt"
manifest_ok = manifest_path.is_file()
manifest_self_size_ok = False
manifest_entries = 0
if manifest_path.is_file():
    try:
        lines = manifest_path.read_text(encoding="utf-8-sig").splitlines()
        seen: set[str] = set()
        later_overrides: set[str] = set()
        for later_manifest_name in ("STAGE-3.19.0-MANIFEST.txt", "STAGE-3.19.1-MANIFEST.txt", "STAGE-3.20-MANIFEST.txt", "STAGE-3.21-MANIFEST.txt"):
            later_manifest = ROOT / later_manifest_name
            if not later_manifest.is_file():
                continue
            for later_line in later_manifest.read_text(encoding="utf-8-sig").splitlines():
                later_fields = later_line.split("\t")
                if len(later_fields) == 3 and later_fields[0] and later_fields[1].endswith(" bytes"):
                    later_overrides.add(later_fields[0])
        for line in lines:
            if "\t" not in line:
                continue
            fields = line.split("\t")
            if len(fields) != 3:
                manifest_ok = False
                continue
            relative, size_field, hash_field = fields
            path = PurePosixPath(relative)
            if relative in seen or path.is_absolute() or ".." in path.parts or "\\" in relative:
                manifest_ok = False
                continue
            seen.add(relative)
            if not re.fullmatch(r"[0-9]+ bytes", size_field):
                manifest_ok = False
                continue
            expected_size = int(size_field[:-6])
            target = ROOT / relative
            if relative == manifest_path.name:
                manifest_self_size_ok = target.stat().st_size == expected_size and hash_field == "SHA-256 omitted (self-reference)"
                continue
            if relative in later_overrides:
                # A later stage deliberately replaces this historical payload; its current
                # bytes are verified by the newer manifest and the cross-stage chain validator.
                manifest_entries += 1
                continue
            expected_hash_match = re.fullmatch(r"SHA-256 ([0-9a-f]{64})", hash_field)
            if not expected_hash_match or not target.is_file():
                manifest_ok = False
                continue
            payload = target.read_bytes()
            manifest_ok = manifest_ok and len(payload) == expected_size
            manifest_ok = manifest_ok and hashlib.sha256(payload).hexdigest() == expected_hash_match.group(1)
            manifest_entries += 1
    except (OSError, ValueError):
        manifest_ok = False
check("Stage 3.18.23 manifest contains valid checksums for every incremental payload file", manifest_ok and manifest_entries >= 15)
check("Stage 3.18.23 manifest records its final self-size", manifest_self_size_ok)


# Structural source checks are not a compiler, but catch malformed delimiters and XML.
try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    pairs = {")": "(", "]": "[", "}": "{"}
    for relative in (
        "src/Aether/Desktop/ShellWindow.xaml.cs",
        "src/Aether/Launcher/ProcessLaunchService.cs",
        "src/Aether/Services/GameSessionTracker.cs",
        "src/Aether/Core/SettingsService.cs",
        "src/Aether/System/PerformanceService.cs",
        "src/Aether/System/ResourceGovernorService.cs",
        "tests/Aether.RegressionTests/Program.cs",
    ):
        source = read(relative)
        stack: list[str] = []
        valid = bool(source)
        for token_type, value in lex(source, CSharpLexer()):
            if token_type in Token.Comment or token_type in Token.Literal.String:
                continue
            for character in value:
                if character in "([{":
                    stack.append(character)
                elif character in pairs:
                    if not stack or stack.pop() != pairs[character]:
                        valid = False
                        break
            if not valid:
                break
        check(f"C# lexical delimiters: {relative}", valid and not stack)
except ImportError:
    check("Pygments dependency is installed for C# lexical checks", False)

for relative in ("src/Aether/Aether.csproj", "src/Aether/Desktop/ShellWindow.xaml"):
    try:
        ET.parse(ROOT / relative)
        check(f"XML parses: {relative}", True)
    except (OSError, ET.ParseError):
        check(f"XML parses: {relative}", False)

check("Governor does not suspend, terminate or change affinity of processes", all(
    token not in resource for token in ("SuspendThread(", "NtSuspendProcess(", "Process.Kill(", "SetProcessAffinityMask(")))

failed = 0
for label, passed in checks:
    print(("PASS | " if passed else "FAIL | ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed}/{len(checks)} PASS")
sys.exit(1 if failed else 0)
