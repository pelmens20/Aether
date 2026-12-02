#!/usr/bin/env python3
"""Stage 3.18.21 compile-error and nullable-warning regression checks."""
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parents[1]
checks = []
def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

def read(path: str) -> str:
    return (ROOT / path).read_text(encoding="utf-8-sig")

app = read("src/Aether/App.xaml.cs")
worker = read("src/Aether/Plugins/PluginWorkerHost.cs")
edit = read("src/Aether/Desktop/EditLibraryItemWindow.cs")
shell = read("src/Aether/Desktop/ShellWindow.xaml.cs")
health = read("src/Aether/Services/HealthCheckService.cs")
epic = read("src/Aether/Launcher/EpicScanner.cs")
static_runner = read("tests/Validate-Aether-Static.py")
workflow = read(".github/workflows/plugin-worker-environment.yml")

def check_exact(label: str, condition: bool) -> None:
    check(label, condition)

check_exact("Worker startup method returns Task rather than async void", "private async System.Threading.Tasks.Task RunPluginWorkerAsync" in app)
check_exact("Worker startup fire-and-forget call is now legal for Task", "_ = RunPluginWorkerAsync(commandLine[2]);" in app)
check_exact("Plugin worker imports the logging service namespace", "using Aether.Services;" in worker)
check_exact("Nullable edit path is normalized at the call site", 'AddLabeledTextBox(form, "Путь / EXE", dto.Path ?? string.Empty)' in edit)
check_exact("Nullable genre search is guarded", '(x.Genres ?? string.Empty).Contains(search, StringComparison.OrdinalIgnoreCase)' in shell)
check_exact("Health check safely reads nullable settings/library", 's?.Library?.Count ?? 0' in health)
check_exact("Epic catalog identity trims values only after validation", '.Select(x => x!.Trim())' in epic)
check_exact("Epic launch URI guards nullable catalog fields after identity validation", all(f'{name}!.Trim()' in epic for name in ("catalogNamespace", "catalogItemId", "appName")))
check_exact("Cumulative static gate includes Stage 3.18.21", '"tests/Validate-Aether-Stage31821.py"' in static_runner)
check_exact("Windows CI executes Stage 3.18.21 validator", "Run Stage 3.18.21 build regression validator" in workflow)

# Catch accidental reintroduction of the original compile-time void assignment.
check_exact("No discard assignment remains on async-void worker entry point", not re.search(r'async\s+void\s+RunPluginWorkerAsync', app))

failed = 0
for label, passed in checks:
    print(("PASS | " if passed else "FAIL | ") + label)
    failed += not passed
print(f"RESULT: {len(checks)-failed}/{len(checks)} PASS")
sys.exit(1 if failed else 0)
