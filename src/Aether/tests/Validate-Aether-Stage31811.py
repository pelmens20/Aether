from pathlib import Path
import sys
import xml.etree.ElementTree as ET
import yaml
from pygments import lex
from pygments.lexers import CSharpLexer
from pygments.token import Error

ROOT = Path(__file__).resolve().parents[1]
LAUNCH = (ROOT / "Launcher/ProcessLaunchService.cs").read_text(encoding="utf-8-sig")
SHELL = (ROOT / "Desktop/ShellWindow.xaml.cs").read_text(encoding="utf-8-sig")
APP_LAUNCHER = (ROOT / "Integrations/AppLauncher.cs").read_text(encoding="utf-8-sig")
MUSIC_LAUNCHER = (ROOT / "Integrations/Music/MusicWidgetService.cs").read_text(encoding="utf-8-sig")
GUARD = (ROOT / "Launcher/AdditionalStoreHandleGuard.cs").read_text(encoding="utf-8-sig")
TESTS = (ROOT / "tests/Aether.ScannerIntegration.Tests/Program.cs").read_text(encoding="utf-8-sig")
WORKFLOW_PATH = ROOT / ".github/workflows/additional-store-guarded-pipeline.yml"
WORKFLOW = WORKFLOW_PATH.read_text(encoding="utf-8-sig")
APP_PROJECT = ROOT / "Aether.csproj"
TEST_PROJECT = ROOT / "tests/Aether.ScannerIntegration.Tests/Aether.ScannerIntegration.Tests.csproj"

checks = {
    "guarded launch API exists": "TryStartGuardedExecutable(" in LAUNCH,
    "guarded launch uses the existing PE and handle validation helper": "TryOpenExecutableWithinDirectory(" in LAUNCH,
    "guarded lease remains in scope around the process starter": LAUNCH.index("using (executableLease)") < LAUNCH.index("process = processStarter(startInfo)"),
    "process start mode is explicitly selected and defaults to direct CreateProcess": "UseShellExecute = useShellExecute" in LAUNCH and "bool useShellExecute = false" in LAUNCH,
    "guarded launch rejects non-absolute executable paths": "Path.IsPathFullyQualified(executablePath)" in LAUNCH,
    "guarded launch accepts only .exe targets": 'Path.GetExtension(executablePath).Equals(".exe"' in LAUNCH,
    "guarded launch verifies the normalized target equals the leased file": "executableLease.FullPath, normalizedPath" in LAUNCH,
    "process start configuration cannot replace the guarded target": "startInfo.FileName, executableLease.FullPath" in LAUNCH,
    "process start configuration cannot change the selected shell/elevation mode": "startInfo.UseShellExecute != useShellExecute" in LAUNCH,
    "CreateProcess is invoked before the guarded lease is disposed": LAUNCH.index("process = processStarter(startInfo)") < LAUNCH.index("public static bool IsValidSteamLaunchUri"),
    "legacy ProcessLaunchService routes direct EXE targets through the guarded launcher": "TryStartGuardedExecutable(item.Path" in LAUNCH,
    "legacy URI launches remain supported and honor LaunchViaUri": "item.LaunchViaUri && !string.IsNullOrWhiteSpace(item.LaunchUri)" in LAUNCH and "IsValidSteamLaunchUri" in LAUNCH,
    "WPF library launch uses guarded EXE startup and preserves shell elevation behavior": "ProcessLaunchService.TryStartGuardedExecutable(" in SHELL and "useShellExecute: true" in SHELL,
    'WPF direct EXE branch no longer probes File.Exists before guarded open': 'if (Path.GetExtension(launchPath).Equals(".exe"' in SHELL,
    "WPF shell-association fallback remains available for non-EXE targets": "Preserve shell associations for shortcuts and non-EXE targets" in SHELL,
    "WPF launch failure reports guarded-launch rejection": "Безопасный запуск отклонён" in SHELL,
    "AppLauncher routes discovered EXEs through guarded direct launch": "ProcessLaunchService.TryStartGuardedExecutable(" in APP_LAUNCHER,
    "AppLauncher passes structured arguments without manual quoting and uses direct process mode": "startInfo.ArgumentList.Add(argument)" in LAUNCH and "IReadOnlyList<string> arguments" in LAUNCH and "UseShellExecute = useShellExecute" in LAUNCH,
    "AppLauncher disposes the returned managed process handle": "guardedProcess?.Dispose()" in APP_LAUNCHER,
    "Music controller EXE also uses the guarded direct launcher": "ProcessLaunchService.TryStartGuardedExecutable(" in MUSIC_LAUNCHER,
    'Music controller passes its background/theme arguments as structured values': 'new[] { "--background", "--aether-theme=" + theme }' in MUSIC_LAUNCHER,
    "Windows test invokes the real direct and ShellExecute starters while the file lease is active": "TryStartGuardedExecutableCore" in TESTS and "return Process.Start(startInfo);" in TESTS and "shellTarget" in TESTS,
    "Windows test protects shell/UAC launch mode from path replacement": "The WPF compatibility launch path must preserve shell/UAC execution mode" in TESTS and "ShellExecute was invoked without the guarded executable path being pinned" in TESTS,
    "Windows test confirms the executable cannot be opened for writing during CreateProcess": "writeWasBlocked" in TESTS and "FileAccess.Write" in TESTS,
    "Windows test confirms the executable cannot be renamed during CreateProcess": "renameWasBlocked" in TESTS and "File.Move(target, movedTarget)" in TESTS,
    'Windows test rejects a process-start configuration that changes the validated image path': "bypassStarterCalled" in TESTS and 'target + ".unvalidated"' in TESTS,
    "Windows launch fixture captures child output and checks completion/exit code": "RedirectStandardOutput = true" in TESTS and "WaitForExit(15_000)" in TESTS and "launched.ExitCode == 0" in TESTS,
    'Windows test uses a trusted system PE fixture copied to an isolated directory': 'Environment.SystemDirectory, "whoami.exe"' in TESTS and "File.Copy(systemExecutable, target)" in TESTS,
    'friend test assembly can exercise the internal starter seam': 'InternalsVisibleTo("Aether.ScannerIntegration.Tests")' in (ROOT / "Properties/AssemblyInfo.cs").read_text(encoding="utf-8"),
    "application project excludes test harness sources": 'Compile Remove="tests/**/*.cs"' in APP_PROJECT.read_text(encoding="utf-8"),
    "scanner integration test project references the WPF app": '<ProjectReference Include="../../Aether.csproj" />' in TEST_PROJECT.read_text(encoding="utf-8"),
    "Windows CI tracks process launch service changes": "Launcher/ProcessLaunchService.cs" in WORKFLOW,
    "Windows CI tracks AppLauncher changes": "Integrations/AppLauncher.cs" in WORKFLOW,
    "Windows CI tracks music-controller launcher changes": "Integrations/Music/MusicWidgetService.cs" in WORKFLOW,
    "Windows CI tracks WPF launch caller changes": "Desktop/ShellWindow.xaml.cs" in WORKFLOW,
    "Windows CI runs the updated launch integration harness": "Run-Aether-ScannerIntegrationTests.ps1" in WORKFLOW,
    "Windows CI runs the stage 3.18.11 static validator": "Validate-Aether-Stage31811.py" in WORKFLOW,
}

try:
    ET.parse(APP_PROJECT)
    ET.parse(TEST_PROJECT)
    checks["Application and scanner integration project XML parse"] = True
except Exception as exc:
    checks["Application and scanner integration project XML parse"] = False
    print(f"[DETAIL] Project XML parse error: {exc}")

try:
    workflow = yaml.safe_load(WORKFLOW)
    checks["GitHub Actions workflow YAML parses"] = isinstance(workflow, dict) and "jobs" in workflow
except Exception as exc:
    checks["GitHub Actions workflow YAML parses"] = False
    print(f"[DETAIL] Workflow YAML parse error: {exc}")

csharp_files = [ROOT / "Launcher/ProcessLaunchService.cs", ROOT / "Desktop/ShellWindow.xaml.cs",
                ROOT / "Integrations/AppLauncher.cs", ROOT / "Integrations/Music/MusicWidgetService.cs",
                ROOT / "tests/Aether.ScannerIntegration.Tests/Program.cs"]
lexical_errors = []
for source_path in csharp_files:
    for token_type, value in lex(source_path.read_text(encoding="utf-8-sig"), CSharpLexer()):
        if token_type in Error:
            lexical_errors.append(f"{source_path.relative_to(ROOT)}: {value!r}")
checks["Changed C# files pass Pygments lexical error scan"] = not lexical_errors
if lexical_errors:
    print("[DETAIL] " + "; ".join(lexical_errors[:10]))

failed = 0
for name, passed in checks.items():
    print(f"[{ 'PASS' if passed else 'FAIL' }] {name}")
    failed += not passed
print(f"RESULT: {len(checks) - failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
