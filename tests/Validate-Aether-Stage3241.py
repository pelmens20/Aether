#!/usr/bin/env python3
"""Stage 3.24.1 regressions for missing System.IO imports and safe CSV export."""
from pathlib import Path, PurePosixPath
import hashlib
import re
import sys

ROOT = Path(__file__).resolve().parents[1]
VIDEO = ROOT / "src/Aether/Desktop/VideoMiniPlayerWindow.xaml.cs"
SERVICE = ROOT / "src/Aether/Services/GamePerformanceReportService.cs"
TESTS = ROOT / "tests/Aether.PerformanceReports.Tests/Program.cs"
STAGE324_VALIDATOR = ROOT / "tests/Validate-Aether-Stage324.py"
STATIC = ROOT / "tests/Validate-Aether-Static.py"
WORKFLOW = ROOT / ".github/workflows/plugin-worker-environment.yml"
DOC = ROOT / "docs/62_STAGE3_24_1_BUILD_FIX_RU.md"
README = ROOT / "README.md"
MANIFEST = ROOT / "STAGE-3.24.1-MANIFEST.txt"

def read(path: Path) -> str:
    return path.read_text(encoding="utf-8-sig") if path.is_file() else ""

video, service, tests = read(VIDEO), read(SERVICE), read(TESTS)
stage324, static, workflow = read(STAGE324_VALIDATOR), read(STATIC), read(WORKFLOW)
doc, readme = read(DOC), read(README)
checks: list[tuple[str, bool]] = []
def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

check("VideoMiniPlayerWindow explicitly imports System.IO", "using System.IO;" in video.split("namespace ", 1)[0])
check("Video mini-player path construction is backed by explicit IO import", 'Path.Combine(localAppData, "Aether", "WebView2")' in video)
check("Video mini-player creates its WebView2 data folder", "Directory.CreateDirectory(userDataFolder)" in video)
check("GamePerformanceReportService explicitly imports System.IO", "using System.IO;" in service.split("namespace ", 1)[0])
check("CSV service references expected file APIs", all(token in service for token in ("Path.GetFullPath", "Directory.CreateDirectory", "new FileStream", "new StreamWriter", "File.Move", "IOException")))
check("CSV output remains atomically replaced from same-directory temporary file", "File.Move(temporaryPath, fullPath, overwrite: true)" in service and "FileOptions.WriteThrough" in service)
check("CSV temporary file cleanup remains in finally", "finally" in service and "File.Delete(temporaryPath)" in service)
check("Empty report export is rejected before touching the destination", "if (reports.Length == 0)" in service and "There are no completed game performance reports" in service)
check("Portable test protects an existing CSV when there are no reports", "empty.ExportCompletedReports(protectedTarget)" in tests and "keep-existing-report" in tests)
check("Portable test verifies no temporary file is created by rejected export", "empty export must not create temporary files" in tests.lower())
check("Portable test reports its assertion count dynamically", "assertionCount++" in tests and "passed={assertionCount}; failed=0" in tests)
check("Stage 3.24 historical validator consumes the Stage 3.25 latest override", "STAGE-3.25-MANIFEST.txt" in stage324 and "overrides.get(relative)" in stage324)
check("Historical 3.18.12/13/14/18 validators recognize Stage 3.25", all("STAGE-3.25-MANIFEST.txt" in read(ROOT / f"tests/Validate-Aether-Stage{stage}.py") for stage in ("31812", "31813", "31814", "31818")))
check("Historical 3.20/3.21/3.21.1/3.21.2/3.22/3.23 validators recognize Stage 3.25", all("STAGE-3.25-MANIFEST.txt" in read(ROOT / path) for path in ("tests/Validate-Aether-Stage320.py", "tests/Validate-Aether-Stage321.py", "tests/Validate-Aether-Stage3211.py", "tests/Validate-Aether-Stage3212.py", "tests/Validate-Aether-Stage322.py", "tests/Validate-Aether-Stage323.py")))
check("Cumulative static gate runs Stage 3.24.1 validator", '"tests/Validate-Aether-Stage3241.py"' in static)
check("Windows CI watches the updated sources and runs Stage 3.25 validator", all(token in workflow for token in ("STAGE-3.25-MANIFEST.txt", "GamePerformanceReportService.cs", "Validate-Aether-Stage325.py", "Run Stage 3.25 baseline delta validator")))
check("Stage documentation explains WPF temporary-project global-using issue", "временный WPF" in doc and "global usings" in doc and "System.IO" in doc)
check("README identifies Stage 3.25 and retains the explicit IO import fix note", "Актуальная база:** Stage 3.25" in readme and "using System.IO;" in readme)

# Source lexical balance for the two affected C# files.
try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    pairs = {")": "(", "]": "[", "}": "{"}
    for path, content in ((VIDEO, video), (SERVICE, service)):
        stack: list[str] = []
        valid = True
        for token_type, value in lex(content, CSharpLexer()):
            if token_type in Token.Comment or token_type in Token.Literal.String:
                continue
            for char in value:
                if char in "([{": stack.append(char)
                elif char in ")]}":
                    if not stack or stack.pop() != pairs[char]:
                        valid = False
                        break
            if not valid: break
        check(f"C# delimiters balanced: {path.name}", valid and not stack)
except ImportError:
    check("Pygments available for C# lexical checks", False)

# Verify every listed Stage 3.24.1 payload against exact later-stage overrides.
OVERRIDE_MANIFEST = ROOT / "STAGE-3.25-MANIFEST.txt"
overrides: dict[str, tuple[int, str]] = {}
override_ok = OVERRIDE_MANIFEST.is_file()
if override_ok:
    try:
        for line in OVERRIDE_MANIFEST.read_text(encoding="utf-8-sig").splitlines():
            fields = line.split("\t")
            if len(fields) == 3 and fields[1].endswith(" bytes") and fields[0] != OVERRIDE_MANIFEST.name:
                overrides[fields[0]] = (int(fields[1][:-6]), fields[2])
    except (OSError, ValueError):
        override_ok = False
check("Stage 3.25 override manifest is available for superseded Stage 3.24.1 files", override_ok)
manifest_ok = MANIFEST.is_file() and override_ok
self_ok = False
payload_count = 0
seen: set[str] = set()
if manifest_ok:
    for line in MANIFEST.read_text(encoding="utf-8-sig").splitlines():
        fields = line.split("\t")
        if len(fields) != 3 or not fields[1].endswith(" bytes"): continue
        relative, size_text, hash_field = fields
        safe = PurePosixPath(relative)
        if relative in seen or safe.is_absolute() or ".." in safe.parts or "\\" in relative:
            manifest_ok = False
            continue
        seen.add(relative)
        try:
            expected_size = int(size_text[:-6])
            hash_field = overrides.get(relative, (expected_size, hash_field))[1]
            expected_size = overrides.get(relative, (expected_size, hash_field))[0]
            target = ROOT / relative
            if relative == MANIFEST.name:
                self_ok = target.stat().st_size == expected_size and hash_field == "SHA-256 omitted (self-reference)"
                continue
            match = re.fullmatch(r"SHA-256 ([0-9a-f]{64})", hash_field)
            payload = target.read_bytes()
            manifest_ok = manifest_ok and match is not None and len(payload) == expected_size
            manifest_ok = manifest_ok and match is not None and hashlib.sha256(payload).hexdigest() == match.group(1)
            payload_count += 1
        except (OSError, ValueError):
            manifest_ok = False
check("Stage 3.24.1 manifest payload sizes and SHA-256 values are valid", manifest_ok and payload_count == 19)
check("Stage 3.24.1 manifest self-size is exact", self_ok)

failed = 0
for label, passed in checks:
    print(("PASS | " if passed else "FAIL | ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed}/{len(checks)} PASS")
sys.exit(1 if failed else 0)
