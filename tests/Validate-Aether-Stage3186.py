#!/usr/bin/env python3
"""Focused source checks for Aether Stage 3.18.6 additional-store guarded I/O."""
from pathlib import Path
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "src/Aether/Launcher/AdditionalStoreHandleGuard.cs"
GUARD = ROOT / "src/Aether/Launcher/WindowsHandleFileGuard.cs"
PORTABLE_TESTS = ROOT / "tests/Aether.HandleGuard.Tests/AdditionalStoreHandleGuardPortableTests.cs"
HARNESS = ROOT / "tests/Aether.HandleGuard.Tests/Program.cs"
PROJECT = ROOT / "tests/Aether.HandleGuard.Tests/Aether.HandleGuard.Tests.csproj"
DOC = ROOT / "docs/31_STAGE3_18_6_ADDITIONAL_STORE_HANDLE_IO_RU.md"

for path in (SOURCE, GUARD, PORTABLE_TESTS, HARNESS, PROJECT, DOC):
    if not path.is_file():
        print(f"[FAIL] Missing required file: {path.relative_to(ROOT)}")
        sys.exit(1)

source = SOURCE.read_text(encoding="utf-8-sig")
guard = GUARD.read_text(encoding="utf-8-sig")
portable = PORTABLE_TESTS.read_text(encoding="utf-8-sig")
harness = HARNESS.read_text(encoding="utf-8-sig")
project = PROJECT.read_text(encoding="utf-8-sig")
doc = DOC.read_text(encoding="utf-8-sig")
checks: list[tuple[str, bool]] = []

def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

check("Battle.net database uses guarded absolute file open", "TryOpenReadFileByPath(" in source and "product.db" in source)
check("Battle.net database has an explicit 32 MiB cap", "MaxBattleNetDatabaseBytes = 32L * 1024 * 1024" in source)
check("Battle.net copy allocates only after validated native length", "GC.AllocateUninitializedArray<byte>((int)fileLength)" in source and "fileLength > maximumBytes" in source)
check("Battle.net copy is chunked and cancellable", "CopyBufferSize = 64 * 1024" in source and "cancellationToken.ThrowIfCancellationRequested();" in source)
check("Battle.net copy rejects early EOF and unexpected extra bytes", "ended before its declared length" in source and "exceeded its declared length" in source)
check("EA manifest is opened relative to its install root", "TryOpenReadFileWithinDirectory(" in source and r'@"__Installer\installerdata.xml"' in source)
check("EA manifest has a 4 MiB cap", "MaxEaInstallerDataBytes = 4L * 1024 * 1024" in source)
check("EA XML parser prohibits DTD and external resolution", "DtdProcessing = DtdProcessing.Prohibit" in source and "XmlResolver = null" in source)
check("EA XML parser bounds characters, depth and nodes", "MaxCharactersInDocument = MaxEaInstallerDataBytes" in source and "MaxXmlDepth = 32" in source and "MaxXmlNodes = 100_000" in source)
check("EA parser applies a physical byte cap independently of seek support", "new ByteBoundedReadStream(xmlStream, MaxEaInstallerDataBytes)" in source and "class ByteBoundedReadStream" in source)
check("EA parser detects bytes beyond the limit and drains after document parsing", "throw new ByteLimitExceededException()" in source and "boundedInput.EnsureFullyWithinLimit(cancellationToken)" in source)
check("EA parser bounds the complete XML node traversal, including Content ID child reads", "TryCountXmlNode(reader, ref nodeCount" in source and "TryCountXmlNode(reader, ref nodeCount, out failureReason)" in source)
check("EA parser streams Content ID text without skipping adjacent siblings", "TryReadSimpleElementText(reader" in source and "reader.NodeType == XmlNodeType.EndElement" in source)
check("EA Content ID parser rejects nested markup", "nested markup" in source and "nested markup inside Content ID elements" in portable)
check("EA Content IDs are constrained to ASCII-safe characters", "char.IsAsciiLetterOrDigit(character)" in source and "MaxContentIdLength = 100" in source)
check("EA Content ID results are capped and deduplicated", "MaxEaContentIds = 16" in source and "StringComparer.OrdinalIgnoreCase" in source and "too many distinct Content IDs" in source)
check("EA malformed XML fails closed and cancellation propagates", "catch (OperationCanceledException)" in source and "catch (Exception ex) when (ex is XmlException" in source)
check("Install directory validation delegates to handle guard", "TryValidateDirectoryByPath(" in source)
check("Executable candidate is opened relative to its root", "TryOpenFileHandleWithinDirectory(" in source and "TryOpenExecutableWithinDirectory(" in source)
check("Executable candidates require bounded MZ/PE, COFF and optional-header validation", "TryValidatePeHeader(" in source and "dosHeader[0] != (byte)'M'" in source and "peHeader[0] != (byte)'P'" in source and "peHeaderOffset > 1024 * 1024" in source and "sectionCount is 0 or > 96" in source and "characteristics & 0x0002" in source and "optionalHeaderSize > 4096" in source)
check("Executable helper rejects traversal, ADS, rooted and non-EXE names", "IsSafeExecutableRelativePath(" in source and "relativePath.Contains(':')" in source and r'normalized.Split(' in source)
check("Guarded executable lease owns and disposes native handle chain", "class GuardedExecutableLease : IDisposable" in source and "Interlocked.Exchange(ref _handleLease, null)?.Dispose()" in source)
check("Store directory enumeration delegates to guarded snapshots", "TryEnumerateDirectoryWithinDirectory(" in source)
check("Helper does not use path-based file probes or unbounded reads", all(token not in source for token in ("File.Exists(", "new FileInfo(", "File.ReadAllBytes(", "File.ReadAllText(")))
check("Portable tests cover accepted IDs, deduplication and invalid IDs", "deduplicates case-insensitively" in portable and "ignores invalid identifiers" in portable)
check("Portable tests cover DTD and malformed XML", "rejects DTDs and external entity declarations" in portable and "rejects malformed XML" in portable)
check("Portable tests cover depth, node count, byte size and identifier caps", "nesting-depth limit" in portable and "maximum XML node count" in portable and "oversized seekable streams" in portable and "distinct Content ID cap" in portable and "overlong Content IDs" in portable)
check("Portable tests cover cancellation and stream ownership", "propagates cancellation" in portable and "does not take ownership" in portable)
check("Portable tests cover non-seekable valid input and caller stream ownership", "valid non-seekable input" in portable and "caller-owned non-seekable input open" in portable)
check("Portable tests cover UTF-16 byte overflow below the character cap", "UTF-16 regression fixture exceeds the byte limit" in portable and "non-seekable UTF-16 streams" in portable)
check("Portable tests cover cancellation during non-seekable reads", "during non-seekable input consumption" in portable)
check("Portable tests cover cancellation before Battle.net/EA/registry-path/executable opens", "propagate cancellation before path construction or native opens" in portable and "propagate cancellation before native filesystem opens" in portable)
check("Windows harness tests Battle.net and EA handle reads", "Battle.net product.db is read through one size-bounded absolute handle path" in harness and "EA installerdata.xml is opened relative" in harness)
check("Windows harness tests PE32 and PE32+ image headers", "accepts a bounded PE32 image" in harness and "live handle lease" in harness)
check("Windows harness tests malformed PE fields, lease and traversal", "denies delete/rename sharing" in harness and "without MZ/PE headers" in harness and "invalid COFF section-count fields" in harness and "undersized optional headers" in harness and "rejects relative traversal before native open" in harness)
check("Test project links production helper source", "AdditionalStoreHandleGuard.cs" in project and "<TargetFramework>net8.0</TargetFramework>" in project)
check("Documentation explicitly records Stage 3.16 scanner integration limitation", "не подключает их автоматически" in doc and "AdditionalStoreScanner.cs" in doc)
check("Documentation distinguishes PE structural checks from Authenticode", "Authenticode" in doc and "COFF" in doc)
check("Documentation records Process.Start path re-resolution limitation", "Process.Start(path)" in doc)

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
    for path in (SOURCE, PORTABLE_TESTS, HARNESS):
        stack: list[str] = []
        mismatch = False
        for token_type, value in lex(path.read_text(encoding="utf-8-sig"), CSharpLexer()):
            if token_type in Token.Punctuation:
                for char in value:
                    if char in "([{":
                        stack.append(char)
                    elif char in ")]}" and (not stack or stack.pop() != pairs[char]):
                        mismatch = True
                        break
            if mismatch:
                break
        check(f"C# lexical delimiters: {path.relative_to(ROOT)}", not mismatch and not stack)
except ImportError:
    check("Pygments C# lexical validator dependency is installed", False)

failed = 0
for label, passed in checks:
    print(("[PASS] " if passed else "[FAIL] ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
