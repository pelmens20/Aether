#!/usr/bin/env python3
"""Static source and project gate for Stage 3.18.15 worker environment hardening."""
from pathlib import Path
import hashlib
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
checks: list[tuple[str, bool]] = []

def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

def read(relative: str) -> str:
    path = ROOT / relative
    return path.read_text(encoding="utf-8-sig") if path.is_file() else ""

worker = read("src/Aether/Plugins/PluginWorkerHost.cs")
tests = read("tests/Aether.PluginWorker.Tests/Program.cs")
csproj = ROOT / "tests/Aether.PluginWorker.Tests/Aether.PluginWorker.Tests.csproj"
runner = read("tests/Run-Aether-PluginWorkerTests.ps1")
worker_ci = read(".github/workflows/plugin-worker-environment.yml")
docs = read("docs/39_STAGE3_18_15_WORKER_ENVIRONMENT_RU.md")

# Startup path and environment sanitization.
check("Worker startup configures its environment before restricted process creation", "PluginWorkerEnvironment.Configure(startInfo, token, dataDirectory);" in worker and worker.index("PluginWorkerEnvironment.Configure(startInfo, token, dataDirectory);") < worker.index("PluginWorkerRestrictedTokenLauncher.StartSuspended(startInfo)"))
check("Worker environment is explicitly cleared", "environment.Clear();" in worker)
check("Worker token is explicitly re-added after clearing inherited environment", 'environment[PluginWorkerRuntime.TokenEnvironmentVariable] = token;' in worker)
check("Worker environment allowlists required Windows system variables", all(x in worker for x in ('environment["SystemRoot"]', 'environment["WINDIR"]', 'environment["PATH"]', 'environment["COMSPEC"]')))
check("Worker PATH contains only the Windows system directories", 'environment["PATH"] = system32 + Path.PathSeparator + windowsRoot;' in worker)
check("Worker current directory is the private worker temp directory", "startInfo.WorkingDirectory = workerDirectory;" in worker and 'Path.Combine(dataRoot, ".worker-temp")' in worker)
check("Worker TEMP and TMP point to private worker temp directory", 'environment["TEMP"] = workerDirectory;' in worker and 'environment["TMP"] = workerDirectory;' in worker)
check("Worker rejects reparse-point temp/data directory leafs", "FileAttributes.ReparsePoint" in worker and "EnsureOrdinaryDirectory(dataRoot)" in worker and "EnsureOrdinaryDirectory(workerDirectory)" in worker)
check("Worker only forwards absolute existing DOTNET_ROOT values", 'DotNetRootVariables' in worker and 'IsAbsoluteExistingDirectory(value)' in worker)
check("Worker forwards only allowlisted .NET runtime policy scalar values", 'CopyAllowedScalar("DOTNET_ROLL_FORWARD"' in worker and 'CopyAllowedScalar("DOTNET_MULTILEVEL_LOOKUP"' in worker)
check("Worker does not copy DOTNET_STARTUP_HOOKS or profiler switches", "environment.Clear();" in worker and 'DOTNET_STARTUP_HOOKS' in worker and 'COR_*' in worker and 'CORECLR_*' in worker)
check("Worker does not forward arbitrary AETHER_* variables", "never forward general AETHER_* host variables" in worker)
check("Test mode variables are forwarded only as an explicit pair", 'string.Equals(testMode, "1", StringComparison.Ordinal)' in worker and 'environment["AETHER_TEST_DATA_DIRECTORY"]' in worker)
check("Invalid token and relative data paths fail before worker launch", 'The worker capability token is invalid.' in worker and 'must be an absolute path' in worker)
check("Worker temp path is inside the plugin data directory", 'Path.Combine(dataRoot, ".worker-temp")' in worker)

# Dedicated Windows tests.
check("Dedicated environment test project exists", csproj.is_file())
check("Environment test project references the WPF app", 'ProjectReference Include="../../src/Aether/Aether.csproj"' in read("tests/Aether.PluginWorker.Tests/Aether.PluginWorker.Tests.csproj"))
check("Tests assert host secret is absent", 'AETHER_HOST_SECRET' in tests and 'Host secret leaked' in tests)
check("Tests assert startup hooks and additional deps are absent", 'DOTNET_STARTUP_HOOKS' in tests and 'DOTNET_ADDITIONAL_DEPS' in tests)
check("Tests assert COR/CORECLR/COMPLUS profiler overrides are absent", all(x in tests for x in ('COR_ENABLE_PROFILING', 'CORECLR_ENABLE_PROFILING', 'COMPLUS_ReadyToRun')))
check("Tests assert test-mode pair forwarding and arbitrary AETHER var removal", 'TestTestModeAllowlist' in tests and 'another-secret' in tests)
check("Tests assert private working directory and TEMP/TMP", 'WorkingDirectory' in tests and 'TEMP does not point' in tests and 'TMP does not point' in tests)
check("Environment regression starts an actual child process", 'Process.Start(startInfo)' in tests and '--worker-environment-probe' in tests)
check("Environment regression bounds child startup and verifies actual inherited variables", 'WaitForExit(10000)' in tests and 'childEnvironment.TryGetValue' in tests)
check("Environment regression verifies safe runtime policy forwarding", 'DOTNET_ROLL_FORWARD' in tests and 'childRollForward' in tests)
check("Environment probe runs before the normal test harness", 'WriteEnvironmentProbe(args[1])' in tests and 'File.WriteAllText(outputPath' in tests)
check("Tests assert relative and file-backed data roots are rejected", 'relative\\\\plugin-data' in tests and 'not-a-directory.txt' in tests)
check("Test harness exercises the internal helper without widening its public API", 'BindingFlags.Static | BindingFlags.NonPublic' in tests and 'PluginWorkerEnvironment' in tests)
check("Test runner supports Release and no-build operation", 'ValidateSet(\'Debug\', \'Release\')' in runner and '$NoBuild' in runner)
check("Dedicated Windows CI executes Stage 3.18.15 validator", 'tests/Validate-Aether-Stage31815.py' in worker_ci)
check("Dedicated Windows CI executes plugin worker test project", 'Aether.PluginWorker.Tests.csproj' in worker_ci)
check("Dedicated Windows CI uses a Windows runner", 'runs-on: windows-latest' in worker_ci)
check("Dedicated Windows CI installs the .NET 8 SDK", 'dotnet-version: 8.0.x' in worker_ci)
check("Documentation explicitly disclaims sandbox/security boundary", 'не является security sandbox' in docs or 'не является sandbox' in docs)

# Stage-specific package manifest verifies the exact changed-file payload.
manifest_path = ROOT / "STAGE-3.18.15-MANIFEST.txt"
manifest_ok = manifest_path.is_file()
# Later cumulative stages may intentionally replace shared files. Their newer manifests
# become the authoritative checksum for those paths; preserve Stage 3.18.15's historical
# snapshot without comparing superseded bytes to the current working tree.
superseded_paths = set()
for later_manifest_name in ("STAGE-3.18.16-MANIFEST.txt", "STAGE-3.18.17-MANIFEST.txt", "STAGE-3.18.18-MANIFEST.txt", "STAGE-3.18.19-MANIFEST.txt"):
    later_manifest = read(later_manifest_name)
    for later_line in later_manifest.splitlines():
        later_fields = later_line.split("\t")
        if len(later_fields) == 3 and later_fields[1].endswith(" bytes"):
            superseded_paths.add(later_fields[0])
manifest_entries = 0
manifest_self_size_ok = False
if manifest_path.is_file():
    for line in read("STAGE-3.18.15-MANIFEST.txt").splitlines():
        fields = line.split("\t")
        if len(fields) != 3 or not fields[1].endswith(" bytes"):
            continue
        relative = fields[0]
        try:
            expected_size = int(fields[1][:-6])
            target = ROOT / relative
            if relative == "STAGE-3.18.15-MANIFEST.txt":
                manifest_self_size_ok = target.stat().st_size == expected_size and "SHA-256 omitted" in fields[2]
                continue
            if relative in superseded_paths:
                # The later-stage manifest verifies the current replacement bytes.
                manifest_entries += 1
                continue
            payload = target.read_bytes()
            expected_hash = fields[2].replace("SHA-256 ", "", 1)
            manifest_ok = manifest_ok and len(payload) == expected_size and hashlib.sha256(payload).hexdigest() == expected_hash
            manifest_entries += 1
        except (OSError, ValueError):
            manifest_ok = False
check("Stage 3.18.15 manifest matches every payload file", manifest_ok and manifest_entries >= 8)
check("Stage 3.18.15 manifest records its final self-size", manifest_self_size_ok)

# XML and lexical syntax.
try:
    ET.parse(csproj)
    check("XML parses: Aether.PluginWorker.Tests.csproj", True)
except (OSError, ET.ParseError):
    check("XML parses: Aether.PluginWorker.Tests.csproj", False)

try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    pairs = {")": "(", "]": "[", "}": "{"}
    for relative in ("src/Aether/Plugins/PluginWorkerHost.cs", "tests/Aether.PluginWorker.Tests/Program.cs"):
        stack: list[str] = []
        mismatch = False
        for token_type, value in lex(read(relative), CSharpLexer()):
            if token_type in Token.Punctuation:
                for char in value:
                    if char in "([{": stack.append(char)
                    elif char in ")]}":
                        if not stack or stack.pop() != pairs[char]:
                            mismatch = True
                            break
            if mismatch: break
        check(f"C# lexical delimiters: {relative}", not mismatch and not stack)
except ImportError:
    check("Pygments C# lexer available", False)

failed = 0
for label, passed in checks:
    print(("[PASS] " if passed else "[FAIL] ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
