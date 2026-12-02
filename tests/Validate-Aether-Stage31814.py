#!/usr/bin/env python3
"""Static and package-integrity gate for Stage 3.18.14 isolated plugin workers."""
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

manager = read("src/Aether/Plugins/PluginManager.cs")
manifest = read("src/Aether/Plugins/PluginManifest.cs")
worker = read("src/Aether/Plugins/PluginWorkerHost.cs")
app = read("src/Aether/App.xaml.cs")
window = read("src/Aether/Plugins/PluginManagerWindow.cs")
context = read("src/Aether/Plugins/AetherPluginContext.cs")
logger = read("src/Aether/Services/LogService.cs")
regression = read("tests/Aether.RegressionTests/Program.cs")
runner = read("tests/Run-Aether-RegressionTests.ps1")
docs = read("docs/38_STAGE3_18_14_ISOLATED_PLUGIN_WORKER_RU.md")
plugin_docs = read("docs/07_PLUGINS.md")
sample = read("docs/examples/AetherPluginSample/plugin.json.example")

# Manifest compatibility and fail-closed mode validation.
check("Plugin manifest defaults legacy plugins to inProcess", 'ExecutionMode { get; set; } = "inProcess"' in manifest)
check("Plugin manifest serializes executionMode explicitly", '[JsonPropertyName("executionMode")]' in manifest)
check("Only inProcess and isolated modes are accepted", 'string.Equals(mode, "inProcess"' in manager and 'string.Equals(mode, "isolated"' in manager)
check("Unknown execution modes are rejected during catalog construction", 'executionMode должен быть inProcess или isolated' in manager)
check("Catalog exposes validated execution mode", 'info.ExecutionMode = manifest.ExecutionMode;' in manager and 'public string ExecutionMode' in manager)
check("Existing plugins remain in-process unless explicitly opted in", 'if (string.Equals(entry.Manifest.ExecutionMode, "isolated"' in manager and 'if (!string.Equals(entry.Manifest.ExecutionMode, "inProcess"' in manager)
check("Isolated startup failure does not silently fall back to in-process loading", 'throw new InvalidDataException("Plugin execution mode is not supported.")' in manager)

# Worker command line must avoid host startup/settings side effects.
worker_branch = app[app.find('if (commandLine.Length == 3'):app.find('DispatcherUnhandledException')]
check("Worker command-line mode is handled before normal host startup", '--plugin-worker' in worker_branch and 'RunPluginWorkerAsync' in worker_branch)
check("Worker mode explicitly disables automatic no-window shutdown", 'ShutdownMode = ShutdownMode.OnExplicitShutdown;' in worker_branch)
worker_exit = app[app.find('if (_isPluginWorker)'):app.find('try\n        {\n            LogService.Info("Aether exiting.")')]
check("Worker OnExit never saves or rewrites host settings", 'base.OnExit(e);' in worker_exit and 'SettingsService.Save()' not in worker_exit)
check("Worker exit is marshalled onto the WPF dispatcher", 'await Dispatcher.InvokeAsync(() => Shutdown(exitCode))' in app)

# IPC framing and authentication.
check("Worker IPC is length-prefixed little-endian", 'BinaryPrimitives.WriteInt32LittleEndian' in worker and 'BinaryPrimitives.ReadInt32LittleEndian' in worker)
check("Worker IPC frames are capped at 64 KiB", 'MaximumFrameBytes = 64 * 1024' in worker and 'payload.Length > MaximumFrameBytes' in worker and 'length > MaximumFrameBytes' in worker)
check("Truncated frame headers and payloads are rejected", 'frame header was truncated' in worker and 'frame payload was truncated' in worker)
check("Worker protocol is versioned", 'ProtocolVersion { get; set; } = 1' in worker and 'authentication.ProtocolVersion != 1' in worker and 'response.ProtocolVersion != 1' in worker)
check("Host uses unpredictable pipe names", '"aether-plugin-" + Guid.NewGuid().ToString("N")' in worker)
check("Host uses CurrentUserOnly pipe ACL", 'PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly' in worker)
check("Host generates a fresh 256-bit capability token", 'RandomNumberGenerator.GetBytes(32)' in worker)
check("Worker removes capability token from its environment before plugin load", 'Environment.SetEnvironmentVariable(TokenEnvironmentVariable, null);' in worker)
check("Host authenticates capability token in fixed time", 'CryptographicOperations.FixedTimeEquals' in worker and 'FixedTimeTokenEquals(token, authentication.Token)' in worker)
check("Worker pipe name is strictly constrained", 'IsValidPipeName(pipeName)' in worker and 'value.StartsWith("aether-plugin-"' in worker)
check("IPC messages are deserialized with bounded JSON depth", 'MaxDepth = 8' in worker)

# Process lifecycle and kill-on-close Job Object.
check("Worker launches without shell execution", 'UseShellExecute = false' in worker and 'CreateNoWindow = true' in worker)
check("Worker startup observes lifecycle timeout and caller cancellation", 'timeout.CancelAfter(startupTimeout)' in worker and 'WaitForConnectionAsync(timeout.Token)' in worker)
check("Worker process is assigned to a Windows Job Object before first instruction", 'PluginWorkerJob.CreateAndAssign(suspendedWorker.ProcessHandle)' in worker and 'AssignProcessToJobObject(handle, processHandle)' in worker and worker.find('PluginWorkerJob.CreateAndAssign(suspendedWorker.ProcessHandle)') < worker.find('process = suspendedWorker.Resume()'))
check("Job Object enables kill-on-close", 'KillOnJobClose = 0x00002000' in worker and 'LimitFlags = KillOnJobClose | ProcessMemoryLimit' in worker)
check("Isolated worker has a bounded 1 GiB process-memory limit", 'MaximumWorkerMemoryBytes = 1024U * 1024U * 1024U' in worker and 'ProcessMemoryLimit = new UIntPtr(MaximumWorkerMemoryBytes)' in worker and 'ProcessMemoryLimit = 0x00000100' in worker)
check("Worker stop reports non-zero exit codes instead of false success", 'worker exited with code {_process.ExitCode}' in worker and '_process.ExitCode != 0' in worker)
check("Worker shutdown timeout is surfaced after process-tree termination", 'did not stop within {timeout.TotalSeconds:0.#} seconds' in worker and 'TryKill(_process);' in worker)
check("Job Object configuration failure is fail-closed", 'Could not configure memory and kill-on-close' in worker and 'Could not assign the plugin worker' in worker)
check("Job handle closes when session stops or is disposed", '_job.Dispose()' in worker)
check("Unexpected worker exits are logged", 'OnWorkerExited' in worker and 'exited unexpectedly' in worker)
check("Worker shutdown is bounded and kills the process tree on timeout", 'bounded.CancelAfter(timeout)' in worker and 'TryKill(_process)' in worker)
check("Worker process remains separately tracked from in-process plugins", 'LoadedWorkers' in manager and 'OutOfProcessPluginSession' in manager)
check("PluginManager shuts down isolated workers within the shared budget", 'worker.Session.StopAsync(remaining, cancellationToken)' in manager)
check("Worker active count excludes exited processes", 'LoadedWorkers.Count(worker => worker.Session.IsAlive)' in manager)

# Worker revalidates untrusted request fields and all assembly loads.
check("Worker verifies plugin folder is exactly under plugin root", 'expectedFolder = Path.GetFullPath(Path.Combine(root, pluginId))' in worker and 'Plugin folder is outside the configured plugin root' in worker)
check("Worker verifies the exact per-plugin data directory", 'Path.Combine(appRoot, "PluginData", pluginId)' in worker and 'Plugin data directory is outside its assigned data root' in worker)
check("Worker validates relative DLL path and rejects traversal", 'TryResolveRelativeDll' in worker and 'part is "." or ".."' in worker)
check("Worker entry assembly is opened through handle guard", 'TryOpenFileHandleWithinDirectory(\n                    pluginFolder, entryAssembly' in worker)
check("Worker managed dependencies are opened through handle guard", 'TryOpenFileHandleWithinDirectory(\n                pluginFolder, safeRelative' in worker)
check("Worker enforces 128 MiB assembly/dependency cap", 'MaximumPluginAssemblyBytes = 128 * 1024 * 1024' in worker and 'length > MaximumPluginAssemblyBytes' in worker)
check("Worker verifies concrete IAetherPlugin entry type and public constructor", 'typeof(IAetherPlugin).IsAssignableFrom(type)' in worker and 'type.GetConstructor(Type.EmptyTypes) is not { IsPublic: true }' in worker)
check("Worker verifies plugin Id against manifest Id", 'plugin.Id, pluginId' in worker)
check("Worker initializes only after validating the start request", 'TryValidateRequest(request' in worker and 'await plugin.InitializeAsync' in worker)
check("Worker performs bounded plugin shutdown", 'ShutdownBoundedAsync(plugin, TimeSpan.FromSeconds(6))' in worker)

# Manager/UI diagnostics and per-worker logs.
check("Plugin manager starts isolated worker through the new mode branch", 'OutOfProcessPluginSession.StartAsync(' in manager and 'LoadedWorkers.Add' in manager)
check("Plugin manager UI displays execution mode", 'отдельный процесс' in window and 'внутри Aether' in window)
check("Worker logs are per-plugin to avoid host multi-process rotation collisions", 'AETHER_PLUGIN_WORKER_PLUGIN_ID' in worker and 'aether-plugin-' in logger)
check("Per-plugin log name only uses a validated bounded plugin ID", 'workerId.Length <= 64' in logger and 'workerId.All(ch =>' in logger)

# Executable regression evidence and test runner setup.
check("Regression harness registers bounded IPC protocol test", 'Plugin worker IPC uses bounded versioned frames' in regression)
check("Protocol regression tests roundtrip, oversized frame and truncated header", 'PluginWorkerProtocol.WriteAsync' in regression and 'MaximumFrameBytes + 1' in regression and 'EndOfStreamException' in regression)
check("Windows regression fixture asserts separate worker PID", 'WorkerProcessFixturePlugin' in regression and 'workerPid != Environment.ProcessId' in regression)
check("Windows regression fixture checks graceful plugin shutdown", 'shutdownMarker' in regression and 'ShutdownAllAsync().GetAwaiter().GetResult()' in regression)
check("Windows regression fixture detects and rejects a non-zero worker shutdown exit", 'WorkerProcessFailureFixturePlugin' in regression and 'failedStopWasReported' in regression and 'exited with code' in regression)
check("Regression runner supplies built Aether.exe only in test mode", 'AETHER_PLUGIN_WORKER_EXECUTABLE' in runner and 'src\\Aether\\bin\\' in runner)
check("Worker executable override validates Aether.exe and adjacent Aether.dll", 'Path.GetFileName(candidate).Equals("Aether.exe"' in worker and 'Path.Combine(Path.GetDirectoryName(candidate)!, "Aether.dll")' in worker)
check("Documentation explicitly says worker is not a sandbox", 'не является sandbox' in docs or 'не является sandbox' in plugin_docs)
check("Documentation records same-user privilege limitation", 'тот же Windows user token' in docs and 'restricted token/AppContainer' in docs)
check("Documentation records legacy compatibility and UI IPC limitation", 'inProcess' in docs and 'WPF' in docs)
check("Sample plugin opts into isolated mode", '"executionMode": "isolated"' in sample)

# XML and C# lexical structure.
for relative in (
    "src/Aether/Aether.csproj",
    "tests/Aether.RegressionTests/Aether.RegressionTests.csproj",
):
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
        "src/Aether/Plugins/PluginWorkerHost.cs",
        "src/Aether/Plugins/PluginManager.cs",
        "src/Aether/Plugins/PluginManifest.cs",
        "src/Aether/Plugins/PluginManagerWindow.cs",
        "src/Aether/App.xaml.cs",
        "src/Aether/Services/LogService.cs",
        "tests/Aether.RegressionTests/Program.cs",
    ):
        stack: list[str] = []
        mismatch = False
        for token_type, value in lex(read(relative), CSharpLexer()):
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
        check(f"C# lexical delimiters: {relative}", not mismatch and not stack)
except ImportError:
    check("Pygments C# lexer available", False)

manifest_path = ROOT / "STAGE-3.18.14-MANIFEST.txt"
manifest_ok = manifest_path.is_file()
manifest_count = 0
manifest_self_size_ok = False
later_overrides: dict[str, tuple[int, str]] = {}
later_manifest_paths = tuple([ROOT / f"STAGE-3.18.{stage}-MANIFEST.txt" for stage in range(15, 24)] + [ROOT / name for name in ("STAGE-3.19.0-MANIFEST.txt", "STAGE-3.19.1-MANIFEST.txt", "STAGE-3.20-MANIFEST.txt", "STAGE-3.21-MANIFEST.txt", "STAGE-3.21.1-MANIFEST.txt", "STAGE-3.21.2-MANIFEST.txt", "STAGE-3.22-MANIFEST.txt", "STAGE-3.23-MANIFEST.txt", "STAGE-3.24-MANIFEST.txt", "STAGE-3.24.1-MANIFEST.txt", "STAGE-3.25-MANIFEST.txt")])
# Keep historical Stage 3.18.14 checks meaningful while allowing intentional
# shared-file changes from all later incremental stages. Newest manifest wins.
for later_manifest_path in later_manifest_paths:
    if not later_manifest_path.is_file():
        continue
    for later_line in read(later_manifest_path.name).splitlines():
        later_fields = later_line.split("\t")
        if len(later_fields) == 3 and later_fields[1].endswith(" bytes"):
            try:
                later_overrides[later_fields[0]] = (int(later_fields[1][:-6]), later_fields[2].replace("SHA-256 ", "", 1))
            except ValueError:
                manifest_ok = False
if manifest_path.is_file():
    for line in read("STAGE-3.18.14-MANIFEST.txt").splitlines():
        fields = line.split("\t")
        if len(fields) != 3 or not fields[1].endswith(" bytes"):
            continue
        relative = fields[0]
        try:
            expected_size = int(fields[1][:-6])
            target = ROOT / relative
            if relative == "STAGE-3.18.14-MANIFEST.txt":
                manifest_self_size_ok = target.stat().st_size == expected_size and "SHA-256 omitted" in fields[2]
                continue
            payload = target.read_bytes()
            if relative in later_overrides:
                expected_size, expected_hash = later_overrides[relative]
            else:
                expected_hash = fields[2].replace("SHA-256 ", "", 1)
            manifest_ok = manifest_ok and len(payload) == expected_size and hashlib.sha256(payload).hexdigest() == expected_hash
            manifest_count += 1
        except (OSError, ValueError):
            manifest_ok = False
check("Stage 3.18.14 manifest matches every payload file with later Stage overrides through 3.25", manifest_ok and manifest_count >= 15 and all(path.is_file() for path in later_manifest_paths))
check("Stage 3.18.14 manifest records its final self-size", manifest_self_size_ok)

failed = 0
for label, passed in checks:
    print(("[PASS] " if passed else "[FAIL] ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
