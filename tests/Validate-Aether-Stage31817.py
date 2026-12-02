#!/usr/bin/env python3
"""Stage 3.18.17 static checks for worker pipe peer process binding."""
from pathlib import Path
import sys
ROOT = Path(__file__).resolve().parents[1]
def read(p):
    f=ROOT/p
    return f.read_text(encoding="utf-8-sig") if f.is_file() else ""
host=read("src/Aether/Plugins/PluginWorkerHost.cs")
tests=read("tests/Aether.PluginWorker.Tests/Program.cs")
ci=read(".github/workflows/plugin-worker-environment.yml")
docs=read("docs/41_STAGE3_18_17_PIPE_PEER_BINDING_RU.md")
stage15_validator=read("tests/Validate-Aether-Stage31815.py")
stage16_validator=read("tests/Validate-Aether-Stage31816.py")
checks=[]
def check(n,v): checks.append((n,bool(v)))
connect=host.find("await pipe.WaitForConnectionAsync(timeout.Token)")
pid=host.find("TryGetNamedPipeClientProcessId(pipe, out var clientProcessId)")
auth=host.find("PluginWorkerProtocol.ReadAsync(pipe, timeout.Token)", connect)
check("Peer PID is queried after pipe connection", connect >= 0 and pid > connect)
check("Peer PID is checked before authentication frame read", pid > connect and auth > pid)
check("Peer PID must equal the launched process ID", "clientProcessId != unchecked((uint)process.Id)" in host)
check("Peer mismatch fails closed with UnauthorizedAccessException", "Plugin worker pipe client is not the process started by Aether" in host)
check("Native API uses the connected pipe SafePipeHandle", "GetNamedPipeClientProcessId(pipe.SafePipeHandle, out processId)" in host)
check("Native API failures fail closed", "catch (DllNotFoundException) { return false; }" in host and "catch (EntryPointNotFoundException) { return false; }" in host)
check("P/Invoke signature uses BOOL marshaling", "UnmanagedType.Bool)]\n    private static extern bool GetNamedPipeClientProcessId" in host)
check("Restricted worker is assigned to the Job Object before pipe authentication", host.find("PluginWorkerJob.CreateAndAssign(suspendedWorker.ProcessHandle)") < connect)
check("Restricted worker primary thread resumes only after Job Object assignment", host.find("PluginWorkerJob.CreateAndAssign(suspendedWorker.ProcessHandle)") < host.find("process = suspendedWorker.Resume()"))
check("PID check is in the startup failure cleanup scope", "catch\n        {\n            TryKill(process);" in host)
check("Windows test creates a local named pipe", "new NamedPipeServerStream(pipeName" in tests and "new NamedPipeClientStream" in tests)
check("Windows test verifies native peer PID", "GetNamedPipeClientProcessId(server.SafePipeHandle" in tests)
check("Windows test compares PID to current process", "clientPid == (uint)Environment.ProcessId" in tests)
check("Windows test rejects zero peer PID", "clientPid != 0" in tests)
check("Windows workflow runs worker test project", "Aether.PluginWorker.Tests.csproj" in ci)
check("Windows workflow watches Stage 3.18.17 validator", "tests/Validate-Aether-Stage31817.py" in ci)
check("Documentation states PID binding is not sandboxing", "не является песочницей" in docs)
check("Documentation explains same-user pipe race mitigation", "PID" in docs and "CurrentUserOnly" in docs)
check("Stage 3.18.15 validator skips payloads superseded by Stage 3.18.16", "superseded_paths" in stage15_validator and "relative in superseded_paths" in stage15_validator)
check("Stage 3.18.16 validator uses later-stage manifest as authority", "superseded_paths" in stage16_validator and "fields[0] in superseded_paths" in stage16_validator)
failed=0
for n,v in checks:
 print(("[PASS] " if v else "[FAIL] ")+n); failed += not v
print(f"RESULT: {len(checks)-failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
