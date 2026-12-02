#!/usr/bin/env python3
"""Focused source-contract checks for Stage 3.20 per-app background scheduling."""
from pathlib import Path
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
SETTINGS = (ROOT / "src/Aether/Core/SettingsService.cs").read_text(encoding="utf-8-sig")
GOVERNOR = (ROOT / "src/Aether/System/ResourceGovernorService.cs").read_text(encoding="utf-8-sig")
SHELL_CS = (ROOT / "src/Aether/Desktop/ShellWindow.xaml.cs").read_text(encoding="utf-8-sig")
SHELL_XAML = (ROOT / "src/Aether/Desktop/ShellWindow.xaml").read_text(encoding="utf-8-sig")
RULES_CS = (ROOT / "src/Aether/Desktop/BackgroundAppRulesWindow.xaml.cs").read_text(encoding="utf-8-sig")
RULES_XAML_PATH = ROOT / "src/Aether/Desktop/BackgroundAppRulesWindow.xaml"
REGRESSION = (ROOT / "tests/Aether.RegressionTests/Program.cs").read_text(encoding="utf-8-sig")
DOC = (ROOT / "docs/50_STAGE3_20_PER_APP_GOVERNOR_RU.md").read_text(encoding="utf-8")

checks: list[tuple[str, bool]] = []
def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

check("Settings contain exact-path background rules", "List<BackgroundProcessRuleDto> BackgroundProcessRules" in SETTINGS)
check("Rules store process name, full path and action", all(token in SETTINGS for token in ("string ProcessName", "string ExecutablePath", "string Action")))
check("Rule normalization requires fully-qualified paths", "Path.IsPathFullyQualified(rule.ExecutablePath)" in SETTINGS)
check("Rule normalization caps entries at 128", "normalizedBackgroundRules.Count >= 128" in SETTINGS)
check("Unknown actions normalize to Keep", '"keep"' in SETTINGS and '"belownormal"' in SETTINGS and "_ => \"keep\"" in SETTINGS)
check("Governor requires at least one explicit BelowNormal rule", 'string.Equals(rule.Action, "belownormal"' in GOVERNOR and "explicit background application rules" in GOVERNOR)
check("Governor matches a canonical exact executable path", "HasMatchingThrottleRule(executablePath, rules)" in GOVERNOR and "StringComparison.OrdinalIgnoreCase" in GOVERNOR)
check("Unknown applications are not throttled by default", "return HasMatchingThrottleRule(executablePath, rules);" in GOVERNOR)
check("Discord remains unconditionally protected", '"discord"' in GOVERNOR and "IsHardProtectedProcessName(processName)" in GOVERNOR)
check("Rules can be applied immediately during a game", "public static void RefreshImmediately()" in GOVERNOR and "ResourceGovernorService.RefreshImmediately()" in RULES_CS)
check("Removed rules release existing priority leases", "HasMatchingThrottleRule(lease.ExecutablePath, configuredRules)" in GOVERNOR and "lease.DisposeAndReportRestoration()" in GOVERNOR)
check("Process enumeration is bounded to current interactive session", "process.SessionId != currentSessionId" in RULES_CS)
check("Rule dialog enumerates exact executable paths", "Path.GetFullPath(path)" in RULES_CS and "ExecutablePath" in RULES_CS)
check("Hard-protected processes cannot be assigned BelowNormal", "selected.IsHardProtected" in RULES_CS and "ResourceGovernorService.IsHardProtectedProcessName" in RULES_CS)
check("Rule edits roll back in memory when persistence fails", "if (!SettingsService.TrySave())" in RULES_CS and "settings.BackgroundProcessRules = previousRules" in RULES_CS)
check("No process suspension/termination API is used by new UI", all(token not in RULES_CS for token in ("SuspendThread", "NtSuspendProcess", "Kill()", "CloseMainWindow")))
check("Monitor captures the latest nullable pre-game sample without substituting an in-game value", "_lastMonitorSnapshot" in SHELL_CS and "_gameStartBaselineSnapshot = _lastMonitorSnapshot;" in SHELL_CS)
check("Comparison displays before, during and delta readings", all(token in SHELL_CS for token in ("До игры:", "Сейчас:", "\\nΔ:")))
check("Monitor compares CPU, RAM, GPU and VRAM", all(token in SHELL_CS for token in ("baseline.CpuPercent", "baseline.RamUsedMb", "baseline.Gpu3dPercent", "baseline.GpuDedicatedMb")))
check("Comparison is surfaced in main UI", 'x:Name="PerformanceDeltaText"' in SHELL_XAML and "PerformanceDeltaControl.Text" in SHELL_CS)
check("User can open background app rules from main panel", 'Click="OpenBackgroundAppRules_Click"' in SHELL_XAML and "private void OpenBackgroundAppRules_Click" in SHELL_CS)
check("Governor controls are visible in shell", 'x:Name="ResourceGovernorButton"' in SHELL_XAML and 'x:Name="ResourceGovernorStatusText"' in SHELL_XAML and "ResourceGovernorControl.Visibility = Visibility.Visible" in SHELL_CS)
check("Regression covers exact-path Yandex rule and Discord protection", all(token in REGRESSION for token in ("An exact user-selected Yandex Music executable may be lowered", "Another executable with the same process name", "Discord must remain protected")))
check("Regression covers unknown-app default Keep", "Unknown applications must remain unchanged" in REGRESSION)
check("Documentation describes reversible scheduling and limits", all(token in DOC for token in ("не приостанавливаются", "BelowNormal", "Discord", "EXE-пути", "FPS")))

try:
    ET.parse(RULES_XAML_PATH)
    check("Background application rules XAML parses", True)
except ET.ParseError:
    check("Background application rules XAML parses", False)

try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    for relative in ("src/Aether/Desktop/BackgroundAppRulesWindow.xaml.cs", "src/Aether/System/ResourceGovernorService.cs", "src/Aether/Core/SettingsService.cs", "tests/Aether.RegressionTests/Program.cs"):
        stack: list[str] = []
        valid = True
        for token_type, value in lex((ROOT / relative).read_text(encoding="utf-8-sig"), CSharpLexer()):
            if token_type in Token.Comment or token_type in Token.Literal.String:
                continue
            for character in value:
                if character in "([{":
                    stack.append(character)
                elif character in ")]}":
                    expected = {")": "(", "]": "[", "}": "{"}[character]
                    if not stack or stack.pop() != expected:
                        valid = False
                        break
            if not valid:
                break
        check(f"C# lexical delimiters: {relative}", valid and not stack)
except ImportError:
    check("Pygments dependency is installed for C# lexical checks", False)


# Verify the incremental payload manifest, including every changed/new file and its self-size.
MANIFEST_PATH = ROOT / "STAGE-3.20-MANIFEST.txt"
manifest_ok = MANIFEST_PATH.is_file()
manifest_self_size_ok = False
manifest_seen: set[str] = set()
manifest_payload_count = 0
if manifest_path_exists := MANIFEST_PATH.is_file():
    try:
        for line in MANIFEST_PATH.read_text(encoding="utf-8-sig").splitlines():
            fields = line.split("\t")
            if len(fields) != 3:
                continue
            relative, size_field, hash_field = fields
            if not size_field.endswith(" bytes"):
                continue
            if relative in manifest_seen:
                manifest_ok = False
                continue
            manifest_seen.add(relative)
            try:
                expected_size = int(size_field[:-6])
                target = ROOT / relative
                if relative == MANIFEST_PATH.name:
                    manifest_self_size_ok = target.stat().st_size == expected_size and hash_field == "SHA-256 omitted (self-reference)"
                    continue
                # Later incremental stages may intentionally replace documentation,
                # CI or validator files from this package. Resolve to the newest hash.
                later_override = None
                for later_name in ("STAGE-3.21-MANIFEST.txt", "STAGE-3.21.1-MANIFEST.txt", "STAGE-3.21.2-MANIFEST.txt", "STAGE-3.22-MANIFEST.txt", "STAGE-3.23-MANIFEST.txt", "STAGE-3.24-MANIFEST.txt", "STAGE-3.24.1-MANIFEST.txt", "STAGE-3.25-MANIFEST.txt"):
                    later_path = ROOT / later_name
                    if not later_path.is_file():
                        continue
                    for later_line in later_path.read_text(encoding="utf-8-sig").splitlines():
                        later_fields = later_line.split("\t")
                        if len(later_fields) == 3 and later_fields[0] == relative and later_fields[1].endswith(" bytes"):
                            later_override = (int(later_fields[1][:-6]), later_fields[2].removeprefix("SHA-256 "))
                if later_override is not None:
                    expected_size, expected_hash = later_override
                else:
                    expected_hash = hash_field.removeprefix("SHA-256 ")
                if not target.is_file() or not expected_hash or expected_hash == "omitted (self-reference)":
                    manifest_ok = False
                    continue
                import hashlib
                payload = target.read_bytes()
                manifest_ok = manifest_ok and len(payload) == expected_size and hashlib.sha256(payload).hexdigest() == expected_hash
                manifest_payload_count += 1
            except (OSError, ValueError):
                manifest_ok = False
    except OSError:
        manifest_ok = False
check("Stage 3.20 manifest hashes every changed/new payload file", manifest_ok and manifest_payload_count >= 15)
check("Stage 3.20 manifest records its final self-size", manifest_self_size_ok)

failures = 0
for label, passed in checks:
    print(("PASS | " if passed else "FAIL | ") + label)
    failures += not passed
print(f"RESULT: {len(checks) - failures}/{len(checks)} PASS")
sys.exit(1 if failures else 0)
