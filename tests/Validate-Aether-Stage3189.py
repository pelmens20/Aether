#!/usr/bin/env python3
"""Focused Stage 3.18.9 validation: async EOF-probe cancellation and CI wiring."""
from pathlib import Path
import hashlib
import subprocess
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "src/Aether/Launcher/AdditionalStoreHandleGuard.cs"
PORTABLE = ROOT / "tests/Aether.HandleGuard.Tests/AdditionalStoreHandleGuardPortableTests.cs"
HARNESS = ROOT / "tests/Aether.HandleGuard.Tests/Program.cs"
PROJECT = ROOT / "tests/Aether.HandleGuard.Tests/Aether.HandleGuard.Tests.csproj"
DOC = ROOT / "docs/34_STAGE3_18_9_ASYNC_EA_BOUNDARY_CI_RU.md"
WORKFLOW = ROOT / ".github/workflows/additional-store-handle-guard.yml"
MANIFEST = ROOT / "STAGE-3.18.9-MANIFEST.txt"
checks: list[tuple[str, bool]] = []


def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))


for required in (SOURCE, PORTABLE, HARNESS, PROJECT, DOC, WORKFLOW, MANIFEST):
    check(f"Required file exists: {required.relative_to(ROOT)}", required.is_file())

source = SOURCE.read_text(encoding="utf-8-sig")
portable = PORTABLE.read_text(encoding="utf-8-sig")
harness = HARNESS.read_text(encoding="utf-8-sig")
project = PROJECT.read_text(encoding="utf-8-sig")
doc = DOC.read_text(encoding="utf-8-sig")
workflow = WORKFLOW.read_text(encoding="utf-8-sig")

check("Boundary cancellation fixture uses exactly the 4 MiB limit",
      "BoundaryProbeCancellationStream(Encoding.UTF8.GetBytes(exactLimitXml))" in portable
      and "_payload.Length != AdditionalStoreHandleGuard.MaxEaInstallerDataBytes" in portable)
check("Boundary fixture signals only after all payload bytes are consumed",
      "if (_position < _payload.Length)" in portable
      and "_boundaryProbeStarted.TrySetResult(true)" in portable
      and portable.index("_boundaryProbeStarted.TrySetResult(true)") > portable.index("if (_position < _payload.Length)"))
check("Boundary cancellation is awaited with a finite timeout",
      "BoundaryProbeStarted.WaitAsync(TimeSpan.FromSeconds(10))" in portable)
check("Cancellation is passed through the probe read to the source",
      "EnsureNoExtraByteAsync(cancellationToken)" in source
      and "_inner.ReadAsync(probe.AsMemory(), cancellationToken)" in source)
check("Boundary cancellation is observed as OperationCanceledException",
      "catch (OperationCanceledException)" in portable
      and "forwards cancellation during the one-byte EOF probe" in portable)
check("Portable boundary test verifies caller ownership",
      "cancellationObserved && boundarySource.CanRead" in portable)
check("Async Windows handle reader is exercised end-to-end",
      "TryReadEaInstallerContentIdsAsync(" in harness
      and "async reader uses the guarded install-root handle" in harness)
check("Windows test checks the actual extracted Content ID",
      "eaAsyncRead.Success && eaAsyncRead.ContentIds.Count == 1" in harness
      and "eaAsyncRead.ContentIds[0] == \"OFB-EAST-123456\"" in harness)
check("Harness still executes portable sync and async suites before platform split",
      "await AdditionalStoreHandleGuardPortableTests.RunAsync()" in harness
      and harness.index("RunAsync()") < harness.index("OperatingSystem.IsWindows()"))
check("Test project targets portable .NET 8",
      "<TargetFramework>net8.0</TargetFramework>" in project)
cumulative_static = (ROOT / "tests/Validate-Aether-Static.py").read_text(encoding="utf-8-sig")
check("Workflow runs current cumulative source validation including Stage 3.18.9",
      "python tests/Validate-Aether-Static.py" in workflow
      and '"tests/Validate-Aether-Stage3189.py"' in cumulative_static)
check("Workflow runs Ubuntu portable suite",
      "portable:" in workflow and "runs-on: ubuntu-latest" in workflow
      and "dotnet run --project tests/Aether.HandleGuard.Tests/Aether.HandleGuard.Tests.csproj" in workflow)
check("Workflow runs Windows native suite",
      "windows-native:" in workflow and "runs-on: windows-latest" in workflow
      and workflow.count("dotnet run --project tests/Aether.HandleGuard.Tests/Aether.HandleGuard.Tests.csproj") >= 2)
check("Workflow pins permissions to read-only repository contents",
      "permissions:\n  contents: read" in workflow)
check("Workflow supports manual dispatch",
      "workflow_dispatch:" in workflow)
check("Documentation explicitly says CI runtime result is pending",
      "до фактического запуска workflow это не является runtime PASS" in doc)
check("Documentation retains exact Stage 3.16 scanner limitation",
      "AdditionalStoreScanner.cs` Stage 3.16" in doc
      and "live provider integration" in doc)

try:
    ET.parse(PROJECT)
    check("Handle-guard project XML parses", True)
except Exception:
    check("Handle-guard project XML parses", False)

try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    pairs = {")": "(", "]": "[", "}": "{"}
    for path in (PORTABLE, HARNESS):
        stack: list[str] = []
        mismatch = False
        for token_type, value in lex(path.read_text(encoding="utf-8-sig"), CSharpLexer()):
            if token_type in Token.Punctuation:
                for char in value:
                    if char in "([{":
                        stack.append(char)
                    elif char in ")]}" :
                        if not stack or stack.pop() != pairs[char]:
                            mismatch = True
                            break
            if mismatch:
                break
        check(f"C# lexical delimiters: {path.relative_to(ROOT)}", not mismatch and not stack)
except ImportError:
    check("Pygments C# lexical validator dependency is installed", False)

# Keep the stable Stage 3.18.6 behavior gate. Stage 3.18.8's package-hash gate is
# intentionally not rerun because this stage legitimately updates shared README,
# roadmap and harness files that were hashed as immutable Stage 3.18.8 payload.
previous = ROOT / "tests/Validate-Aether-Stage3186.py"
if previous.is_file():
    result = subprocess.run([sys.executable, str(previous)], cwd=ROOT, capture_output=True, text=True)
    last_line = (result.stdout.strip().splitlines() or [""])[-1]
    check(f"Cumulative Stage 3.18.6 behavior validator: {last_line or 'no summary'}", result.returncode == 0)
else:
    check("Cumulative Stage 3.18.6 behavior validator is present", False)

manifest_text = MANIFEST.read_text(encoding="utf-8-sig") if MANIFEST.is_file() else ""

def later_payload_paths(manifest_path: Path, prefix: str = "") -> set[str]:
    paths: set[str] = set()
    if not manifest_path.is_file():
        return paths
    for payload_line in manifest_path.read_text(encoding="utf-8-sig").splitlines():
        fields = payload_line.split("\t")
        if len(fields) == 3 and (fields[1].endswith(" bytes") or fields[1].isdigit()):
            path = fields[0].replace("\\", "/").lstrip("/")
            if path.startswith("STAGE-3.18.") and path.endswith("-MANIFEST.txt"):
                continue
            paths.add((prefix + path).strip("/"))
    return paths

# A cumulative source tree legitimately replaces shared artifacts from prior stages.
later_changed = set()
later_changed |= later_payload_paths(ROOT / "src/Aether/STAGE-3.18.10-MANIFEST.txt", "src/Aether/")
later_changed |= later_payload_paths(ROOT / "src/Aether/STAGE-3.18.11-MANIFEST.txt", "src/Aether/")
later_changed |= later_payload_paths(ROOT / "STAGE-3.18.12-MANIFEST.txt")
manifest_files_ok = True
manifest_self_size_ok = False
manifest_entries = 0
superseded_entries = 0
for line in manifest_text.splitlines():
    fields = line.split("\t")
    if len(fields) != 3 or not fields[1].endswith(" bytes"):
        continue
    rel = fields[0]
    try:
        expected_size = int(fields[1][:-6])
        target = ROOT / rel
        if rel == "STAGE-3.18.9-MANIFEST.txt":
            manifest_self_size_ok = target.stat().st_size == expected_size and "SHA-256 omitted" in fields[2]
        elif rel in later_changed:
            superseded_entries += 1
        else:
            expected_hash = fields[2].replace("SHA-256 ", "", 1)
            actual = target.read_bytes()
            manifest_files_ok = manifest_files_ok and len(actual) == expected_size \
                and hashlib.sha256(actual).hexdigest() == expected_hash
            manifest_entries += 1
    except (OSError, ValueError):
        manifest_files_ok = False
# Current cumulative stages replace four Stage 3.18.9 artifacts; all three remaining anchors are hash-checked.
check("Unmodified Stage 3.18.9 payload sizes and SHA-256 values match manifest",
      manifest_files_ok and manifest_entries >= 3)
check("Later cumulative manifests account for superseded Stage 3.18.9 payload files", superseded_entries >= 1)
check("Stage 3.18.9 manifest self-size matches its final file", manifest_self_size_ok)

failed = 0
for label, passed in checks:
    print(("[PASS] " if passed else "[FAIL] ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
