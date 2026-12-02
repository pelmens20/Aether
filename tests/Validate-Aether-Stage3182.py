#!/usr/bin/env python3
"""Focused, dependency-light static checks for Aether Stage 3.18.2.

This validator checks the handle-based Epic integration independently from the
full Stage 3.17 validator. It is not a C# compiler or Windows runtime test.
"""
from __future__ import annotations

import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SRC = ROOT / "src" / "Aether" / "Launcher"
EPIC = SRC / "EpicScanner.cs"
GUARD = SRC / "WindowsHandleFileGuard.cs"
REGRESSION = ROOT / "tests" / "Aether.RegressionTests" / "Program.cs"
BASE_VALIDATOR = ROOT / "tests" / "Validate-Aether-Static.py"
GUARD_VALIDATOR = ROOT / "tests" / "Validate-Aether-Stage318.py"
DOC = ROOT / "docs" / "27_STAGE3_18_2_EPIC_HANDLE_INTEGRATION_RU.md"

required = (EPIC, GUARD, REGRESSION, BASE_VALIDATOR, GUARD_VALIDATOR, DOC)
missing = [str(path.relative_to(ROOT)) for path in required if not path.is_file()]
if missing:
    print("[FAIL] Missing required files: " + ", ".join(missing))
    raise SystemExit(1)

epic = EPIC.read_text(encoding="utf-8-sig")
guard = GUARD.read_text(encoding="utf-8-sig")
regression = REGRESSION.read_text(encoding="utf-8-sig")
base_validator = BASE_VALIDATOR.read_text(encoding="utf-8-sig")
guard_validator = GUARD_VALIDATOR.read_text(encoding="utf-8-sig")
doc = DOC.read_text(encoding="utf-8-sig")

checks: list[tuple[str, bool]] = []
def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

check("Epic retains caller's original manifest-root spelling before normalization",
      "requestedManifestsDirectory = manifestsDirectory.Trim()" in epic
      and "Path.GetFullPath(requestedManifestsDirectory)" in epic)
check("Epic opens each manifest through the guarded stream",
      "TryOpenReadFileWithinDirectory(" in epic and "JsonDocument.Parse(stream" in epic)
check("Epic contains no path-based manifest FileStream fallback",
      "new FileStream(manifest" not in epic and "File.ReadAllText(manifest" not in epic)
check("Manifest-root guard receives only the enumerated leaf name",
      "requestedManifestsDirectory," in epic and "Path.GetFileName(manifest)" in epic)
check("Epic keeps the handle-verified manifest stream alive through JSON parsing",
      "using var stream = guardedStream!" in epic and "using var document = JsonDocument.Parse(stream" in epic)
check("Executable validation uses original install root and relative launch path",
      "installLocation,\n                        launchExecutable" in epic)
check("Executable validation lease is kept through candidate processing",
      "using var heldExecutableLease = executableLease!" in epic)
check("Executable path still receives the Stage 3.17 containment check",
      "IsSafeFileWithinDirectory(executable, normalizedInstall)" in epic)
check("Native child traversal is relative to the already-open parent handle",
      "RootDirectory = parentDirectory.DangerousGetHandle()" in guard and "NtCreateFile(" in guard)
check("Native child opens use FILE_OPEN_REPARSE_POINT",
      "FileOpenReparsePoint | FileSynchronousIoNonalert" in guard)
check("Install-root ancestors are traversed from volume/share root handles",
      "OpenRelativeComponent(openedDirectories[^1], rootComponent" in guard and "rootComponents" in guard)
check("Root, intermediate directories and final files reject reparse/device objects",
      "AttributeReparsePoint" in guard and "AttributeDevice" in guard and "IsOrdinaryFile(fileInfo)" in guard)
check("Directory handles do not request FILE_READ_DATA",
      "FileTraverse | FileReadAttributes | Synchronize" in guard
      and "OpenRelativeComponent(parent, components[^1], isDirectory: false, readData: false)" in guard)
check("Read and attribute handles are compared using full FILE_ID_INFO",
      "FileIdInfoClass = 18" in guard and "struct FileIdInformation" in guard
      and "struct FileId128" in guard and "candidateIdentity != GetFileIdentity(readHandle)" in guard)
check("128-bit identity includes volume serial and both file-ID halves",
      "information.VolumeSerialNumber" in guard and "information.FileId.High" in guard
      and "information.FileId.Low" in guard)
check("Guard returns failure rather than falling back when FILE_ID_INFO query fails",
      "Could not query the opened file's 128-bit identity" in guard and "catch (Exception ex)" in guard)
check("The guarded stream bounds synchronous and asynchronous reads",
      "GetAllowedReadCount" in guard and "_maximumReadableLength" in guard
      and guard.count("cancellationToken.ThrowIfCancellationRequested();") >= 2)
check("Directory leases are released after final file stream/handle",
      "inner?.Dispose();" in guard and "DisposeDirectoryHandles(directoryHandles);" in guard)
check("Regression registers root-ancestor reparse test",
      'TestEpicScannerRejectsReparsePointRootAncestors' in regression
      and 'Run("Epic scanner rejects reparse-point ancestors of install and manifest roots"' in regression)
check("Regression verifies install-root and manifest-root ancestor links separately",
      "InstallParentLink" in regression and "ManifestParentLink" in regression
      and "Epic scanner accepted an executable reached through a reparse-point ancestor" in regression
      and "Epic scanner accepted a manifest through a reparse-point ancestor" in regression)
check("Current cumulative validator includes the focused Stage 3.18.2 checks",
      '"tests/Validate-Aether-Stage3182.py"' in base_validator)
check("Stage 3.18.1 validator checks the updated 128-bit identity contract",
      "FileIdInfoClass = 18" in guard_validator and "information.FileId.High" in guard_validator
      and "information.FileId.Low" in guard_validator)
check("Documentation limits integration scope to Epic and states Windows acceptance is pending",
      "Интеграция намеренно ограничена Epic" in doc
      and "не заявляются compilation" in doc
      and "Process.Start" in doc)

# Pygments lexical check: ignore strings/comments, then validate balanced delimiters.
try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token

    pairs = {")": "(", "]": "[", "}": "{"}
    for path in (EPIC, GUARD, REGRESSION):
        stack: list[str] = []
        mismatch: str | None = None
        for token_type, value in lex(path.read_text(encoding="utf-8-sig"), CSharpLexer()):
            if token_type in Token.Punctuation:
                for char in value:
                    if char in "([{" and char not in "{}":
                        stack.append(char)
                    elif char == "{":
                        stack.append(char)
                    elif char in ")]}" :
                        if not stack or stack[-1] != pairs[char]:
                            mismatch = f"unexpected {char}"
                            break
                        stack.pop()
            if mismatch:
                break
        check(f"C# lexical delimiters: {path.relative_to(ROOT)}", mismatch is None and not stack)
except ImportError:
    check("Pygments C# lexical check dependency is installed", False)

failed = 0
for label, passed in checks:
    print(("[PASS] " if passed else "[FAIL] ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed} PASS / {failed} FAIL")
raise SystemExit(1 if failed else 0)
