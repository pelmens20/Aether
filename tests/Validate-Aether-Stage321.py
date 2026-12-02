#!/usr/bin/env python3
"""Stage 3.21 checks for startup recovery safety and documentation package integrity."""
from pathlib import Path
import hashlib
import re
import sys

ROOT = Path(__file__).resolve().parents[1]
APP = (ROOT / "src/Aether/App.xaml.cs").read_text(encoding="utf-8-sig")
RECOVERY = (ROOT / "src/Aether/Services/StartupRecoveryService.cs").read_text(encoding="utf-8-sig")
SHELL = (ROOT / "src/Aether/Desktop/ShellWindow.xaml.cs").read_text(encoding="utf-8-sig")
REGRESSION = (ROOT / "tests/Aether.RegressionTests/Program.cs").read_text(encoding="utf-8-sig")
STATIC = (ROOT / "tests/Validate-Aether-Static.py").read_text(encoding="utf-8-sig")
WORKFLOW = (ROOT / ".github/workflows/plugin-worker-environment.yml").read_text(encoding="utf-8-sig")

checks: list[tuple[str, bool]] = []
def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

check("StartupRecoveryService exists and owns the startup marker", "class StartupRecoveryService" in RECOVERY and '".startup-in-progress"' in RECOVERY)
check("Startup marker write is flushed to disk", "Flush(flushToDisk: true)" in RECOVERY)
check("BeginStartup reports a previous marker before rewriting it", "var previousRunWasInterrupted = File.Exists(MarkerPath)" in RECOVERY and "return previousRunWasInterrupted" in RECOVERY)
check("Startup marker recovery test is wired into Windows regression suite", "TestStartupRecoveryMarker" in REGRESSION and "StartupRecoveryService.BeginStartup()" in REGRESSION)
check("Host obtains single-instance mutex before writing marker", APP.find("new System.Threading.Mutex") < APP.find("StartupRecoveryService.BeginStartup()"))
check("Host honors explicit safe-mode and one-time normal-mode switches", "--safe-mode" in APP and "--normal-mode" in APP)
check("Interrupted startup selects Safe Mode by default", "interruptedStartup && !forceNormalMode" in APP)
check("Recovery marker persistence failure cannot be bypassed by --normal-mode", all(token in APP for token in (
    "var recoveryStateUnavailable = false", "recoveryStateUnavailable = true",
    "forceSafeMode || recoveryStateUnavailable || (interruptedStartup && !forceNormalMode)",
    "--normal-mode was ignored because startup recovery state could not be persisted.")))
check("Recovery window really constructs a Safe Mode shell", "new ShellWindow(safeMode: true)" in APP)
check("Normal startup passes the selected safe-mode state to shell", "new ShellWindow(safeMode: safeMode)" in APP)
check("Clean marker is removed only after healthy shell startup", "var healthyShell = MainWindow is ShellWindow activeShell && activeShell.IsStartupHealthy" in APP and "StartupRecoveryService.MarkCleanShutdown()" in APP)
check("Settings are saved only after a healthy shell passes startup health", all(token in APP for token in (
    "if (healthyShell)", "SettingsService.Save();", "settings save was skipped and the recovery marker was retained.")))
check("Safe Mode skips optional media and telemetry initialization", "if (_safeMode)" in SHELL and "Do not initialize the media-session component in Safe Mode" in SHELL)
check("Single-instance mutex lifetime is retained and rejected second instance skips host saves", "private System.Threading.Mutex? _singleInstanceMutex" in APP and "_singleInstanceMutex?.Dispose()" in APP and "if (!_hostLifecycleStarted)" in APP and "_hostLifecycleStarted = true" in APP)
check("Host fails closed when single-instance synchronization cannot be acquired", "startup is aborted" in APP and "Для защиты настроек и игровых процессов запуск отменён" in APP and "Shutdown();\n            return;" in APP)
check("Static gate includes Stage 3.21 and documentation validators", '"tests/Validate-Aether-Stage321.py"' in STATIC and '"tests/Validate-Aether-Documentation.py"' in STATIC)
check("Windows CI watches and runs Stage 3.21 documentation/startup validators", "tests/Validate-Aether-Stage321.py" in WORKFLOW and "Run Stage 3.21 startup recovery validator" in WORKFLOW)

required_docs = [
    "docs/51_USER_GUIDE_RU.md", "docs/52_DEVELOPER_GUIDE_RU.md", "docs/53_PERFORMANCE_BOOST_RU.md",
    "docs/54_MEDIA_AND_THEMES_RU.md", "docs/55_TROUBLESHOOTING_RU.md", "docs/56_RELEASE_CHECKLIST_RU.md",
]
check("All six new user/developer guides exist", all((ROOT / path).is_file() for path in required_docs))

manifest_path = ROOT / "STAGE-3.21-MANIFEST.txt"
override_manifest_paths = (ROOT / "STAGE-3.21.1-MANIFEST.txt", ROOT / "STAGE-3.21.2-MANIFEST.txt", ROOT / "STAGE-3.22-MANIFEST.txt", ROOT / "STAGE-3.23-MANIFEST.txt", ROOT / "STAGE-3.24-MANIFEST.txt", ROOT / "STAGE-3.24.1-MANIFEST.txt", ROOT / "STAGE-3.25-MANIFEST.txt")
overrides: dict[str, tuple[int, str]] = {}
override_manifest_ok = all(path.is_file() for path in override_manifest_paths)
if override_manifest_ok:
    try:
        for override_path in override_manifest_paths:
            for line in override_path.read_text(encoding="utf-8-sig").splitlines():
                fields = line.split("\t")
                if len(fields) != 3 or not fields[1].endswith(" bytes"):
                    continue
                overrides[fields[0]] = (int(fields[1][:-6]), fields[2])
    except (OSError, ValueError):
        override_manifest_ok = False
manifest_ok = manifest_path.is_file() and override_manifest_ok
self_size_ok = False
payload_count = 0
seen: set[str] = set()
if manifest_ok:
    for line in manifest_path.read_text(encoding="utf-8-sig").splitlines():
        fields = line.split("\t")
        if len(fields) != 3 or not fields[1].endswith(" bytes"):
            continue
        relative, size_field, hash_field = fields
        if relative in seen:
            manifest_ok = False
            continue
        seen.add(relative)
        try:
            expected_size = int(size_field[:-6])
            override = overrides.get(relative)
            if override is not None:
                expected_size, hash_field = override
            path = ROOT / relative
            if relative == manifest_path.name:
                self_size_ok = path.stat().st_size == expected_size and hash_field == "SHA-256 omitted (self-reference)"
                continue
            payload = path.read_bytes()
            manifest_ok = manifest_ok and len(payload) == expected_size and hashlib.sha256(payload).hexdigest() == hash_field.removeprefix("SHA-256 ")
            payload_count += 1
        except (OSError, ValueError):
            manifest_ok = False
check("Stage 3.21.1, 3.21.2, 3.22, 3.23, 3.24 and 3.24.1 override manifests are available for superseded files", override_manifest_ok)
check("StartupRecoveryService explicitly imports System.IO for Windows WPF compilation", "using System.IO;" in RECOVERY.split("namespace", 1)[0])
check("Stage 3.21 manifest verifies every changed/new payload file through latest overrides", manifest_ok and payload_count >= 15)
check("Stage 3.21 manifest records exact self-size", self_size_ok)

try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    for relative in ("src/Aether/App.xaml.cs", "src/Aether/Services/StartupRecoveryService.cs"):
        stack: list[str] = []
        valid = True
        for token_type, value in lex((ROOT / relative).read_text(encoding="utf-8-sig"), CSharpLexer()):
            if token_type in Token.Comment or token_type in Token.Literal.String:
                continue
            for character in value:
                if character in "([{": stack.append(character)
                elif character in ")]}":
                    expected = {")": "(", "]": "[", "}": "{"}[character]
                    if not stack or stack.pop() != expected:
                        valid = False
                        break
            if not valid: break
        check(f"C# lexical delimiters: {relative}", valid and not stack)
except ImportError:
    check("Pygments dependency available for C# lexical checks", False)

failed = 0
for label, passed in checks:
    print(("PASS | " if passed else "FAIL | ") + label)
    failed += not passed
print(f"RESULT: {len(checks)-failed}/{len(checks)} PASS")
sys.exit(1 if failed else 0)
