#!/usr/bin/env python3
"""Focused Stage 3.18.8 validation for bounded asynchronous EA XML input."""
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
DOC = ROOT / "docs/33_STAGE3_18_8_ASYNC_EA_XML_IO_RU.md"
MANIFEST = ROOT / "STAGE-3.18.8-MANIFEST.txt"
checks: list[tuple[str, bool]] = []


def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))


for required in (SOURCE, PORTABLE, HARNESS, PROJECT, DOC, MANIFEST):
    check(f"Required file exists: {required.relative_to(ROOT)}", required.is_file())

source = SOURCE.read_text(encoding="utf-8-sig")
portable = PORTABLE.read_text(encoding="utf-8-sig")
harness = HARNESS.read_text(encoding="utf-8-sig")
project = PROJECT.read_text(encoding="utf-8-sig")
doc = DOC.read_text(encoding="utf-8-sig")

check("Guarded EA handle reader exposes async parsing without path-based reopening",
      "TryReadEaInstallerContentIdsAsync" in source
      and "TryOpenReadFileWithinDirectory(" in source[source.index("TryReadEaInstallerContentIdsAsync"):source.index("Parses an EA installer XML stream")]
      and "TryParseEaInstallerDataAsync(stream, cancellationToken)" in source)
check("Async parser is public and returns success, IDs and failure reason",
      "TryParseEaInstallerDataAsync(Stream xmlStream, CancellationToken cancellationToken)" in source
      and "Task<(bool Success, IReadOnlyList<string> ContentIds, string? FailureReason)>" in source)
check("Async parser buffers only through the byte-bounded wrapper",
      "new ByteBoundedReadStream(xmlStream, MaxEaInstallerDataBytes)" in source
      and "await boundedInput.CopyToAsync(bufferedInput, CopyBufferSize, cancellationToken)" in source)
check("Sync XML policy is reused instead of duplicated",
      "TryParseEaInstallerData(\n                    bufferedInput, cancellationToken" in source)
check("Byte limiter explicitly implements both async read overloads",
      "override Task<int> ReadAsync(" in source and "override ValueTask<int> ReadAsync(" in source)
check("Async source reads receive the caller cancellation token",
      "_inner.ReadAsync(buffer[..allowed], cancellationToken)" in source)
check("Async boundary probe receives cancellation and checks one extra byte",
      "EnsureNoExtraByteAsync(cancellationToken)" in source
      and "_inner.ReadAsync(probe.AsMemory(), cancellationToken)" in source
      and "throw new ByteLimitExceededException()" in source)
check("Boundary state is committed only after confirmed EOF",
      "var extra = _inner.ReadByte();" in source and "var read = await _inner.ReadAsync(probe.AsMemory(), cancellationToken)" in source
      and source.count("_endChecked = true;") == 2)
check("Invalid read counts fail closed for sync and async source reads",
      "invalid read count" in source and "invalid asynchronous read count" in source)
check("Async parser returns no partial identifiers on byte overflow or source failure",
      "Array.Empty<string>(), \"The EA installer XML exceeds the maximum byte limit.\"" in source
      and "Array.Empty<string>(),\n                \"The EA installer XML could not be read asynchronously" in source)
check("Async parser propagates cancellation instead of translating it to parse failure",
      "catch (OperationCanceledException)\n        {\n            throw;\n        }\n        catch (ByteLimitExceededException)" in source)
check("Portable async tests cover short reads and caller ownership",
      "non-seekable sources that return short reads" in portable
      and "preserves caller ownership of non-seekable input" in portable)
check("Portable async tests cover exact byte cap and one-byte overflow",
      "exactly at the physical byte cap" in portable
      and "first byte beyond the limit" in portable)
check("Portable async tests cover active-read cancellation",
      "forwards cancellation to an in-progress source read" in portable
      and "ReadStarted.WaitAsync" in portable)
check("Portable async tests cover cancellation before guarded EA file open",
      "TryReadEaInstallerContentIdsAsync" in portable
      and "before attempting a guarded file open" in portable)
check("Portable async tests cover source failure and partial-result suppression",
      "source fails mid-stream" in portable and "OFB-PARTIAL-123" in portable)
check("Console harness executes async portable tests",
      "await AdditionalStoreHandleGuardPortableTests.RunAsync()" in harness)
check("Test project still compiles the production helper source",
      "AdditionalStoreHandleGuard.cs" in project and "<TargetFramework>net8.0</TargetFramework>" in project)
check("Documentation states bounded staging and synchronous XML policy reuse",
      "4 MiB" in doc and "синхронный parser" in doc and "не заявляется" in doc)

try:
    ET.parse(PROJECT)
    check("Handle-guard test project XML parses", True)
except Exception:
    check("Handle-guard test project XML parses", False)

try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    pairs = {")": "(", "]": "[", "}": "{"}
    for path in (SOURCE, PORTABLE, HARNESS):
        stack: list[str] = []
        mismatch = False
        for token_type, value in lex(path.read_text(encoding="utf-8-sig"), CSharpLexer()):
            if token_type in Token.Punctuation:
                for char in value:
                    if char in "([{":
                        stack.append(char)
                    elif char in ")]}":
                        if not stack or stack.pop() != pairs[char]:
                            mismatch = True
                            break
            if mismatch:
                break
        check(f"C# lexical delimiters: {path.relative_to(ROOT)}", not mismatch and not stack)
except ImportError:
    check("Pygments C# lexical validator dependency is installed", False)

# Keep the Stage 3.18.6 regression gate in the cumulative route.
previous = ROOT / "tests/Validate-Aether-Stage3186.py"
if previous.is_file():
    result = subprocess.run([sys.executable, str(previous)], cwd=ROOT, capture_output=True, text=True)
    last_line = (result.stdout.strip().splitlines() or [""])[-1]
    check(f"Cumulative Stage 3.18.6 validator: {last_line or 'no summary'}", result.returncode == 0)
else:
    check("Cumulative Stage 3.18.6 validator is present", False)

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

# Hashes in a historical stage manifest describe that release snapshot. A cumulative
# checkout is expected to contain newer versions of files listed by later stage manifests.
later_changed = set()
later_changed |= later_payload_paths(ROOT / "STAGE-3.18.9-MANIFEST.txt")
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
    rel = fields[0].replace("\\", "/")
    try:
        expected_size = int(fields[1][:-6])
        target = ROOT / rel
        if rel == "STAGE-3.18.8-MANIFEST.txt":
            manifest_self_size_ok = target.stat().st_size == expected_size and "SHA-256 omitted" in fields[2]
            continue
        if rel in later_changed:
            superseded_entries += 1
            continue
        expected_hash = fields[2].replace("SHA-256 ", "", 1)
        actual = target.read_bytes()
        manifest_files_ok = manifest_files_ok and len(actual) == expected_size \
            and hashlib.sha256(actual).hexdigest() == expected_hash
        manifest_entries += 1
    except (OSError, ValueError):
        manifest_files_ok = False
# Stage 3.18.12 supersedes most shared payloads; both remaining immutable anchors are still hash-checked.
check("Unmodified Stage 3.18.8 payload sizes and SHA-256 values match manifest", manifest_files_ok and manifest_entries >= 2)
check("Later cumulative manifests account for superseded Stage 3.18.8 payload files", superseded_entries >= 1)
check("Stage 3.18.8 manifest self-size matches its final file", manifest_self_size_ok)

failed = 0
for label, passed in checks:
    print(("[PASS] " if passed else "[FAIL] ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
