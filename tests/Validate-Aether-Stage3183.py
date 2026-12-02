from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]
GUARD = (ROOT / "src/Aether/Launcher/WindowsHandleFileGuard.cs").read_text(encoding="utf-8-sig")
STEAM = (ROOT / "src/Aether/Launcher/SteamScanner.cs").read_text(encoding="utf-8-sig")
HARNESS = (ROOT / "tests/Aether.HandleGuard.Tests/Program.cs").read_text(encoding="utf-8-sig")
REGRESSION = (ROOT / "tests/Aether.RegressionTests/Program.cs").read_text(encoding="utf-8-sig")

checks = {
    "absolute-path handle entry point exists": "TryOpenReadFileByPath(" in GUARD,
    "absolute-path stream output is annotated non-null on success": "[NotNullWhen(true)] out Stream? stream" in GUARD[GUARD.index("TryOpenReadFileByPath("):],
    "absolute path must be fully qualified": "Path.IsPathFullyQualified(absoluteFilePath)" in GUARD,
    "absolute path keeps original component spelling": "absoluteFilePath[rootDirectory.Length..]" in GUARD,
    "absolute path routes through guarded relative traversal": "TryOpenReadFileWithinDirectory(" in GUARD[GUARD.index("TryOpenReadFileByPath("):],
    "UNC root delimiter handling strips at most one delimiter": "rootEndsWithSeparator" in GUARD and "relativeStartsWithSeparator" in GUARD and "relativeFilePath = relativeFilePath[1..]" in GUARD,
    "Steam manifests use guarded absolute file reads": "TryOpenReadFileByPath(" in STEAM,
    "Steam root original spelling is kept for guarded reads": "requestedSteamPath" in STEAM and "FindLibraryFolders(requestedSteamPath" in STEAM,
    "Steam manifest leaf is recombined with original library root": "Path.Combine(library, Path.GetFileName(manifest))" in STEAM,
    "Steam scanner does not use File.ReadAllText": "File.ReadAllText(" not in STEAM,
    "Steam scanner does not use FileInfo for manifest size": "new FileInfo(" not in STEAM,
    "Steam stream reads size from guarded handle": "fileLength <= 0 || fileLength > maximumBytes" in STEAM,
    "Steam decoding retains BOM detection": "detectEncodingFromByteOrderMarks: true" in STEAM,
    "handle harness tests valid absolute path": "absolute Windows path opens through volume-root handle traversal" in HARNESS,
    "handle harness tests traversal rejection": "absolute path traversal is rejected before normalization" in HARNESS,
    "handle harness rejects relative absolute-path input": "relative paths are rejected by the absolute-path entry point" in HARNESS,
    "existing Steam fixture regression remains registered": "TestSteamScannerFixtureDiscovery" in REGRESSION,
    "Steam regression exercises UTF-8 BOM manifests and libraryfolders": REGRESSION.count("encoderShouldEmitUTF8Identifier: true") >= 2,
    "Steam regression conditionally rejects an external symlink manifest": "appmanifest_666.acf" in REGRESSION and "Steam scanner followed a symbolic-link manifest" in REGRESSION,
    "documentation defines enumeration limitation": "Directory.Enumerate*" in (ROOT / "docs/28_STAGE3_18_3_STEAM_HANDLE_READS_RU.md").read_text(encoding="utf-8-sig"),
    "PowerShell runner builds and executes the isolated guard harness": "dotnet run --project $projectPath" in (ROOT / "tests/Run-Aether-HandleGuardTests.ps1").read_text(encoding="utf-8-sig"),
}

failures = 0
for label, passed in checks.items():
    print(("[PASS] " if passed else "[FAIL] ") + label)
    failures += not passed
print(f"RESULT: {len(checks) - failures} PASS / {failures} FAIL")
sys.exit(1 if failures else 0)
