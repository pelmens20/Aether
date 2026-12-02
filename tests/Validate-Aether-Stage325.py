#!/usr/bin/env python3
"""Stage 3.25 checks for baseline-relative resource deltas in performance CSV."""
from pathlib import Path, PurePosixPath
import hashlib
import re
import sys

ROOT = Path(__file__).resolve().parents[1]
SERVICE = ROOT / "src/Aether/Services/GamePerformanceReportService.cs"
TESTS = ROOT / "tests/Aether.PerformanceReports.Tests/Program.cs"
DOC = ROOT / "docs/63_STAGE3_25_BASELINE_DELTAS_RU.md"
REPORT_DOC = ROOT / "docs/61_STAGE3_24_PERFORMANCE_REPORTS_RU.md"
USER_DOC = ROOT / "docs/51_USER_GUIDE_RU.md"
DEV_DOC = ROOT / "docs/52_DEVELOPER_GUIDE_RU.md"
INDEX = ROOT / "docs/00_README.md"
README = ROOT / "README.md"
STATIC = ROOT / "tests/Validate-Aether-Static.py"
DOC_VALIDATOR = ROOT / "tests/Validate-Aether-Documentation.py"
WORKFLOW = ROOT / ".github/workflows/plugin-worker-environment.yml"
STAGE324 = ROOT / "tests/Validate-Aether-Stage324.py"
STAGE3241 = ROOT / "tests/Validate-Aether-Stage3241.py"
MANIFEST = ROOT / "STAGE-3.25-MANIFEST.txt"
LATER_MANIFESTS = (ROOT / "STAGE-3.27-MANIFEST.txt", ROOT / "STAGE-3.28-MANIFEST.txt")


def read(path: Path) -> str:
    return path.read_text(encoding="utf-8-sig") if path.is_file() else ""

service, tests = read(SERVICE), read(TESTS)
doc, report_doc = read(DOC), read(REPORT_DOC)
user_doc, dev_doc = read(USER_DOC), read(DEV_DOC)
index, readme = read(INDEX), read(README)
static, doc_validator, workflow = read(STATIC), read(DOC_VALIDATOR), read(WORKFLOW)
stage324, stage3241 = read(STAGE324), read(STAGE3241)

checks: list[tuple[str, bool]] = []

def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

# CSV schema and delta semantics.
delta_fields = (
    "cpu_delta_pp",
    "ram_used_delta_mb",
    "gpu_3d_delta_pp",
    "vram_dedicated_delta_mb",
)
check("CSV schema includes all four baseline-relative delta columns", all(field in service for field in delta_fields))
check("Each report selects its own pre-game baseline sample", 'FirstOrDefault(sample => sample.Phase == "before-game")' in service)
check("CPU and RAM deltas are calculated from the baseline sample", "FormatDelta(sample.CpuPercent, baseline?.CpuPercent)" in service and "FormatDelta(sample.RamUsedMb, baseline?.RamUsedMb)" in service)
check("GPU and VRAM deltas preserve nullable metric semantics", "FormatDelta(sample.Gpu3dPercent, baseline?.Gpu3dPercent)" in service and "FormatDelta(sample.GpuDedicatedMb, baseline?.GpuDedicatedMb)" in service)
check("Missing or non-finite operands produce an empty delta", "!current.HasValue || !baseline.HasValue" in service and "double.IsFinite(current.Value)" in service and "double.IsFinite(baseline.Value)" in service)
check("Delta serialization uses invariant signed numeric formatting", 'delta.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)' in service)
check("Baseline and existing sample fields remain in the CSV", "phase,cpu_percent,ram_used_mb,ram_total_mb,gpu_3d_percent,vram_dedicated_mb,samples_truncated,cpu_delta_pp" in service)
check("Delta columns do not add game or process identifiers", all(token not in service for token in ("GameTitle", "ExecutablePath", "ProcessId", "ProcessName")))

# Portable test coverage.
for label, token in (
    ("Portable test checks the four delta headers", '"cpu_delta_pp"' in tests and '"vram_dedicated_delta_mb"' in tests),
    ("Portable test checks zero baseline deltas", "baseline row must report zero CPU and RAM deltas" in tests),
    ("Portable test checks positive CPU and RAM deltas", '"+53"' in tests and '"+4000"' in tests),
    ("Portable test checks negative deltas for lower resource usage", '"-30"' in tests and '"-8000"' in tests and '"-45"' in tests and '"-2048"' in tests),
    ("Portable test checks GPU and VRAM deltas", '"+48"' in tests and '"+2048"' in tests),
    ("Portable test keeps missing GPU samples blank", "Unavailable GPU/VRAM samples must keep their delta fields empty" in tests),
    ("Portable test keeps all deltas blank without a pre-game baseline", "Sessions without a pre-game baseline" in tests),
    ("Portable test reports its executed assertion count", "assertionCount++" in tests and "passed={assertionCount}; failed=0" in tests),
):
    check(label, bool(token))

# Product and engineering documentation.
check("Stage guide documents all four delta fields and signs", all(field in doc for field in delta_fields) and "положительные значения" in doc and "отрицательные" in doc)
check("Stage guide explicitly rejects inference of FPS improvement from resource deltas", "не добавляют измерение FPS" in doc and "Нельзя делать вывод о приросте FPS" in doc)
check("Previous report guide links the Stage 3.25 delta guide", "63_STAGE3_25_BASELINE_DELTAS_RU.md" in report_doc)
check("User and developer guides link Stage 3.25", "63_STAGE3_25_BASELINE_DELTAS_RU.md" in user_doc and "63_STAGE3_25_BASELINE_DELTAS_RU.md" in dev_doc)
check("Documentation index and README identify Stage 3.25", "Stage 3.25" in index and "Stage 3.25" in readme)
check("Stage 3.28 manifest is recognized as the latest payload override", "STAGE-3.28-MANIFEST.txt" in read(ROOT / "tests/Validate-Aether-Stage325.py"))
check("Documentation validator includes the Stage 3.25 guide", "63_STAGE3_25_BASELINE_DELTAS_RU.md" in doc_validator)

# Cumulative and historical manifest chain.
check("Cumulative static gate runs the Stage 3.25 validator", '"tests/Validate-Aether-Stage325.py"' in static)
check("Stage 3.24 validator resolves Stage 3.25 overrides", "STAGE-3.25-MANIFEST.txt" in stage324)
check("Stage 3.24.1 validator resolves Stage 3.25 overrides", "STAGE-3.25-MANIFEST.txt" in stage3241)
check("Historical validators through Stage 3.24.1 recognize Stage 3.25", all(
    "STAGE-3.25-MANIFEST.txt" in read(ROOT / f"tests/Validate-Aether-Stage{stage}.py")
    for stage in ("31812", "31813", "31814", "31818", "320", "321", "3211", "3212", "322", "323")
))
check("Windows CI watches Stage 3.25 and runs the new validator", all(token in workflow for token in (
    "STAGE-3.25-MANIFEST.txt", "GamePerformanceReportService.cs",
    "Validate-Aether-Stage325.py", "Run Stage 3.25 baseline delta validator")))

# Verify the Stage 3.25 payload, allowing explicit overrides from the latest incremental manifest.
later_overrides: dict[str, tuple[int, str]] = {}
for later_manifest in LATER_MANIFESTS:
    if not later_manifest.is_file():
        continue
    for later_line in later_manifest.read_text(encoding="utf-8-sig").splitlines():
        later_fields = later_line.split("\t")
        if len(later_fields) == 3 and later_fields[1].endswith(" bytes") and later_fields[0] != later_manifest.name:
            try:
                later_hash = re.fullmatch(r"SHA-256 ([0-9a-f]{64})", later_fields[2])
                if later_hash:
                    # Later manifests win when the same path was modified again.
                    later_overrides[later_fields[0]] = (int(later_fields[1][:-6]), later_hash.group(1))
            except ValueError:
                pass

# Verify every changed/new payload and the manifest's self-size.
manifest_ok = MANIFEST.is_file()
self_size_ok = False
payload_count = 0
seen: set[str] = set()
if manifest_ok:
    for line in MANIFEST.read_text(encoding="utf-8-sig").splitlines():
        fields = line.split("\t")
        if len(fields) != 3 or not fields[1].endswith(" bytes"):
            continue
        relative, size_text, hash_field = fields
        safe = PurePosixPath(relative)
        if relative in seen or safe.is_absolute() or ".." in safe.parts or "\\" in relative:
            manifest_ok = False
            continue
        seen.add(relative)
        try:
            expected_size = int(size_text[:-6])
            target = ROOT / relative
            if relative == MANIFEST.name:
                self_size_ok = target.stat().st_size == expected_size and hash_field == "SHA-256 omitted (self-reference)"
                continue
            match = re.fullmatch(r"SHA-256 ([0-9a-f]{64})", hash_field)
            if relative in later_overrides:
                expected_size, expected_hash = later_overrides[relative]
            else:
                expected_hash = match.group(1) if match else ""
            payload = target.read_bytes()
            manifest_ok = manifest_ok and bool(expected_hash) and len(payload) == expected_size
            manifest_ok = manifest_ok and bool(expected_hash) and hashlib.sha256(payload).hexdigest() == expected_hash
            payload_count += 1
        except (OSError, ValueError):
            manifest_ok = False
check("Stage 3.25 manifest records exact payload sizes and SHA-256 values", manifest_ok and payload_count > 0)
check("Stage 3.25 manifest records its exact self-size", self_size_ok)

# C# lexical delimiter validation for production service and portable tests.
try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    pairs = {")": "(", "]": "[", "}": "{"}
    for path, content in ((SERVICE, service), (TESTS, tests)):
        stack: list[str] = []
        valid = True
        for token_type, value in lex(content, CSharpLexer()):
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
        check(f"C# lexical delimiters are balanced: {path.name}", valid and not stack)
except ImportError:
    check("Pygments is available for C# lexical checks", False)

failed = 0
for label, passed in checks:
    print(("PASS | " if passed else "FAIL | ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed}/{len(checks)} PASS")
sys.exit(1 if failed else 0)
