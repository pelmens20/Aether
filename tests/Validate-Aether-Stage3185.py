#!/usr/bin/env python3
"""Focused source checks for Aether Stage 3.18.5 handle-based directory enumeration."""
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]
GUARD_PATH = ROOT / "src/Aether/Launcher/WindowsHandleFileGuard.cs"
VK_PATH = ROOT / "src/Aether/Launcher/VkPlayScanner.cs"
HARNESS_PATH = ROOT / "tests/Aether.HandleGuard.Tests/Program.cs"
DOC_PATH = ROOT / "docs/30_STAGE3_18_5_HANDLE_DIRECTORY_ENUMERATION_RU.md"
PROJECT_PATH = ROOT / "tests/Aether.HandleGuard.Tests/Aether.HandleGuard.Tests.csproj"

for path in (GUARD_PATH, VK_PATH, HARNESS_PATH, DOC_PATH, PROJECT_PATH):
    if not path.is_file():
        print(f"[FAIL] Missing required file: {path.relative_to(ROOT)}")
        sys.exit(1)

guard = GUARD_PATH.read_text(encoding="utf-8-sig")
vk = VK_PATH.read_text(encoding="utf-8-sig")
harness = HARNESS_PATH.read_text(encoding="utf-8-sig")
doc = DOC_PATH.read_text(encoding="utf-8-sig")
project = PROJECT_PATH.read_text(encoding="utf-8-sig")
checks: list[tuple[str, bool]] = []

def check(label: str, condition: bool) -> None:
    checks.append((label, bool(condition)))

check("Absolute directory validation API exists", "TryValidateDirectoryByPath(" in guard)
check("Absolute directory enumeration API exists", "TryEnumerateDirectoryByPath(" in guard)
check("Root-relative directory enumeration API exists", "TryEnumerateDirectoryWithinDirectory(" in guard)
check("Directory enumeration resolves volume/share roots through native handles", "TryOpenAbsoluteDirectory(" in guard and "NormalizeRootPath(rootDirectory" in guard)
check("Directory relative path permits an empty root but rejects traversal", "TryNormalizeRelativeDirectoryPath(" in guard and "string.IsNullOrEmpty(relativeDirectoryPath)" in guard and "TryNormalizeRelativePath(normalized" in guard)
check("Enumeration uses NtQueryDirectoryFile on a directory handle", "NtQueryDirectoryFile(" in guard and "FileNamesInformationClass" in guard)
check("FileNamesInformation class is the documented class 12", "FileNamesInformationClass = 12" in guard)
check("Directory query batches entries to reduce native calls", "FileNamesInformationClass, (byte)0" in guard and "DirectoryQueryBufferSize = 64 * 1024" in guard)
check("Batched parser validates NextEntryOffset boundaries and alignment", "nextEntryOffset < 12 + fileNameLength" in guard and "nextEntryOffset > remainingBytes" in guard and "(nextEntryOffset & 3) != 0" in guard)
check("Native entry names are bounded before UTF-16 allocation", "fileNameLength > MaxComponentLength * sizeof(char)" in guard and "Marshal.PtrToStringUni" in guard)
check("Returned buffer length is bounded before parsing", "bytesReturned < 12" in guard and "bytesReturned > DirectoryQueryBufferSize" in guard)
check("Returned UTF-16 name length is checked for even size and buffer containment", "(fileNameLength & 1) != 0" in guard and "fileNameLength > availableNameBytes" in guard)
check("Enumerated names are opened relative to the queried parent handle", "directoryHandle, name, isDirectory: false" in guard and "caseInsensitive: false" in guard)
check("Each enumerated child is opened with FILE_OPEN_REPARSE_POINT", "FileOpenReparsePoint | FileSynchronousIoNonalert" in guard)
check("Reparse and device entries are skipped after handle metadata inspection", "AttributeDevice | AttributeReparsePoint" in guard and "skippedEntryCount++" in guard)
check("Directory objects are type-checked through handle metadata", "IsOrdinaryDirectory(rootInfo)" in guard and "IsOrdinaryDirectory(childInfo)" in guard)
check("Only an enumerated final directory requests FILE_LIST_DIRECTORY", "if (requireListDirectory && allComponents.Length == 0)" in guard and "listDirectory: requireListDirectory && isFinalComponent" in guard)
check("Directory opens request FILE_LIST_DIRECTORY and FILE_TRAVERSE separately", "if (isDirectory)\n                desiredAccess |= FileTraverse;" in guard and "if (listDirectory)\n                desiredAccess |= FileListDirectory;" in guard)
check("File-only traversal still keeps its separate access mask", "FileTraverse | FileReadAttributes | Synchronize" in guard)
check("Directory enumeration has a hard maximum entry count", "MaxDirectoryEnumerationEntries = 50000" in guard and "maximumEntries > MaxDirectoryEnumerationEntries" in guard)
check("Public enumeration APIs reject invalid limits before native opens", guard.count("The directory entry limit must be between 1 and {MaxDirectoryEnumerationEntries}.") >= 2)
check("Cancellation is checked before opening a directory and during batch parsing", guard.count("cancellationToken.ThrowIfCancellationRequested();") >= 3)
check("Entry-limit overflow does not return a partial snapshot", "entries = null;\n            failureReason = DescribeFailure(ex);\n            return false;" in guard and "directory exceeded the configured entry enumeration limit" in guard)
check("VK Play doubles per-type budget for its combined file/directory snapshot", "MaxDirectorySnapshotEntries = MaxEntriesPerDirectory * 2" in vk and "MaxDirectorySnapshotEntries" in vk)
check("Cancellation propagates instead of being converted to failure", "catch (OperationCanceledException)\n        {\n            entries = null;\n            throw;" in guard)
check("Directory handles are disposed after enumeration", "DisposeDirectoryHandles(directoryHandles);" in guard)
check("Public entry snapshot exposes name, type, length and attributes", "record GuardedDirectoryEntry(string Name, bool IsDirectory, long Length, uint FileAttributes)" in guard)
check("VK Play does not use Directory.EnumerateFiles", "Directory.EnumerateFiles(" not in vk)
check("VK Play does not use Directory.EnumerateDirectories", "Directory.EnumerateDirectories(" not in vk)
check("VK Play does not use Directory.Exists for discovery", "Directory.Exists(" not in vk)
check("VK Play root validation uses the handle guard", "TryValidateDirectoryByPath(" in vk)
check("VK Play root, shortcuts and executable walks use guarded snapshots", vk.count("TryEnumerateSafeDirectory(") >= 3 and "TryEnumerateDirectoryByPath(" in vk)
check("VK Play snapshot helper preserves cancellation and logs skipped entries", "CancellationToken cancellationToken" in vk and "skippedEntries > 0" in vk)
check("Harness covers absolute and root-relative directory enumeration", "absolute directory enumeration returns ordinary child names" in harness and "root-relative directory enumeration safely resolves nested directories" in harness)
check("Harness covers metadata classification and length", "directory snapshots classify child types and report file length" in harness)
check("Harness covers empty relative root", "an empty relative directory path enumerates the guarded root itself" in harness)
check("Harness covers traversal rejection and entry cap", "directory enumeration rejects dot-segment traversal" in harness and "fails closed rather than returning a truncated snapshot" in harness)
check("Harness covers invalid limit, file-as-directory and absolute relative-path rejection", "invalid directory entry limits are rejected before opening a directory handle" in harness and "an ordinary file cannot be enumerated as a directory" in harness and "rejects an absolute child path" in harness)
check("Harness covers cancellation propagation", "directory enumeration propagates cancellation" in harness)
check("Harness covers symlink/reparse filtering", "skips reparse-point child directories" in harness and "skips reparse-point child files" in harness and "rejects a reparse-point root" in harness)
check("Harness compiles the production guard source", "WindowsHandleFileGuard.cs" in project and "<TargetFramework>net8.0</TargetFramework>" in project)
check("Stage document describes the native directory-query contract", "NtQueryDirectoryFile" in doc and "FILE_NAMES_INFORMATION" in doc)
check("Stage document records snapshot/parallel mutation limitation", "bounded snapshot" in doc and "параллельно" in doc)
check("Stage document records Windows runtime acceptance as pending", "dotnet restore" in doc and "C# regression executable на Windows" in doc)

# Static lexical checks ignore strings/comments and verify balanced C# delimiters.
try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token

    pairs = {")": "(", "]": "[", "}": "{"}
    for path in (GUARD_PATH, VK_PATH, HARNESS_PATH):
        stack: list[str] = []
        mismatch: str | None = None
        for token_type, value in lex(path.read_text(encoding="utf-8-sig"), CSharpLexer()):
            if token_type in Token.Punctuation:
                for char in value:
                    if char in "([{" and char not in "{}":
                        stack.append(char)
                    elif char == "{":
                        stack.append(char)
                    elif char in ")]}":
                        if not stack or stack[-1] != pairs[char]:
                            mismatch = f"unexpected {char}"
                            break
                        stack.pop()
            if mismatch:
                break
        check(f"C# lexical delimiters: {path.relative_to(ROOT)}", mismatch is None and not stack)
except ImportError:
    check("Pygments C# lexical check dependency is installed", False)

try:
    import xml.etree.ElementTree as ET
    ET.parse(PROJECT_PATH)
    check("Handle-guard test project XML parses", True)
except Exception as ex:
    check("Handle-guard test project XML parses", False)

failed = 0
for label, passed in checks:
    print(("[PASS] " if passed else "[FAIL] ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
