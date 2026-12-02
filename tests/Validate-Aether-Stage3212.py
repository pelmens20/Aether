#!/usr/bin/env python3
"""Stage 3.21.2 checks for fail-safe startup recovery and safe settings persistence."""
from pathlib import Path, PurePosixPath
import hashlib
import re
import sys

ROOT = Path(__file__).resolve().parents[1]
APP_PATH = ROOT / "src/Aether/App.xaml.cs"
APP = APP_PATH.read_text(encoding="utf-8-sig")
DOC_PATH = ROOT / "docs/58_STAGE3_21_2_RECOVERY_FAILSAFE_RU.md"
MANIFEST_PATH = ROOT / "STAGE-3.21.2-MANIFEST.txt"
OVERRIDE_MANIFEST_PATHS = (ROOT / "STAGE-3.22-MANIFEST.txt", ROOT / "STAGE-3.23-MANIFEST.txt", ROOT / "STAGE-3.24-MANIFEST.txt", ROOT / "STAGE-3.24.1-MANIFEST.txt", ROOT / "STAGE-3.25-MANIFEST.txt")
STATIC = (ROOT / "tests/Validate-Aether-Static.py").read_text(encoding="utf-8-sig")
WORKFLOW = (ROOT / ".github/workflows/plugin-worker-environment.yml").read_text(encoding="utf-8-sig")
STAGE321 = (ROOT / "tests/Validate-Aether-Stage321.py").read_text(encoding="utf-8-sig")
STAGE3211 = (ROOT / "tests/Validate-Aether-Stage3211.py").read_text(encoding="utf-8-sig")
checks: list[tuple[str, bool]] = []

def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

# Recovery-state classification.
check("Recovery persistence failure has a state separate from a stale marker", all(token in APP for token in (
    "var interruptedStartup = false", "var recoveryStateUnavailable = false", "recoveryStateUnavailable = true")))
check("Safe Mode is mandatory when the current recovery marker cannot be persisted", "forceSafeMode || recoveryStateUnavailable || (interruptedStartup && !forceNormalMode)" in APP)
check("--normal-mode is explicitly ignored when recovery persistence is unavailable", "--normal-mode was ignored because startup recovery state could not be persisted." in APP)
check("--normal-mode remains available for a prior interrupted run only", "else if (forceNormalMode && interruptedStartup && !forceSafeMode)" in APP)
check("Explicit --safe-mode always takes precedence", "forceSafeMode || recoveryStateUnavailable" in APP)

# Settings persistence and marker lifecycle.
healthy = "var healthyShell = MainWindow is ShellWindow activeShell && activeShell.IsStartupHealthy"
check("Exit health is determined from the actual shell health flag", healthy in APP)
healthy_pos = APP.find(healthy)
save_pos = APP.find("SettingsService.Save();", healthy_pos)
marker_pos = APP.find("StartupRecoveryService.MarkCleanShutdown();", healthy_pos)
warning_pos = APP.find("settings save was skipped and the recovery marker was retained.", healthy_pos)
check("Settings save and marker removal occur inside the healthy-shell branch", healthy_pos >= 0 and healthy_pos < save_pos < marker_pos < warning_pos)
check("Unhealthy/recovery-window exit retains the marker and skips settings save", "else" in APP[marker_pos:warning_pos] and "recovery marker was retained" in APP[warning_pos:])
check("Single-instance mutex is still released after either exit path", "_singleInstanceMutex?.ReleaseMutex()" in APP and APP.find("_singleInstanceMutex?.ReleaseMutex()") > warning_pos)

# Historical and cumulative validators follow the successor manifest chain.
check("Stage 3.21 validator resolves Stage 3.21.2 checksums", "STAGE-3.21.2-MANIFEST.txt" in STAGE321 and "overrides.get(relative)" in STAGE321)
check("Stage 3.21.1 validator resolves Stage 3.21.2 overrides", "STAGE-3.21.2-MANIFEST.txt" in STAGE3211 and "current_overrides.get(relative)" in STAGE3211)
for relative in (
    "tests/Validate-Aether-Stage31812.py",
    "tests/Validate-Aether-Stage31813.py",
    "tests/Validate-Aether-Stage31814.py",
    "tests/Validate-Aether-Stage31818.py",
    "tests/Validate-Aether-Stage320.py",
):
    check(f"{relative} recognizes the Stage 3.21.2 manifest", "STAGE-3.21.2-MANIFEST.txt" in (ROOT / relative).read_text(encoding="utf-8-sig"))
check("Cumulative static gate runs the new Stage 3.21.2 validator", '"tests/Validate-Aether-Stage3212.py"' in STATIC)
check("Windows CI watches the Stage 3.21.2 manifest and validator", "STAGE-3.21.2-MANIFEST.txt" in WORKFLOW and "tests/Validate-Aether-Stage3212.py" in WORKFLOW)
check("Windows CI executes the Stage 3.21.2 validator", "Run Stage 3.21.2 recovery fail-safe validator" in WORKFLOW)
check("Russian recovery documentation describes both failure modes", DOC_PATH.is_file() and all(token in DOC_PATH.read_text(encoding="utf-8") for token in (
    "recoveryStateUnavailable", "--normal-mode", "SettingsService.Save()", "Safe Mode")))

# Manifest integrity: only safe relative paths, no duplicates, exact bytes and SHA-256.
manifest_ok = MANIFEST_PATH.is_file() and all(path.is_file() for path in OVERRIDE_MANIFEST_PATHS)
overrides: dict[str, tuple[int, str]] = {}
for override_manifest_path in OVERRIDE_MANIFEST_PATHS:
    if not override_manifest_path.is_file():
        continue
    try:
        for line in override_manifest_path.read_text(encoding="utf-8-sig").splitlines():
            fields = line.split("\t")
            if len(fields) == 3 and fields[1].endswith(" bytes"):
                overrides[fields[0]] = (int(fields[1][:-6]), fields[2])
    except (OSError, ValueError):
        manifest_ok = False
self_size_ok = False
payload_count = 0
seen: set[str] = set()
required = {
    ".github/workflows/plugin-worker-environment.yml",
    "docs/58_STAGE3_21_2_RECOVERY_FAILSAFE_RU.md",
    "src/Aether/App.xaml.cs",
    "tests/Validate-Aether-Stage31812.py",
    "tests/Validate-Aether-Stage31813.py",
    "tests/Validate-Aether-Stage31814.py",
    "tests/Validate-Aether-Stage31818.py",
    "tests/Validate-Aether-Stage320.py",
    "tests/Validate-Aether-Stage321.py",
    "tests/Validate-Aether-Stage3211.py",
    "tests/Validate-Aether-Stage3212.py",
    "tests/Validate-Aether-Static.py",
}
entries: dict[str, tuple[int, str]] = {}
if manifest_ok:
    try:
        lines = MANIFEST_PATH.read_text(encoding="utf-8-sig").splitlines()
    except OSError:
        lines = []
        manifest_ok = False
    for line in lines:
        fields = line.split("\t")
        if len(fields) != 3 or not fields[1].endswith(" bytes"):
            continue
        relative, size_field, hash_field = fields
        if relative in seen:
            manifest_ok = False
            continue
        seen.add(relative)
        pure = PurePosixPath(relative)
        if pure.is_absolute() or ".." in pure.parts or "\\" in relative:
            manifest_ok = False
            continue
        try:
            expected_size = int(size_field[:-6])
            override = overrides.get(relative)
            if override is not None:
                expected_size, hash_field = override
            target = ROOT / relative
            if relative == MANIFEST_PATH.name:
                self_size_ok = target.stat().st_size == expected_size and hash_field == "SHA-256 omitted (self-reference)"
                entries[relative] = (expected_size, hash_field)
                continue
            payload = target.read_bytes()
            valid_hash = bool(re.fullmatch(r"SHA-256 [0-9a-f]{64}", hash_field))
            manifest_ok = manifest_ok and valid_hash and len(payload) == expected_size
            manifest_ok = manifest_ok and hashlib.sha256(payload).hexdigest() == hash_field.removeprefix("SHA-256 ")
            entries[relative] = (expected_size, hash_field)
            payload_count += 1
        except (OSError, ValueError):
            manifest_ok = False
check("Stage 3.21.2 manifest covers every changed/new file", required.issubset(entries))
check("Stage 3.21.2 manifest contains unique safe paths and exact payload hashes", manifest_ok and payload_count == len(required))
check("Stage 3.21.2 manifest records its exact self-size", self_size_ok)
check("Stage 3.22, 3.23 and 3.24 override manifests are available for superseded Stage 3.21.2 files", all(path.is_file() for path in OVERRIDE_MANIFEST_PATHS))

# C# lexical delimiters; this is structural validation, not compilation.
try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    stack: list[str] = []
    valid = True
    pairs = {")": "(", "]": "[", "}": "{"}
    for token_type, value in lex(APP, CSharpLexer()):
        if token_type in Token.Comment or token_type in Token.Literal.String:
            continue
        for character in value:
            if character in "([{":
                stack.append(character)
            elif character in ")]}":
                if not stack or stack.pop() != pairs[character]:
                    valid = False
                    break
        if not valid:
            break
    check("App.xaml.cs C# lexical delimiters are balanced", valid and not stack)
except ImportError:
    check("Pygments dependency is installed for C# lexical validation", False)

failed = 0
for label, passed in checks:
    print(("PASS | " if passed else "FAIL | ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed}/{len(checks)} PASS")
sys.exit(1 if failed else 0)
