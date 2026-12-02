#!/usr/bin/env python3
"""Focused source-contract checks for Stage 3.24 telemetry capture and WPF XAML compatibility."""
from pathlib import Path, PurePosixPath
import hashlib
import re
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / "src/Aether/App.xaml"
SHELL_XAML = ROOT / "src/Aether/Desktop/ShellWindow.xaml"
SHELL_CS = ROOT / "src/Aether/Desktop/ShellWindow.xaml.cs"
SERVICE = ROOT / "src/Aether/Services/GamePerformanceReportService.cs"
DOC = ROOT / "docs/61_STAGE3_24_PERFORMANCE_REPORTS_RU.md"
USER_GUIDE = ROOT / "docs/51_USER_GUIDE_RU.md"
DEVELOPER_GUIDE = ROOT / "docs/52_DEVELOPER_GUIDE_RU.md"
INDEX = ROOT / "docs/00_README.md"
WORKFLOW = ROOT / ".github/workflows/plugin-worker-environment.yml"
STATIC = ROOT / "tests/Validate-Aether-Static.py"
DOC_VALIDATOR = ROOT / "tests/Validate-Aether-Documentation.py"
STAGE322_VALIDATOR = ROOT / "tests/Validate-Aether-Stage322.py"
STAGE323_VALIDATOR = ROOT / "tests/Validate-Aether-Stage323.py"
MANIFEST = ROOT / "STAGE-3.24-MANIFEST.txt"

checks: list[tuple[str, bool]] = []

def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

read = lambda path: path.read_text(encoding="utf-8-sig") if path.is_file() else ""
app = read(APP)
shell_xaml = read(SHELL_XAML)
shell_cs = read(SHELL_CS)
service = read(SERVICE)
doc = read(DOC)
user = read(USER_GUIDE)
developer = read(DEVELOPER_GUIDE)
index = read(INDEX)
workflow = read(WORKFLOW)
static = read(STATIC)
doc_validator = read(DOC_VALIDATOR)
stage322_validator = read(STAGE322_VALIDATOR)
stage323_validator = read(STAGE323_VALIDATOR)

# WPF markup compilation supports the XAML 2006 vocabulary; use CLR-mapped primitives.
check("App.xaml maps System CLR namespace to mscorlib for compiled WPF resources", 'xmlns:sys="clr-namespace:System;assembly=mscorlib"' in app)
check("Theme header dimensions use exactly two sys:Double resources", app.count("<sys:Double") == 2 and "ThemeHeaderAccentWidth" in app and "ThemeHeaderAccentHeight" in app)
check("App.xaml contains no unsupported x:Double XAML 2009 elements", "<x:Double" not in app and "</x:Double>" not in app)

# Recording is session-bound and uses the existing system snapshot fields only.
for label, token in (
    ("A pre-game baseline phase is recorded when available", 'CreateSample("before-game"'),
    ("First in-game sample starts the session capture", 'CreateSample("in-game"'),
    ("Subsequent snapshots append only while recording", "if (_activeSamples is null) return;"),
    ("Capture is bounded to 1800 samples per session", "MaxSamplesPerSession = 1800"),
    ("Only five completed reports are retained", "MaxCompletedSessions = 5"),
    ("Oldest in-game points are removed while retaining the baseline", "_activeSamples.RemoveAt(removeIndex)"),
    ("Truncated report is explicitly marked", "WasTruncated"),
    ("CPU and RAM metrics are included", "CpuPercent" in service and "RamUsedMb" in service and "RamTotalMb" in service),
    ("GPU 3D and dedicated VRAM remain optional metrics", "Gpu3dPercent" in service and "GpuDedicatedMb" in service),
    ("Invalid and non-finite metrics are filtered", "double.IsFinite(value.Value)" in service and "Math.Clamp" in service),
    ("CSV uses invariant numeric formatting", "CultureInfo.InvariantCulture" in service),
    ("CSV records timestamps and elapsed session seconds", "sample_timestamp_utc" in service and "elapsed_seconds" in service and 'ToString("O"' in service),
    ("CSV omits process identifiers, game names and executable paths", all(token not in service for token in ("ProcessId", "ExecutablePath", "GameTitle", "ProcessName"))),
    ("CSV export is written to a temp file and moved atomically", "FileOptions.WriteThrough" in service and "stream.Flush(flushToDisk: true)" in service and "File.Move(temporaryPath, fullPath, overwrite: true)" in service),
    ("Failed export cleans up the temporary file", "if (File.Exists(temporaryPath)) File.Delete(temporaryPath)" in service),
):
    check(label, token)

# The WPF shell connects report lifecycle to confirmed GameSessionTracker transitions.
check("Shell has one report service owned by the window", "GamePerformanceReportService _performanceReports" in shell_cs)
check("Shell begins capture only after a tracked game session becomes active", "if (gameActive && !_monitoringGameSession)" in shell_cs and "_performanceReports.BeginSession" in shell_cs)
check("Shell immediately displays recording status when a confirmed game session starts", "_monitoringGameSession = true;\n                UpdatePerformanceReportControls();" in shell_cs)
check("Shell records periodic snapshots while game session remains active", "else if (gameActive)" in shell_cs and "_performanceReports.Record(s, sampleUtc)" in shell_cs)
check("Shell completes report when last game session ends", "_performanceReports.EndSession(sampleUtc)" in shell_cs)
check("Shell finalizes any active in-memory session on shutdown", "if (_monitoringGameSession) _performanceReports.EndSession()" in shell_cs)
check("User can manually export reports from the monitoring panel", 'x:Name="ExportPerformanceReportButton"' in shell_xaml and 'Click="ExportPerformanceReport_Click"' in shell_xaml and "ExportCompletedReports(dialog.FileName)" in shell_cs)
check("Export control shows count and availability", "CompletedSessionCount" in shell_cs and 'ExportPerformanceReportControl.Content' in shell_cs and "записывается новая сессия" in shell_cs)
check("Safe Mode keeps report export disabled", "ExportPerformanceReportControl.IsEnabled = false" in shell_cs and "Экспорт замеров отключён в безопасном режиме" in shell_cs)

# Docs and CI.
check("Stage guide documents memory-only retention and user-selected export", all(token in doc for token in ("только в памяти", "CSV", "не сохраняет", "1800", "5 последних")))
check("Stage guide explicitly distinguishes resource telemetry from FPS", "не измерение FPS" in doc and "1% lows" in doc)
check("User guide links the manual export action", "Экспорт замеров" in user and "CSV" in user and "61_STAGE3_24_PERFORMANCE_REPORTS_RU.md" in user)
check("Developer guide documents report service lifecycle", "GamePerformanceReportService" in developer and "1800" in developer)
check("Documentation index links Stage 3.24 guide", "61_STAGE3_24_PERFORMANCE_REPORTS_RU.md" in index)
check("Documentation validator includes Stage 3.24 guide and privacy checks", "61_STAGE3_24_PERFORMANCE_REPORTS_RU.md" in doc_validator and "performance report guide" in doc_validator.lower())
check("Cumulative static gate runs the Stage 3.24 validator", '"tests/Validate-Aether-Stage324.py"' in static)
check("Stage 3.22 and 3.23 historical validators consume Stage 3.25 overrides", "STAGE-3.25-MANIFEST.txt" in stage322_validator and "STAGE-3.25-MANIFEST.txt" in stage323_validator)
check("Stage 3.18.12/13/14/18 validators accept Stage 3.25 override chain", all("STAGE-3.25-MANIFEST.txt" in read for read in (
    (ROOT / "tests/Validate-Aether-Stage31812.py").read_text(encoding="utf-8-sig"),
    (ROOT / "tests/Validate-Aether-Stage31813.py").read_text(encoding="utf-8-sig"),
    (ROOT / "tests/Validate-Aether-Stage31814.py").read_text(encoding="utf-8-sig"),
    (ROOT / "tests/Validate-Aether-Stage31818.py").read_text(encoding="utf-8-sig"),
)))
check("Stage 3.20/3.21/3.21.1/3.21.2 validators resolve Stage 3.24.1 overrides", all("STAGE-3.24.1-MANIFEST.txt" in (ROOT / path).read_text(encoding="utf-8-sig") for path in (
    "tests/Validate-Aether-Stage320.py", "tests/Validate-Aether-Stage321.py",
    "tests/Validate-Aether-Stage3211.py", "tests/Validate-Aether-Stage3212.py"
)))
check("Windows CI watches Stage 3.24 files and runs its focused validator", all(token in workflow for token in ("STAGE-3.24-MANIFEST.txt", "GamePerformanceReportService.cs", "Validate-Aether-Stage324.py", "Run Stage 3.24 performance report validator")))

# XML and lexical structure checks.
for label, path in (("App.xaml parses", APP), ("ShellWindow.xaml parses", SHELL_XAML)):
    try:
        ET.parse(path)
        check(label, True)
    except ET.ParseError:
        check(label, False)

try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    pairs = {")": "(", "]": "[", "}": "{"}
    for path in (SERVICE, SHELL_CS):
        stack: list[str] = []
        valid = True
        for token_type, value in lex(read(path), CSharpLexer()):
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
        check(f"C# lexical delimiters balanced: {path.name}", valid and not stack)
except ImportError:
    check("Pygments is installed for C# lexical checks", False)

# Stage 3.24 manifest payload/hash verification. Later incremental stages may
# replace a Stage 3.24 payload file; only an explicit size/hash override is accepted.
OVERRIDE_MANIFESTS = (ROOT / "STAGE-3.24.1-MANIFEST.txt", ROOT / "STAGE-3.25-MANIFEST.txt")
overrides: dict[str, tuple[int, str]] = {}
override_manifest_ok = all(path.is_file() for path in OVERRIDE_MANIFESTS)
if override_manifest_ok:
    try:
        for override_path in OVERRIDE_MANIFESTS:
            for line in override_path.read_text(encoding="utf-8-sig").splitlines():
                fields = line.split("\t")
                if len(fields) == 3 and fields[1].endswith(" bytes") and fields[0] != override_path.name:
                    overrides[fields[0]] = (int(fields[1][:-6]), fields[2])
    except (OSError, ValueError):
        override_manifest_ok = False
manifest_ok = MANIFEST.is_file()
self_size_ok = False
payload_count = 0
seen: set[str] = set()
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
        safe = PurePosixPath(relative)
        if relative in seen or safe.is_absolute() or ".." in safe.parts or "\\" in relative:
            manifest_ok = False
            continue
        seen.add(relative)
        try:
            expected_size = int(size_field[:-6])
            override = overrides.get(relative)
            if override is not None:
                expected_size, hash_field = override
            target = ROOT / relative
            if relative == MANIFEST.name:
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
required_payloads = {
    '.github/workflows/plugin-worker-environment.yml',
    'README.md',
    'docs/00_README.md',
    'docs/02_ARCHITECTURE.md',
    'docs/06_ROADMAP.md',
    'docs/51_USER_GUIDE_RU.md',
    'docs/52_DEVELOPER_GUIDE_RU.md',
    'docs/53_PERFORMANCE_BOOST_RU.md',
    'docs/61_STAGE3_24_PERFORMANCE_REPORTS_RU.md',
    'src/Aether/App.xaml',
    'src/Aether/Desktop/ShellWindow.xaml',
    'src/Aether/Desktop/ShellWindow.xaml.cs',
    'src/Aether/Services/GamePerformanceReportService.cs',
    'tests/Aether.PerformanceReports.Tests/Aether.PerformanceReports.Tests.csproj',
    'tests/Aether.PerformanceReports.Tests/PerformanceServiceSnapshotStub.cs',
    'tests/Aether.PerformanceReports.Tests/Program.cs',
    'tests/Validate-Aether-Documentation.py',
    'tests/Validate-Aether-Stage31812.py',
    'tests/Validate-Aether-Stage31813.py',
    'tests/Validate-Aether-Stage31814.py',
    'tests/Validate-Aether-Stage31818.py',
    'tests/Validate-Aether-Stage320.py',
    'tests/Validate-Aether-Stage321.py',
    'tests/Validate-Aether-Stage3211.py',
    'tests/Validate-Aether-Stage3212.py',
    'tests/Validate-Aether-Stage322.py',
    'tests/Validate-Aether-Stage323.py',
    'tests/Validate-Aether-Stage324.py',
    'tests/Validate-Aether-Static.py',
}
check("Stage 3.24 manifest covers every changed/new project file", required_payloads.issubset(entries))
check("Stage 3.24.1 and Stage 3.25 override manifests are available for superseded payloads", override_manifest_ok)
check("Stage 3.24 manifest contains unique safe paths and exact SHA-256 values", manifest_ok and payload_count == len(required_payloads))
check("Stage 3.24 manifest records exact self-size", self_size_ok)

failures = 0
for label, passed in checks:
    print(("PASS | " if passed else "FAIL | ") + label)
    failures += not passed
print(f"RESULT: {len(checks) - failures}/{len(checks)} PASS")
sys.exit(1 if failures else 0)
