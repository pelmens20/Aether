#!/usr/bin/env python3
"""Stage 3.18.20 static checks for strict worker process-tree containment."""
from pathlib import Path
ROOT = Path(__file__).resolve().parents[1]
host = (ROOT / "src/Aether/Plugins/PluginWorkerHost.cs").read_text(encoding="utf-8-sig")
tests = (ROOT / "tests/Aether.PluginWorker.Tests/Program.cs").read_text(encoding="utf-8-sig")
docs = (ROOT / "docs/44_STAGE3_18_20_JOB_PROCESS_CONTAINMENT_RU.md").read_text(encoding="utf-8-sig")
checks = {
    "Job Object enables active process limit": "ActiveProcessLimit | ProcessMemoryLimit" in host or "ProcessMemoryLimit | ActiveProcessLimit" in host,
    "Job Object permits only the worker process": "BasicLimitInformation.ActiveProcessLimit = 1" in host,
    "Worker remains suspended until Job Object assignment": host.find("PluginWorkerJob.CreateAndAssign(suspendedWorker.ProcessHandle)") < host.find("process = suspendedWorker.Resume()"),
    "Job Object retains kill-on-close": "KillOnJobClose | ProcessMemoryLimit | ActiveProcessLimit" in host or "KillOnJobClose | ActiveProcessLimit | ProcessMemoryLimit" in host,
    "Job Object retains 1 GiB process memory ceiling": "MaximumWorkerMemoryBytes = 1024U * 1024U * 1024U" in host and "information.ProcessMemoryLimit = new UIntPtr(MaximumWorkerMemoryBytes)" in host,
    "Documentation describes child-process denial": "дочерние процессы" in docs and "ActiveProcessLimit" in docs,
    "Documentation states this is not AppContainer": "не является AppContainer" in docs,
    "Windows test project remains configured": "net8.0-windows10.0.19041.0" in (ROOT / "tests/Aether.PluginWorker.Tests/Aether.PluginWorker.Tests.csproj").read_text(encoding="utf-8-sig"),
}
for name, passed in checks.items():
    print(("PASS" if passed else "FAIL") + " | " + name)
print(f"RESULT: {sum(checks.values())}/{len(checks)} PASS")
raise SystemExit(0 if all(checks.values()) else 1)
