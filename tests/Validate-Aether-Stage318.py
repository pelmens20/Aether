#!/usr/bin/env python3
"""Static source checks for the isolated Aether Stage 3.18.1 handle guard."""
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "src" / "Aether" / "Launcher" / "WindowsHandleFileGuard.cs"
TEST = ROOT / "tests" / "Aether.HandleGuard.Tests" / "Program.cs"
PROJECT = ROOT / "tests" / "Aether.HandleGuard.Tests" / "Aether.HandleGuard.Tests.csproj"
DOC = ROOT / "docs" / "26_STAGE3_18_HANDLE_BASED_FILESYSTEM_SECURITY_RU.md"

checks: list[tuple[str, bool]] = []

def check(label: str, condition: bool) -> None:
    checks.append((label, bool(condition)))

if not all(path.is_file() for path in (SOURCE, TEST, PROJECT, DOC)):
    missing = [str(path.relative_to(ROOT)) for path in (SOURCE, TEST, PROJECT, DOC) if not path.is_file()]
    print("[FAIL] Missing package files: " + ", ".join(missing))
    sys.exit(1)

source = SOURCE.read_text(encoding="utf-8")
test = TEST.read_text(encoding="utf-8")
project = PROJECT.read_text(encoding="utf-8")
doc = DOC.read_text(encoding="utf-8")

check("Production helper exposes attribute-only guarded handle lease", "TryOpenFileHandleWithinDirectory" in source and "out GuardedFileHandle? fileHandle" in source)
check("Production helper exposes bounded guarded read stream", "TryOpenReadFileWithinDirectory" in source and "out Stream? stream" in source and "_maximumReadableLength" in source and "_ = Inner;" in source)
check("Directory-relative native open uses NtCreateFile", "NtCreateFile(" in source and "RootDirectory = parentDirectory.DangerousGetHandle()" in source)
check("Child opens request FILE_OPEN_REPARSE_POINT", "FileOpenReparsePoint | FileSynchronousIoNonalert" in source)
check("Root open requests OPEN_REPARSE_POINT and BACKUP_SEMANTICS", "FileFlagBackupSemantics | FileFlagOpenReparsePoint" in source)
check("Volume/share root and every install-root component are traversed by handle", "rootComponents" in source and "OpenRelativeComponent(openedDirectories[^1], rootComponent" in source)
check("Root and child handles are checked by handle information", "GetFileInformationByHandle" in source and "TryGetInformation(candidateHandle" in source and "AttributeDevice)) != 0" in source)
check("Reparse point attributes are rejected", "AttributeReparsePoint" in source and "FileOpenReparsePoint" in source)
check("Final device objects are rejected", "AttributeDevice = 0x00000040" in source and "AttributeDirectory | AttributeDevice | AttributeReparsePoint" in source)
check("Opened object type is checked after handle-relative open", "FileDirectoryFile" not in source and "FileNonDirectoryFile" not in source and "(childInfo.FileAttributes & AttributeDirectory)" in source and "IsOrdinaryFile(fileInfo)" in source)
check("Directory handles never request FILE_READ_DATA", "OpenRelativeComponent(parent, components[^1], isDirectory: false, readData: false)" in source and "OpenRelativeComponent(parent, components[^1], isDirectory: false, readData: true)" in source and "not to request FILE_READ_DATA when opening a directory" in source)
check("Read handle is verified against the attribute handle using full FILE_ID_INFO", "candidateIdentity != GetFileIdentity(readHandle)" in source and "FileIdInfoClass = 18" in source and "struct FileIdInformation" in source and "struct FileId128" in source and "information.FileId.High" in source and "information.FileId.Low" in source)
check("File-path traversal opens request only traversal and attributes", "FileTraverse | FileReadAttributes | Synchronize" in source and "desiredAccess |= FileTraverse" in source)
check("FILE_LIST_DIRECTORY is requested only by guarded directory enumeration", "FileListDirectory" in source and "requireListDirectory && allComponents.Length == 0" in source and "listDirectory: requireListDirectory && isFinalComponent" in source)
check("No write or delete share is granted", "private const uint FileShareRead = 0x00000001" in source)
check("Relative traversal, ADS, empty and invalid components are rejected", "relativeFilePath.Contains(':')" in source and "component is \".\" or \"..\"" in source and "parts.Length" in source)
check("Absolute and relative path length/component counts are bounded", "MaxPathLength = 32760" in source and "MaxPathComponents = 256" in source and "parts.Length > MaxPathComponents" in source and "rootComponents.Length > MaxPathComponents" in source)
check("Individual path components are capped at Windows limit", "MaxComponentLength = 255" in source and "new string('a', 256)" in test)
check("Original root spelling rejects dot segments and trailing aliases", "rawRootParts" in source and "The original root path contains an invalid component" in source and "root path dot-segments are rejected" in test and "root path trailing-dot aliases are rejected" in test)
check("Lease/stream disposal is idempotent under concurrent calls", "Interlocked.Exchange(ref _disposed, 1)" in source and "Interlocked.Exchange(ref _directoryHandles, null)" in source)
check("DOS device aliases include superscript COM/LPT forms", "¹" in source and "²" in source and "³" in source and "COM¹.log" in test)
check("File size is read from the opened handle and bounded", "information.FileSizeHigh" in source and "GetFileLength(readInfo)" in source and "fileLength > maximumBytes" in source and "GetAllowedReadCount" in source)
check("Fail-closed behavior returns false on exceptions", "catch (Exception ex)" in source and "failureReason = DescribeFailure(ex)" in source)
check("Ancestor handles remain owned by the returned lease/stream", "heldDirectoryHandles = openedDirectories" in source and "class GuardedFileHandle" in source and "class GuardedReadStream" in source)
check("Legacy path-based attribute checks are not used in the helper", "File.GetAttributes(" not in source and "Directory.GetAttributes(" not in source)
check("Harness covers normal read and file-size bound", '"inside"' in test and '"file size cap is enforced on the opened handle"' in test and '"stream length and synchronous reads stay within the opened-handle size"' in test and '"asynchronous reads stay within the opened-handle size"' in test)
check("Harness rejects a directory as the final file and stress-disposes streams", '"a directory cannot be returned as a file read stream"' in test and 'Parallel.For(0, 8' in test and '"concurrent repeated stream disposal is safe"' in test and '"disposed guarded stream rejects Length access"' in test)
check("Harness covers traversal and ADS cases", "outside.txt" in test and "manifest.json:stream" in test)
check("Harness covers reparse-point root, ancestor, directory and file", all(token in test for token in ("intermediate directory symbolic link", "final file symbolic link", "installation-root symbolic link", "installation-root ancestor is rejected")))
check("Harness verifies file and ancestor directory rename locking", "final file cannot be renamed while the guarded stream is alive" in test and "ancestor directory cannot be renamed while the guarded stream is alive" in test)
check("Harness compiles production source via linked Compile item", "WindowsHandleFileGuard.cs" in project and "<TargetFramework>net8.0</TargetFramework>" in project)
check("Documentation explicitly states integration and runtime limitations", "ещё не подключён к существующим сканерам" in doc and "компиляция и запуск C# harness не заявляются" in doc)

failed = 0
for label, passed in checks:
    print(("[PASS] " if passed else "[FAIL] ") + label)
    failed += not passed

print(f"RESULT: {len(checks) - failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
