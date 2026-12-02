#!/usr/bin/env python3
"""Stage 3.21.1 regression checks for the StartupRecoveryService System.IO import."""
from pathlib import Path, PurePosixPath
import hashlib
import re
import sys

ROOT = Path(__file__).resolve().parents[1]
SERVICE_PATH = ROOT / "src/Aether/Services/StartupRecoveryService.cs"
SERVICE = SERVICE_PATH.read_text(encoding="utf-8-sig")
OLD_VALIDATOR = (ROOT / "tests/Validate-Aether-Stage321.py").read_text(encoding="utf-8-sig")
STATIC = (ROOT / "tests/Validate-Aether-Static.py").read_text(encoding="utf-8-sig")
WORKFLOW = (ROOT / ".github/workflows/plugin-worker-environment.yml").read_text(encoding="utf-8-sig")
DOC = ROOT / "docs/57_STAGE3_21_1_BUILD_FIX_RU.md"
MANIFEST = ROOT / "STAGE-3.21.1-MANIFEST.txt"

checks: list[tuple[str, bool]] = []
def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

header = SERVICE.split("namespace", 1)[0]
check("StartupRecoveryService explicitly imports System.IO", "using System.IO;" in header)
APP = (ROOT / "src/Aether/App.xaml.cs").read_text(encoding="utf-8-sig")
check("Recovery marker write failures independently force Safe Mode", "recoveryStateUnavailable" in APP and "forceSafeMode || recoveryStateUnavailable" in APP)
check("Settings save is guarded by the healthy-shell state", "if (healthyShell)" in APP and "settings save was skipped" in APP)
check("File-system APIs used by the service are present", all(token in SERVICE for token in (
    "Path.Combine", "Directory.CreateDirectory", "File.Exists", "new FileStream(",
    "FileMode.Create", "FileAccess.Write", "FileShare.Read", "File.Delete")))
check("Stage 3.21 validator resolves the 3.21.1 and 3.21.2 override manifests", '"STAGE-3.21.2-MANIFEST.txt"' in OLD_VALIDATOR and "overrides.get(relative)" in OLD_VALIDATOR)
check("Cumulative static gate runs the Stage 3.21.1 and 3.21.2 validators", '"tests/Validate-Aether-Stage3211.py"' in STATIC and '"tests/Validate-Aether-Stage3212.py"' in STATIC)
check("Historical 3.18.12/13/14 validators recognize Stage 3.21.2 overrides", all(
    "STAGE-3.21.2-MANIFEST.txt" in (ROOT / path).read_text(encoding="utf-8-sig")
    for path in ("tests/Validate-Aether-Stage31812.py", "tests/Validate-Aether-Stage31813.py", "tests/Validate-Aether-Stage31814.py")))
check("Cross-stage manifest resolver includes Stage 3.21.2", "STAGE-3.21.2-MANIFEST.txt" in (ROOT / "tests/Validate-Aether-Stage31818.py").read_text(encoding="utf-8-sig"))
check("Stage 3.20 manifest validator accepts latest Stage 3.21.2 overrides", "STAGE-3.21.2-MANIFEST.txt" in (ROOT / "tests/Validate-Aether-Stage320.py").read_text(encoding="utf-8-sig"))
check("Windows CI watches Stage 3.21.1 inputs", all(token in WORKFLOW for token in (
    "STAGE-3.21.1-MANIFEST.txt", "STAGE-3.21.2-MANIFEST.txt", "docs/57_STAGE3_21_1_BUILD_FIX_RU.md", "docs/58_STAGE3_21_2_RECOVERY_FAILSAFE_RU.md", "tests/Validate-Aether-Stage3211.py")))
check("Windows CI executes Stage 3.21.1 validator", "Run Stage 3.21.1 explicit System.IO compile regression validator" in WORKFLOW)
check("Windows CI performs a Release WPF application build", "dotnet build src/Aether/Aether.csproj --configuration Release" in WORKFLOW)
check("Build-fix documentation records cause, correction and verification boundary", DOC.is_file() and all(token in DOC.read_text(encoding="utf-8") for token in (
    "CS0103", "CS0246", "using System.IO;", "ожидает подтверждения")))

manifest_ok = MANIFEST.is_file()
override_manifest_paths = (ROOT / "STAGE-3.21.2-MANIFEST.txt", ROOT / "STAGE-3.22-MANIFEST.txt", ROOT / "STAGE-3.23-MANIFEST.txt", ROOT / "STAGE-3.24-MANIFEST.txt", ROOT / "STAGE-3.24.1-MANIFEST.txt", ROOT / "STAGE-3.25-MANIFEST.txt")
override_manifest_ok = all(path.is_file() for path in override_manifest_paths)
current_overrides: dict[str, tuple[int, str]] = {}
if override_manifest_ok:
    try:
        for override_manifest_path in override_manifest_paths:
            for line in override_manifest_path.read_text(encoding="utf-8-sig").splitlines():
                fields = line.split("\t")
                if len(fields) == 3 and fields[1].endswith(" bytes"):
                    current_overrides[fields[0]] = (int(fields[1][:-6]), fields[2])
    except (OSError, ValueError):
        override_manifest_ok = False
self_size_ok = False
payload_count = 0
seen: set[str] = set()
required = {
    "src/Aether/Services/StartupRecoveryService.cs",
    "tests/Validate-Aether-Stage321.py",
    "tests/Validate-Aether-Stage3211.py",
    "tests/Validate-Aether-Static.py",
    "tests/Validate-Aether-Stage31812.py",
    "tests/Validate-Aether-Stage31813.py",
    "tests/Validate-Aether-Stage31814.py",
    "tests/Validate-Aether-Stage31818.py",
    "tests/Validate-Aether-Stage320.py",
    ".github/workflows/plugin-worker-environment.yml",
    "docs/57_STAGE3_21_1_BUILD_FIX_RU.md",
}
entries: dict[str, tuple[int, str]] = {}
if manifest_ok:
    try:
        lines = MANIFEST.read_text(encoding="utf-8-sig").splitlines()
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
        rel_path = PurePosixPath(relative)
        if rel_path.is_absolute() or ".." in rel_path.parts or "\\" in relative:
            manifest_ok = False
            continue
        try:
            expected_size = int(size_field[:-6])
            override = current_overrides.get(relative)
            if override is not None:
                expected_size, hash_field = override
            target = ROOT / relative
            if relative == MANIFEST.name:
                self_size_ok = target.stat().st_size == expected_size and hash_field == "SHA-256 omitted (self-reference)"
                entries[relative] = (expected_size, hash_field)
                continue
            payload = target.read_bytes()
            manifest_ok = manifest_ok and len(payload) == expected_size
            manifest_ok = manifest_ok and hashlib.sha256(payload).hexdigest() == hash_field.removeprefix("SHA-256 ")
            manifest_ok = manifest_ok and bool(re.fullmatch(r"SHA-256 [0-9a-f]{64}", hash_field))
            entries[relative] = (expected_size, hash_field)
            payload_count += 1
        except (OSError, ValueError):
            manifest_ok = False
check("Stage 3.21.2/3.22/3.23/3.24 override manifests exist for superseded Stage 3.21.1 files", override_manifest_ok)
check("Stage 3.21.1 manifest contains every changed/new file", required.issubset(entries))
check("Stage 3.21.1 manifest hashes all payloads and has unique safe paths", manifest_ok and payload_count >= len(required))
check("Stage 3.21.1 manifest records its exact self-size", self_size_ok)

try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    stack: list[str] = []
    valid = True
    pairs = {")": "(", "]": "[", "}": "{"}
    for token_type, value in lex(SERVICE, CSharpLexer()):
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
    check("StartupRecoveryService C# lexical delimiters are balanced", valid and not stack)
except ImportError:
    check("Pygments dependency is installed for C# lexical validation", False)

failed = 0
for label, passed in checks:
    print(("PASS | " if passed else "FAIL | ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed}/{len(checks)} PASS")
sys.exit(1 if failed else 0)
