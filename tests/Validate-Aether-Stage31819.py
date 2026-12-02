#!/usr/bin/env python3
"""Stage 3.18.19 static checks for restricted-token plugin worker startup."""
from __future__ import annotations

import hashlib
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parents[1]
checks: list[tuple[str, bool]] = []


def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))


def read(relative: str) -> str:
    path = ROOT / relative
    return path.read_text(encoding="utf-8-sig") if path.is_file() else ""


launcher_path = ROOT / "src/Aether/Plugins/PluginWorkerRestrictedTokenLauncher.cs"
launcher = read("src/Aether/Plugins/PluginWorkerRestrictedTokenLauncher.cs")
host = read("src/Aether/Plugins/PluginWorkerHost.cs")
tests = read("tests/Aether.PluginWorker.Tests/Program.cs")
assembly_info = read("src/Aether/Properties/AssemblyInfo.cs")
workflow = read(".github/workflows/plugin-worker-environment.yml")
static_runner = read("tests/Validate-Aether-Static.py")
docs = read("docs/43_STAGE3_18_19_RESTRICTED_TOKEN_RU.md")

# Token construction and verification.
check("Restricted-token launcher is a production source file", launcher_path.is_file())
check("Launcher opens the current process primary token", "OpenProcessToken(GetCurrentProcess()" in launcher)
check("Launcher requests only duplicate/query/assign-primary token access", all(x in launcher for x in ("TokenDuplicate", "TokenQuery", "TokenAssignPrimary")))
check("Launcher creates a restricted token with LUA and max privileges disabled", "DisableMaximumPrivileges | LuaToken" in launcher and "CreateRestrictedToken(" in launcher)
check("Launcher verifies the child token is primary", "TokenTypeInformation" in launcher and "Marshal.ReadInt32(tokenType) != TokenPrimary" in launcher)
check("Launcher verifies disabled privileges through GetTokenInformation", "IsRestrictedTokenHandle(restrictedToken)" in launcher and "TokenPrivilegesInformation" in launcher)
check("Launcher verifies the Administrators SID is deny-only when present", "SecurityGroupUseForDenyOnly" in launcher and '"S-1-5-32-544"' in launcher)
check("Launcher documents why IsTokenRestricted is not a universal indicator", "IsTokenRestricted only reports whether a token has restricting SIDs" in launcher)
check("Launcher fails closed if the token shape cannot be verified", "failed the restricted-token privilege and group checks" in launcher)
check("Launcher diagnoses missing Windows process-creation privilege without fallback", "ErrorPrivilegeNotHeld = 1314" in launcher and "No less-restricted fallback is permitted" in launcher)
check("Launcher does not use an unrestricted Process.Start fallback", "Process.Start(" not in host and "Process.Start(" not in launcher)

# Native process creation and race-resistant assignment.
check("Worker process is created through CreateProcessAsUserW", "CreateProcessAsUserW(" in launcher and 'EntryPoint = "CreateProcessAsUserW"' in launcher)
check("Worker process is created suspended", "CreateSuspended | CreateUnicodeEnvironment" in launcher)
check("Worker does not inherit arbitrary parent handles", "false,\n                    creationFlags" in launcher)
check("Worker uses an explicit Unicode environment block", "BuildEnvironmentBlock(startInfo.Environment)" in launcher and "CreateUnicodeEnvironment" in launcher)
check("Worker arguments use Windows CRT quoting", "QuoteWindowsArgument" in launcher and "backslashes * 2 + 1" in launcher)
check("Raw ProcessStartInfo.Arguments is rejected", "Use ArgumentList rather than the raw Arguments string" in launcher)
check("Environment block validates names and NUL characters", "pair.Key.Contains('=')" in launcher and "IndexOf('\\0')" in launcher)
check("Process is assigned to the Job Object before ResumeThread", host.find("PluginWorkerJob.CreateAndAssign(suspendedWorker.ProcessHandle)") < host.find("process = suspendedWorker.Resume()"))
check("ResumeThread verifies the single creation suspend count", "previousSuspendCount != 1" in launcher)
check("Failed suspended startup terminates and waits for the child", "TerminateProcess(processHandle, StillActiveExitCode)" in launcher and "WaitForSingleObject(processHandle, Infinite)" in launcher)
check("Suspended worker resume/dispose operations are serialized", "private readonly object _sync = new();" in launcher and "lock (_sync)" in launcher and "private bool _resumed;" in launcher and "private bool _disposed;" in launcher)
check("Process/thread/token/environment handles have cleanup paths", all(x in launcher for x in ("CloseHandle(restrictedToken)", "CloseHandle(sourceToken)", "Marshal.FreeHGlobal(environment)", "CloseHandle(threadHandle)", "CloseHandle(processHandle)")))
check("Job Object accepts the native suspended process handle", "CreateAndAssign(IntPtr processHandle)" in host and "AssignProcessToJobObject(handle, processHandle)" in host)

# Real Windows child-process regression.
check("Windows harness registers restricted-token child test", "TestRestrictedTokenWorkerLaunch(root)" in tests)
check("Windows harness creates the child through the production restricted launcher", "PluginWorkerRestrictedTokenLauncher.StartSuspended(startInfo)" in tests)
check("Windows harness puts the child in its Job Object before resume", tests.find("PluginWorkerJob.CreateAndAssign(suspended.ProcessHandle)") < tests.find("suspended.Resume()"))
check("Child probe independently checks its own restricted-token shape", "WriteRestrictedTokenProbe" in tests and "IsRestrictedTokenHandle(token)" in tests)
check("Restricted-token test has a bounded child wait", "WaitForExit(10000)" in tests)
check("Test assembly has internal access without expanding production public API", 'InternalsVisibleTo("Aether.PluginWorker.Tests")' in assembly_info)

# Documentation, CI and cumulative manifest chain.
check("Documentation explicitly disclaims full sandbox/AppContainer coverage", "не является полноценной песочницей" in docs and "AppContainer" in docs)
check("Documentation records that user file ACLs remain in scope", "пользовательским DACL" in docs)
check("Documentation explains the IsTokenRestricted restricted-SID distinction", "IsTokenRestricted" in docs and "SidsToRestrict" in docs)
check("Documentation calls out the separate-desktop limitation", "отдельный desktop" in docs)
check("Documentation records CreateProcessAsUser privilege prerequisites", "SE_INCREASE_QUOTA_NAME" in docs and "SE_ASSIGNPRIMARYTOKEN_NAME" in docs)
check("Windows CI runs Stage 3.18.19 validator", "Run Stage 3.18.19 restricted-token validator" in workflow and "tests/Validate-Aether-Stage31819.py" in workflow)
check("Cumulative static runner includes Stage 3.18.19", '"tests/Validate-Aether-Stage31819.py"' in static_runner)
check("Historical manifest validators accept Stage 3.18.19 overrides", all(x in read(path) for path, x in (
    ("tests/Validate-Aether-Stage31812.py", "range(13, 22)"),
    ("tests/Validate-Aether-Stage31813.py", "range(14, 22)"),
    ("tests/Validate-Aether-Stage31814.py", "range(15, 22)"),
)))

# Stage-specific exact payload manifest.
latest_override_paths: set[str] = set()
latest_manifest = ROOT / "STAGE-3.18.20-MANIFEST.txt"
if latest_manifest.is_file():
    for entry in latest_manifest.read_text(encoding="utf-8-sig").splitlines():
        if "\t" in entry:
            latest_override_paths.add(entry.split("\t", 1)[0])
manifest_path = ROOT / "STAGE-3.18.19-MANIFEST.txt"
manifest_ok = manifest_path.is_file()
manifest_entries = 0
manifest_self_size_ok = False
seen: set[str] = set()
if manifest_path.is_file():
    for line in read("STAGE-3.18.19-MANIFEST.txt").splitlines():
        if "\t" not in line:
            continue
        fields = line.split("\t")
        if len(fields) != 3:
            manifest_ok = False
            continue
        relative, size_field, hash_field = fields
        posix = PurePosixPath(relative)
        if (not relative or relative in seen or posix.is_absolute() or ".." in posix.parts
                or "\\" in relative or not re.fullmatch(r"[0-9]+ bytes", size_field)):
            manifest_ok = False
            continue
        seen.add(relative)
        try:
            expected_size = int(size_field[:-6])
            target = ROOT / relative
            if relative == "STAGE-3.18.19-MANIFEST.txt":
                manifest_self_size_ok = target.stat().st_size == expected_size and hash_field == "SHA-256 omitted (self-reference)"
                continue
            if not re.fullmatch(r"SHA-256 [0-9a-f]{64}", hash_field):
                manifest_ok = False
                continue
            if relative in latest_override_paths:
                manifest_entries += 1
                continue
            payload = target.read_bytes()
            manifest_ok = manifest_ok and len(payload) == expected_size
            manifest_ok = manifest_ok and hashlib.sha256(payload).hexdigest() == hash_field.removeprefix("SHA-256 ")
            manifest_entries += 1
        except OSError:
            manifest_ok = False
check("Stage 3.18.19 manifest validates every listed changed/new file", manifest_ok and manifest_entries >= 12)
check("Stage 3.18.19 manifest records its final self-size", manifest_self_size_ok)
required_payload = {
    ".github/workflows/plugin-worker-environment.yml",
    "docs/43_STAGE3_18_19_RESTRICTED_TOKEN_RU.md",
    "src/Aether/Plugins/PluginWorkerHost.cs",
    "src/Aether/Plugins/PluginWorkerRestrictedTokenLauncher.cs",
    "src/Aether/Properties/AssemblyInfo.cs",
    "tests/Aether.PluginWorker.Tests/Program.cs",
    "tests/Validate-Aether-Stage31819.py",
    "tests/Validate-Aether-Static.py",
}
check("Stage 3.18.19 manifest covers all security implementation and test entry points", required_payload.issubset(seen))

# Parse project XML and check C# delimiters using Pygments when available.
for relative in ("src/Aether/Aether.csproj", "tests/Aether.PluginWorker.Tests/Aether.PluginWorker.Tests.csproj"):
    try:
        ET.parse(ROOT / relative)
        check(f"XML parses: {relative}", True)
    except (OSError, ET.ParseError):
        check(f"XML parses: {relative}", False)

try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    pairs = {")": "(", "]": "[", "}": "{"}
    for relative in (
        "src/Aether/Plugins/PluginWorkerRestrictedTokenLauncher.cs",
        "src/Aether/Plugins/PluginWorkerHost.cs",
        "tests/Aether.PluginWorker.Tests/Program.cs",
    ):
        source = read(relative)
        stack: list[str] = []
        valid = bool(source)
        for token_type, value in lex(source, CSharpLexer()):
            if token_type in Token.Comment or token_type in Token.Literal.String:
                continue
            for character in value:
                if character in "([{":
                    stack.append(character)
                elif character in pairs:
                    if not stack or stack.pop() != pairs[character]:
                        valid = False
                        break
            if not valid:
                break
        check(f"C# lexical delimiters: {relative}", valid and not stack)
except ImportError:
    check("Pygments dependency is installed for C# lexical checks", False)

failed = 0
for label, passed in checks:
    print(("[PASS] " if passed else "[FAIL] ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
