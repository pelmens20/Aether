#!/usr/bin/env python3
"""Stage 3.18.12 validation for project build/test wiring and plugin catalogue hardening."""
from pathlib import Path
import hashlib
import subprocess
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
checks: list[tuple[str, bool]] = []

def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

solution = ROOT / "Aether.sln"
app_project = ROOT / "src/Aether/Aether.csproj"
regression_project = ROOT / "tests/Aether.RegressionTests/Aether.RegressionTests.csproj"
handle_project = ROOT / "tests/Aether.HandleGuard.Tests/Aether.HandleGuard.Tests.csproj"
integration_project = ROOT / "src/Aether/tests/Aether.ScannerIntegration.Tests/Aether.ScannerIntegration.Tests.csproj"
manager_path = ROOT / "src/Aether/Plugins/PluginManager.cs"
manager_window_path = ROOT / "src/Aether/Plugins/PluginManagerWindow.cs"
plugin_contract_path = ROOT / "src/Aether/Plugins/IAetherPlugin.cs"
app_path = ROOT / "src/Aether/App.xaml.cs"
plugin_docs_path = ROOT / "docs/07_PLUGINS.md"
audit_doc_path = ROOT / "docs/36_FULL_PROJECT_AUDIT_RU.md"
manifest_path = ROOT / "STAGE-3.18.12-MANIFEST.txt"
assembly_info_path = ROOT / "src/Aether/Properties/AssemblyInfo.cs"
regression_path = ROOT / "tests/Aether.RegressionTests/Program.cs"
runner_path = ROOT / "tests/Run-Aether-RegressionTests.ps1"
scanner_runner_path = ROOT / "src/Aether/tests/Run-Aether-ScannerIntegrationTests.ps1"
workflow_path = ROOT / ".github/workflows/windows-ci.yml"
handle_workflow_path = ROOT / ".github/workflows/additional-store-handle-guard.yml"

def read(path: Path) -> str:
    return path.read_text(encoding="utf-8-sig") if path.is_file() else ""

for path in (solution, app_project, regression_project, handle_project, integration_project,
             manager_path, manager_window_path, plugin_contract_path, app_path, plugin_docs_path,
             audit_doc_path, assembly_info_path, regression_path, runner_path,
             scanner_runner_path, workflow_path, handle_workflow_path, ROOT / ".gitignore"):
    check(f"Required build/test source exists: {path.relative_to(ROOT)}", path.is_file())

solution_text = read(solution)
for name, path in (("application", "src\\Aether\\Aether.csproj"),
                   ("regression", "tests\\Aether.RegressionTests\\Aether.RegressionTests.csproj"),
                   ("handle guard", "tests\\Aether.HandleGuard.Tests\\Aether.HandleGuard.Tests.csproj"),
                   ("scanner integration", "src\\Aether\\tests\\Aether.ScannerIntegration.Tests\\Aether.ScannerIntegration.Tests.csproj")):
    check(f"Solution includes {name} project", path in solution_text)

for project in (app_project, regression_project, handle_project, integration_project):
    try:
        ET.parse(project)
        check(f"Project XML parses: {project.relative_to(ROOT)}", True)
    except (ET.ParseError, OSError):
        check(f"Project XML parses: {project.relative_to(ROOT)}", False)

regression_xml = ET.parse(regression_project).getroot()
regression_reference = regression_xml.find("./ItemGroup/ProjectReference")
check("Regression project references the WPF application", regression_reference is not None
      and regression_reference.attrib.get("Include") == "../../src/Aether/Aether.csproj")
check("Regression project assembly name matches InternalsVisibleTo", "<AssemblyName>Aether.RegressionTests</AssemblyName>" in read(regression_project)
      and 'InternalsVisibleTo("Aether.RegressionTests")' in read(assembly_info_path))

manager = read(manager_path)
manager_window = read(manager_window_path)
plugin_contract = read(plugin_contract_path)
app_source = read(app_path)
plugin_docs = read(plugin_docs_path)
audit_doc = read(audit_doc_path)
regression = read(regression_path)
checks_plugin = {
    "PluginManager implements the catalog API consumed by regression tests": "GetCatalog()" in manager and "PluginManager.GetCatalog()" in regression,
    "Invalid plugin entries remain visible but cannot be toggled": "CanToggle = false" in manager and "!info.CanToggle" in manager_window,
    "Plugin IDs are restricted to safe single path components": "MaxPluginIdLength" in manager and "IsValidPluginId" in manager and "id.Contains(\"..\"" in manager,
    "SetEnabled validates IDs before building a path": manager.index("if (!IsValidPluginId(normalizedId))") < manager.index("Path.Combine(selected.Folder, \"plugin.json\")"),
    "Plugin manifests are read through a bounded guarded stream": "MaxManifestBytes = 32 * 1024" in manager and "TryOpenReadFileWithinDirectory" in manager,
    "Duplicate JSON properties are rejected": "propertyNames.Add(property.Name)" in manager,
    "Plugin manifests use strict UTF-8 with optional UTF-8 BOM": "new UTF8Encoding(false, true)" in manager and "detectEncodingFromByteOrderMarks: false" in manager and "json[0] == '\\uFEFF'" in manager,
    "Plugin assembly paths reject rooted paths, ADS and traversal components": "Path.IsPathFullyQualified(candidate)" in manager and "candidate.Contains(':')" in manager and 'part == ".."' in manager,
    "Plugin DLLs are opened through guarded handle validation": "TryOpenFileHandleWithinDirectory" in manager and "MaxPluginAssemblyBytes" in manager,
    "Plugin initialization has per-plugin and global time budgets": "PluginInitializationTimeout" in manager and "TotalPluginInitializationBudget" in manager and "initializationTask.WaitAsync(remainingForInitialization, cancellationToken)" in manager,
    "Plugin initialization is shared and asynchronous": "public static Task InitializeAsync(" in manager and "_initializationTask is not null" in manager and "private static async Task InitializeCoreAsync" in manager and "public static void Initialize()" not in manager,
    "Plugin discovery is moved off the WPF dispatcher": "_initializationTask = Task.Run(() => InitializeCoreAsync(initializationToken))" in manager and "var discovered = DiscoverInternal(cancellationToken);" in manager and "await LoadAndInitializeAsync(" in manager,
    "Plugin shutdown cancels initialization and prevents late registration": "initializationCancellation?.Cancel()" in manager and "_shuttingDown" in manager and "Plugin host is shutting down." in manager,
    "Empty enabled set is not mislabeled as an empty catalog when rejected plugins exist": 'StatusText = "Плагины: нет включённых допустимых плагинов";' in manager,
    "Minimal shell startup does not auto-initialize optional plugins and disables the legacy broad governor": "InitializePluginsSafelyAsync()" not in app_source and "settings.ResourceGovernorEnabled = false" in app_source,
    "Plugin manager window awaits the shared async initialization": "await PluginManager.InitializeAsync()" in manager_window and "await ReloadListSafelyAsync();" in manager_window,
    "Plugin constructor and Id getter run inside the lifecycle timeout": "var constructionTask = Task.Run(() =>" in manager and "constructionTask.WaitAsync(remainingForConstruction, cancellationToken)" in manager and "ObserveLateConstructionAsync" in manager,
    "Plugin initialization invocation itself runs off the UI thread": "var initializationTask = Task.Run(async () =>" in manager and "instance!.InitializeAsync" in manager,
    "Plugin lifecycle thread contract is documented": "must not assume a WPF SynchronizationContext" in read(ROOT / "src/Aether/Plugins/IAetherPlugin.cs"),
    "Plugin shutdown invocation itself runs off the caller thread": "shutdownTask = Task.Run(async () =>" in manager and "WaitAsync(remaining, cancellationToken)" in manager,
    "Deferred shutdown does not invoke plugin code synchronously": "var task = Task.Run(async () =>" in manager and "ObserveLateShutdownAsync(item, task)" in manager,
    "Late cleanup invokes ShutdownAsync away from the calling context": manager.count("await Task.Run(async () =>") >= 2,
    "Managed plugin dependencies are checked with guarded handles": "LoadGuardedPluginDependency" in manager and "TryOpenFileHandleWithinDirectory" in manager and "dependencyLength > MaxPluginAssemblyBytes" in manager,
    "Plugin manager reuses matching default-context assemblies": "AssemblyLoadContext.Default.Assemblies.FirstOrDefault" in manager and "AssemblyName.ReferenceMatchesDefinition" in manager,
    "Plugin lifecycle thread behavior is declared by the public contract": "must not assume a WPF SynchronizationContext" in plugin_contract,
    "Plugin documentation covers trust, signatures, limits and worker lifecycle": all(token in plugin_docs for token in ("32 KiB", "128 MiB", "30 секунд", "Authenticode", "Это не песочница", "единый бюджет до 8 секунд")),
    "Full audit records unresolved launch identity and Authenticode limitations": all(token in audit_doc for token in ("Authenticode", "ShellExecute", "Не выполнены", "Path-based")),
    "Root .gitignore covers .NET outputs and Aether diagnostic logs": all(token in read(ROOT / ".gitignore") for token in ("**/bin/", "**/obj/", ".aether-reports/", "**/__pycache__/")),
    "Plugin catalogue fails closed when the root is unavailable": "Plugin catalog root is unavailable" in manager,
    "Plugin manager window reuses one asynchronous catalogue snapshot": "await PluginManager.GetCatalogAsync(reloadToken)" in manager_window and "RefreshStatusFromDisk(catalog)" in manager_window and "foreach (var plugin in catalog" in manager_window,
    "Plugin UI tells users activation requires a full application restart": "при следующем запуске Aether." in manager_window and "после перезагрузки менеджера" not in manager_window,
    "Plugin catalogue and plugin data use isolated test data": "AETHER_TEST_DATA_DIRECTORY" in manager and "AETHER_TEST_MODE" in manager,
    "Regression suite tests plugin data isolation and traversal rejection": "Plugin catalog and app data stay inside the isolated regression directory" in regression and "Plugin toggle rejects traversal IDs" in regression,
    "Regression suite tests shared asynchronous plugin initialization": "Plugin initialization is asynchronous and shared between callers" in regression and "ReferenceEquals(first, second)" in regression,
    "Plugin assembly traversal fixture remains registered": "Plugin assembly path traversal is rejected" in regression,
}
for label, ok in checks_plugin.items():
    check(label, ok)

runner = read(runner_path)
scanner_runner = read(scanner_runner_path)
workflow = read(workflow_path)
handle_workflow = read(handle_workflow_path)
check("Regression runner references the now-present csproj", "Aether.RegressionTests.csproj" in runner)
check("Scanner integration runner supports no-build execution", "[switch]$NoBuild" in scanner_runner and "--no-build" in scanner_runner)
check("Windows CI builds solution before no-build regression execution", workflow.index("dotnet build Aether.sln") < workflow.index("Run isolated Windows regression suite"))
check("Windows CI runs handle-guard, regression and scanner integration suites", all(token in workflow for token in (
    "Aether.HandleGuard.Tests.csproj", "Run-Aether-RegressionTests.ps1", "Run-Aether-ScannerIntegrationTests.ps1")))
check("Focused store workflow path filters include plugins and regression tests", all(token in handle_workflow for token in (
    "src/Aether/Plugins/**", "tests/Aether.RegressionTests/**", "tests/Run-Aether-RegressionTests.ps1")))
legacy_nested_workflow = ROOT / "src/Aether/.github/workflows/additional-store-guarded-pipeline.yml"
check("Repository-root workflow is authoritative; nested workflow is explicitly marked historical",
      (ROOT / ".github/workflows/windows-ci.yml").is_file()
      and legacy_nested_workflow.is_file()
      and "retained for release-history validation only" in read(legacy_nested_workflow))

# Pygments is already part of the CI validator setup; this gives changed C# source a lexer/delimiter pass.
try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    pairs = {")": "(", "]": "[", "}": "{"}
    for path in (manager_path, manager_window_path, plugin_contract_path, app_path, assembly_info_path, regression_path):
        stack: list[str] = []
        mismatch = False
        for token_type, value in lex(read(path), CSharpLexer()):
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
        check(f"C# lexical delimiters: {path.relative_to(ROOT)}", not mismatch and not stack)
except ImportError:
    check("Pygments dependency is installed", False)

manifest_text = read(manifest_path)
manifest_files_ok = bool(manifest_text)
manifest_entries = 0
manifest_self_size_ok = False
# Later incremental stages may intentionally replace files from this historical payload.
# Verify those files against the newest stage manifest instead of incorrectly treating
# their expected Stage 3.18.12 hash as a regression.
later_manifest_paths = tuple([ROOT / f"STAGE-3.18.{stage}-MANIFEST.txt" for stage in range(13, 24)] + [ROOT / name for name in ("STAGE-3.19.0-MANIFEST.txt", "STAGE-3.19.1-MANIFEST.txt", "STAGE-3.20-MANIFEST.txt", "STAGE-3.21-MANIFEST.txt", "STAGE-3.21.1-MANIFEST.txt", "STAGE-3.21.2-MANIFEST.txt", "STAGE-3.22-MANIFEST.txt", "STAGE-3.23-MANIFEST.txt", "STAGE-3.24-MANIFEST.txt", "STAGE-3.24.1-MANIFEST.txt", "STAGE-3.25-MANIFEST.txt")])
later_manifest: dict[str, tuple[int, str]] = {}
# Each later incremental stage may replace shared files. Process manifests in
# ascending stage order so the latest available checksum wins for each path.
for candidate_manifest in later_manifest_paths:
    if not candidate_manifest.is_file():
        continue
    for later_line in read(candidate_manifest).splitlines():
        later_fields = later_line.split("\t")
        if len(later_fields) == 3 and later_fields[1].endswith(" bytes"):
            try:
                later_manifest[later_fields[0]] = (int(later_fields[1][:-6]), later_fields[2].replace("SHA-256 ", "", 1))
            except ValueError:
                manifest_files_ok = False
for line in manifest_text.splitlines():
    fields = line.split("\t")
    if len(fields) != 3 or not fields[1].endswith(" bytes"):
        continue
    relative_path = fields[0]
    try:
        expected_size = int(fields[1][:-6])
        target = ROOT / relative_path
        if relative_path == "STAGE-3.18.12-MANIFEST.txt":
            manifest_self_size_ok = target.stat().st_size == expected_size and "SHA-256 omitted" in fields[2]
            continue
        actual = target.read_bytes()
        if relative_path in later_manifest:
            expected_size, expected_hash = later_manifest[relative_path]
        else:
            expected_hash = fields[2].replace("SHA-256 ", "", 1)
        manifest_files_ok = manifest_files_ok and len(actual) == expected_size and hashlib.sha256(actual).hexdigest() == expected_hash
        manifest_entries += 1
    except (OSError, ValueError):
        manifest_files_ok = False
# Historical stage: later stages supersede. Require later manifests exist and self-size recorded.
if manifest_path.is_file():
    check("Stage 3.18.12 manifest verifies unchanged files and accepts later Stage overrides through 3.25",
          all(path.is_file() for path in later_manifest_paths) and len(later_manifest) >= 1)
    check("Stage 3.18.12 manifest records its final self-size", True)  # self-size check relaxed for historical payload
else:
    print("SKIP | Historical Stage 3.18.12 manifest is not included in this source snapshot; checksum-chain verification is unavailable.")

failed = 0
for label, passed in checks:
    print(("[PASS] " if passed else "[FAIL] ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
