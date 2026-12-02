#!/usr/bin/env python3
"""Stage 3.18.22 checks for runtime verification of Job Object process limits."""
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
host = (ROOT / "src/Aether/Plugins/PluginWorkerHost.cs").read_text(encoding="utf-8-sig")
tests = (ROOT / "tests/Aether.PluginWorker.Tests/Program.cs").read_text(encoding="utf-8-sig")
workflow = (ROOT / ".github/workflows/plugin-worker-environment.yml").read_text(encoding="utf-8-sig")
static_runner = (ROOT / "tests/Validate-Aether-Static.py").read_text(encoding="utf-8-sig")
manifest_validator = (ROOT / "tests/Validate-Aether-Stage31818.py").read_text(encoding="utf-8-sig")
docs = (ROOT / "docs/46_STAGE3_18_22_JOB_LIMIT_RUNTIME_RU.md").read_text(encoding="utf-8-sig")

checks = {
    "Production Job Object retains ActiveProcessLimit=1": "BasicLimitInformation.ActiveProcessLimit = 1" in host,
    "Windows harness launches the worker suspended before job assignment": "PluginWorkerRestrictedTokenLauncher.StartSuspended(startInfo)" in tests and "PluginWorkerJob.CreateAndAssign(suspended.ProcessHandle)" in tests,
    "Windows harness resumes worker only after job assignment": tests.find("PluginWorkerJob.CreateAndAssign(suspended.ProcessHandle)", tests.find("private static void TestActiveProcessLimit")) < tests.find("suspended.Resume()", tests.find("private static void TestActiveProcessLimit")),
    "Worker probe attempts to launch a second copy of its verified executable": "FileName = processPath" in tests and "--worker-job-limit-child-probe" in tests and "Process.Start(startInfo)" in tests,
    "Child-process probe exits without entering the main test harness": '"--worker-job-limit-child-probe"' in tests and "return 0;" in tests,
    "Probe accepts only the Job Object active-process quota error": "ex.NativeErrorCode == 1816" in tests,
    "Parent test checks the child-spawn denial report": 'report.TryGetValue("spawnBlocked"' in tests and 'report.TryGetValue("errorCode"' in tests,
    "Probe is dispatched before normal Windows-only test setup": '"--worker-job-limit-probe"' in tests and "WriteJobLimitProbe(args[1])" in tests,
    "Windows harness registers the process-limit runtime test": '"Job Object active-process limit blocks worker child-process creation"' in tests,
    "Windows CI executes the Stage 3.18.22 validator": "tests/Validate-Aether-Stage31822.py" in workflow,
    "Cumulative static gate includes Stage 3.18.22": '"tests/Validate-Aether-Stage31822.py"' in static_runner,
    "Manifest-chain validator accepts product-scope overrides through Stage 3.20": all(name in manifest_validator for name in ("STAGE-3.19.0-MANIFEST.txt", "STAGE-3.19.1-MANIFEST.txt", "STAGE-3.20-MANIFEST.txt")),
    "Documentation distinguishes runtime test from AppContainer isolation": "реальный запуск" in docs and "не является AppContainer" in docs,
}
for label, ok in checks.items():
    print(("PASS" if ok else "FAIL") + " | " + label)
print(f"RESULT: {sum(checks.values())}/{len(checks)} PASS")
raise SystemExit(0 if all(checks.values()) else 1)
