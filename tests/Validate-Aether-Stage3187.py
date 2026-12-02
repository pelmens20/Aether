#!/usr/bin/env python3
"""Focused Stage 3.18.7 validation plus cumulative handle-guard checks."""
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
DOC = ROOT / "docs/32_STAGE3_18_7_EA_XML_BYTE_LIMIT_RU.md"
MANIFEST = ROOT / "STAGE-3.18.7-MANIFEST.txt"
checks: list[tuple[str, bool]] = []

def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

for required in (SOURCE, PORTABLE, HARNESS, PROJECT, DOC, MANIFEST):
    check(f"Required file exists: {required.relative_to(ROOT)}", required.is_file())

source = SOURCE.read_text(encoding="utf-8-sig")
portable = PORTABLE.read_text(encoding="utf-8-sig")
project = PROJECT.read_text(encoding="utf-8-sig")
doc = DOC.read_text(encoding="utf-8-sig")

check("EA XML parser wraps every input in the byte-bounded stream", "new ByteBoundedReadStream(xmlStream, MaxEaInstallerDataBytes)" in source)
check("Byte limiter enforces cap for sync array, span and single-byte reads", all(token in source for token in ("override int Read(byte[] buffer", "override int Read(Span<byte> buffer)", "override int ReadByte()")))
check("Exact-limit input probes one extra byte and fails closed", "EnsureNoExtraByte()" in source and "throw new ByteLimitExceededException()" in source)
check("Parser drains through the bounded wrapper before publishing results", "boundedInput.EnsureFullyWithinLimit(cancellationToken)" in source and source.index("boundedInput.EnsureFullyWithinLimit(cancellationToken)") < source.index("contentIds = found;"))
check("Byte-limit overflow has a distinct safe failure result", "catch (ByteLimitExceededException)" in source and "exceeds the maximum byte limit" in source)
check("Non-seekable streams receive a physical byte cap", "MaxCharactersInDocument = MaxEaInstallerDataBytes" in source and "ByteBoundedReadStream" in source)
check("Complete XML node/depth accounting includes Content ID subtree reads", source.count("TryCountXmlNode(reader, ref nodeCount") >= 2)
check("Cancellation is checked while draining trailing input", "cancellationToken.ThrowIfCancellationRequested();" in source[source.index("public void EnsureFullyWithinLimit"):source.index("private void EnsureNoExtraByte")])
check("The byte-bounded wrapper does not own the caller stream", "The caller owns the source stream" in source and "CloseInput = false" in source)
check("UTF-16 non-seekable over-limit fixture is present", "Encoding.Unicode.GetPreamble()" in portable and "NonSeekableReadStream" in portable)
check("Regression demonstrates byte overflow while character count remains under cap", "overLimitUtf16Bytes.LongLength >" in portable and "overLimitUtf16Text.Length <" in portable)
check("Regression asserts no partial Content IDs escape on overflow", "ids.Count == 0" in portable and "non-seekable UTF-16 streams" in portable)
check("Regression asserts mid-stream cancellation propagation", "cancelAfterFirstRead: cancelAfterRead.Cancel" in portable and "during non-seekable input consumption" in portable)
check("Regression covers a valid non-seekable stream and ownership", "valid non-seekable input" in portable and "caller-owned non-seekable input open" in portable)
check("Portable test helper explicitly disables seeking", "CanSeek => false" in portable and "Length => throw new NotSupportedException()" in portable)
check("The helper still has no third-party package dependency", "PackageReference" not in project and "<TargetFramework>net8.0</TargetFramework>" in project)
check("Documentation describes byte-vs-character distinction and UTF-16 regression", "байтов" in doc.lower() and "UTF-16" in doc and "символ" in doc.lower())
check("Documentation does not claim Windows build or live adapter integration", "не выполнены" in doc.lower() and "не заявляет" in doc.lower() and "AdditionalStoreScanner.cs" in doc)
manifest_text = MANIFEST.read_text(encoding="utf-8-sig")
check("Stage 3.18.7 manifest records the exact Stage 3.18.6 base commit", "Base: Stage 3.18.6 (commit 58418eb)" in manifest_text)
check("Stage 3.18.7 manifest covers source, tests, docs and release notes", all(token in manifest_text for token in ("AdditionalStoreHandleGuard.cs", "AdditionalStoreHandleGuardPortableTests.cs", "Validate-Aether-Stage3187.py", "32_STAGE3_18_7_EA_XML_BYTE_LIMIT_RU.md")))
def payload_paths(manifest_path: Path, prefix: str = "") -> set[str]:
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

# Historical stage hashes are immutable release evidence. Files intentionally changed by
# later cumulative stages are not expected to keep their old SHA-256 in this source tree.
later_changed = set()
later_changed |= payload_paths(ROOT / "STAGE-3.18.8-MANIFEST.txt")
later_changed |= payload_paths(ROOT / "STAGE-3.18.9-MANIFEST.txt")
later_changed |= payload_paths(ROOT / "src/Aether/STAGE-3.18.10-MANIFEST.txt", "src/Aether/")
later_changed |= payload_paths(ROOT / "src/Aether/STAGE-3.18.11-MANIFEST.txt", "src/Aether/")
later_changed |= payload_paths(ROOT / "STAGE-3.18.12-MANIFEST.txt")
manifest_files_ok = True
manifest_self_size_ok = False
checked_entries = 0
superseded_entries = 0
for line in manifest_text.splitlines():
    fields = line.split("\t")
    if len(fields) != 3 or not fields[1].endswith(" bytes"):
        continue
    rel = fields[0].replace("\\", "/")
    target = ROOT / rel
    try:
        expected_size = int(fields[1][:-6])
        if rel == "STAGE-3.18.7-MANIFEST.txt":
            manifest_self_size_ok = target.stat().st_size == expected_size and "SHA-256 omitted" in fields[2]
            continue
        if rel in later_changed:
            superseded_entries += 1
            continue
        expected_hash = fields[2].replace("SHA-256 ", "", 1)
        actual = target.read_bytes()
        checked_entries += 1
        manifest_files_ok = manifest_files_ok and len(actual) == expected_size and hashlib.sha256(actual).hexdigest() == expected_hash
    except (OSError, ValueError):
        manifest_files_ok = False
# Stage 3.18.12 supersedes most Stage 3.18.7 payloads; verify all remaining immutable anchors (two remain).
check("Unmodified Stage 3.18.7 payload files match their historical SHA-256 values", manifest_files_ok and checked_entries >= 2)
check("Later cumulative manifests account for superseded Stage 3.18.7 payload files", superseded_entries >= 1)
check("Stage 3.18.7 manifest self-size matches its final file", manifest_self_size_ok)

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

# Re-run every cumulative focused validator from the filesystem package.
validator_names = [
    "Validate-Aether-Stage318.py",
    "Validate-Aether-Stage3182.py",
    "Validate-Aether-Stage3183.py",
    "Validate-Aether-Stage3184.py",
    "Validate-Aether-Stage3185.py",
    "Validate-Aether-Stage3186.py",
]
for validator_name in validator_names:
    path = ROOT / "tests" / validator_name
    result = subprocess.run([sys.executable, str(path)], cwd=ROOT, capture_output=True, text=True)
    last_line = (result.stdout.strip().splitlines() or [""])[-1]
    check(f"Cumulative validator {validator_name}: {last_line or 'no summary'}", result.returncode == 0)

failed = 0
for label, passed in checks:
    print(("[PASS] " if passed else "[FAIL] ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
