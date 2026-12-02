#!/usr/bin/env python3
"""Stage 3.18.13 validation for asynchronous plugin catalogue UI paths."""
from pathlib import Path
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
MANAGER_PATH = ROOT / "src/Aether/Plugins/PluginManager.cs"
WINDOW_PATH = ROOT / "src/Aether/Plugins/PluginManagerWindow.cs"
REGRESSION_PATH = ROOT / "tests/Aether.RegressionTests/Program.cs"
PROJECT_PATH = ROOT / "src/Aether/Aether.csproj"
DOC_PATH = ROOT / "docs/37_STAGE3_18_13_ASYNC_PLUGIN_UI_RU.md"

checks: list[tuple[str, bool]] = []

def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

def read(path: Path) -> str:
    return path.read_text(encoding="utf-8-sig") if path.is_file() else ""

manager = read(MANAGER_PATH)
window = read(WINDOW_PATH)
regression = read(REGRESSION_PATH)

check("Async catalogue API exists", "public static Task<IReadOnlyList<PluginInfo>> GetCatalogAsync(" in manager)
check("Async catalogue runs off caller dispatcher", "return Task.Run<IReadOnlyList<PluginInfo>>(" in manager)
check("Catalogue cancellation token is passed into guarded native enumeration", "root, MaxPluginFolders, cancellationToken," in manager)
build_catalog = manager[manager.index("private static List<PluginInfo> BuildCatalog("):manager.index("private static bool TryReadManifest(")]
check("Catalogue checks cancellation before touching the plugin root", build_catalog.index("cancellationToken.ThrowIfCancellationRequested();") < build_catalog.index("root = PluginDirectory;"))
check("Catalogue cancellation is checked between folder entries", "foreach (var entry in entries.Where(item => item.IsDirectory)" in manager and "cancellationToken.ThrowIfCancellationRequested();" in manager[manager.index("foreach (var entry in entries.Where(item => item.IsDirectory)"):])
check("Bounded manifest read checks cancellation after read", "var json = reader.ReadToEnd();\n                cancellationToken.ThrowIfCancellationRequested();" in manager)
check("Async toggle API runs update off dispatcher", "public static Task<bool> SetEnabledAsync(" in manager and "Task.Run(() => SetEnabledCore(pluginId, enabled, cancellationToken), cancellationToken)" in manager)
check("Async toggle validates catalog with cancellation", "BuildCatalog(validPlugins: null, cancellationToken: cancellationToken)" in manager)
check("Toggle observes cancellation before atomic commit", manager.index("cancellationToken.ThrowIfCancellationRequested();", manager.index("private static bool SetEnabledCore")) < manager.index("File.Move(temporaryPath, manifestPath, overwrite: true)"))
check("Legacy sync API remains for compatibility", "public static IReadOnlyList<PluginInfo> GetCatalog()" in manager and "public static void SetEnabled(string pluginId, bool enabled)" in manager)

check("Plugin window uses async catalogue API", "await PluginManager.GetCatalogAsync(reloadToken)" in window)
check("Plugin window does not call synchronous GetCatalog", "PluginManager.GetCatalog()" not in window)
check("Plugin window uses async toggle API", "await PluginManager.SetEnabledAsync(info.Id, next, token)" in window)
check("Plugin window does not call synchronous SetEnabled", "PluginManager.SetEnabled(" not in window)
check("Refresh button awaits async reload", "_refreshButton.Click += async (_, _) => await ReloadListSafelyAsync();" in window)
check("Window close cancels pending work", "Closed += (_, _) =>" in window and "_windowLifetime.Cancel()" in window)
check("Window does not start a late catalogue refresh after initialization completes post-close", "await PluginManager.InitializeAsync();\n                if (!IsLoaded || _windowToken.IsCancellationRequested) return;\n                await ReloadListSafelyAsync();" in window)
check("A newer refresh cancels the previous refresh", "_reloadCancellation?.Cancel();" in window and "Interlocked.Increment(ref _reloadVersion)" in window)
check("Stale catalogue results are discarded", "version != Volatile.Read(ref _reloadVersion)" in window)
check("Toggle handler is asynchronous and prevents concurrent clicks", "private async void ToggleSelected" in window and "if (_isToggling) return;" in window)
check("Window catches cancellation during close without showing errors", "catch (OperationCanceledException) when (token.IsCancellationRequested)" in window)

check("Regression harness registers async catalog cancellation test", '"Plugin catalogue async API honors cancellation"' in regression)
check("Regression harness checks async catalogue validation parity", "GetCatalogAsync().GetAwaiter().GetResult()" in regression and "asyncEntry is not null && !asyncEntry.CanToggle" in regression)
check("Regression harness registers async traversal toggle test", '"Plugin toggle async API rejects traversal IDs"' in regression)
check("Regression harness asserts async toggle does not modify outside sentinel", "PluginManager.SetEnabledAsync(\"../outside\"" in regression and "asynchronous traversal attempt modified a file outside" in regression)
check("Regression harness exercises a successful async atomic plugin manifest update", "Plugin toggle async API atomically updates a valid manifest" in regression and "candidate.CanToggle" in regression and "enabled=true" in regression)
check("Successful plugin toggle fixture restores disabled state before shared initialization test", "var reset = PluginManager.SetEnabledAsync(\"async-good-plugin\", enabled: false)" in regression and "The asynchronous toggle could not restore the test plugin to disabled state" in regression)
check("Stage documentation records cancellation/read bounds/runtime acceptance", all(word in read(DOC_PATH) for word in ("CancellationToken", "32 KiB", "не выполнены", "Windows")))

try:
    ET.parse(PROJECT_PATH)
    check("Application project XML parses", True)
except (ET.ParseError, OSError):
    check("Application project XML parses", False)

try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    pairs = {")": "(", "]": "[", "}": "{"}
    for path in (MANAGER_PATH, WINDOW_PATH, REGRESSION_PATH):
        stack: list[str] = []
        mismatch = False
        for token_type, value in lex(read(path), CSharpLexer()):
            if token_type in Token.Punctuation:
                for char in value:
                    if char in "([{":
                        stack.append(char)
                    elif char in ")]}":
                        if not stack or stack.pop() != pairs[char]:
                            mismatch = True
                            break
            if mismatch:
                break
        check(f"C# lexical delimiters: {path.relative_to(ROOT)}", not mismatch and not stack)
except ImportError:
    check("Pygments dependency is installed", False)

manifest_path = ROOT / "STAGE-3.18.13-MANIFEST.txt"
manifest_ok = manifest_path.is_file()
manifest_count = 0
manifest_self_ok = False
later_overrides: dict[str, tuple[int, str]] = {}
later_manifest_paths = tuple([ROOT / f"STAGE-3.18.{stage}-MANIFEST.txt" for stage in range(14, 24)] + [ROOT / name for name in ("STAGE-3.19.0-MANIFEST.txt", "STAGE-3.19.1-MANIFEST.txt", "STAGE-3.20-MANIFEST.txt", "STAGE-3.21-MANIFEST.txt", "STAGE-3.21.1-MANIFEST.txt", "STAGE-3.21.2-MANIFEST.txt", "STAGE-3.22-MANIFEST.txt", "STAGE-3.23-MANIFEST.txt", "STAGE-3.24-MANIFEST.txt", "STAGE-3.24.1-MANIFEST.txt", "STAGE-3.25-MANIFEST.txt")])
# Later manifests are applied in ascending order; a path listed by a newer
# stage supersedes the earlier snapshot for the current-tree comparison.
for later_manifest_path in later_manifest_paths:
    if not later_manifest_path.is_file():
        continue
    for later_line in read(later_manifest_path).splitlines():
        later_fields = later_line.split("\t")
        if len(later_fields) == 3 and later_fields[1].endswith(" bytes"):
            try:
                later_overrides[later_fields[0]] = (int(later_fields[1][:-6]), later_fields[2].replace("SHA-256 ", "", 1))
            except ValueError:
                manifest_ok = False
if manifest_path.is_file():
    for line in read(manifest_path).splitlines():
        fields = line.split("\t")
        if len(fields) != 3 or not fields[1].endswith(" bytes"):
            continue
        relative_path = fields[0]
        try:
            expected_size = int(fields[1][:-6])
            target = ROOT / relative_path
            if relative_path == "STAGE-3.18.13-MANIFEST.txt":
                manifest_self_ok = target.stat().st_size == expected_size and "SHA-256 omitted" in fields[2]
                continue
            payload = target.read_bytes()
            import hashlib
            if relative_path in later_overrides:
                expected_size, expected_hash = later_overrides[relative_path]
            else:
                expected_hash = fields[2].replace("SHA-256 ", "", 1)
            manifest_ok = manifest_ok and len(payload) == expected_size and hashlib.sha256(payload).hexdigest() == expected_hash
            manifest_count += 1
        except (OSError, ValueError):
            manifest_ok = False
check("Stage 3.18.13 manifest verifies unchanged payload and accepts later Stage overrides through 3.25", manifest_ok and manifest_count >= 12 and all(path.is_file() for path in later_manifest_paths))
check("Stage 3.18.13 manifest records its final self-size", manifest_self_ok)

failed = 0
for label, passed in checks:
    print(("[PASS] " if passed else "[FAIL] ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
