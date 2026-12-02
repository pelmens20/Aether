from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]
GUARD = (ROOT / "src/Aether/Launcher/WindowsHandleFileGuard.cs").read_text(encoding="utf-8-sig")
VK = (ROOT / "src/Aether/Launcher/VkPlayScanner.cs").read_text(encoding="utf-8-sig")
HARNESS = (ROOT / "tests/Aether.HandleGuard.Tests/Program.cs").read_text(encoding="utf-8-sig")
REGRESSION = (ROOT / "tests/Aether.RegressionTests/Program.cs").read_text(encoding="utf-8-sig")
README = (ROOT / "README.md").read_text(encoding="utf-8-sig")
ROADMAP = (ROOT / "docs/06_ROADMAP.md").read_text(encoding="utf-8-sig")
DOC = (ROOT / "docs/29_STAGE3_18_4_VKPLAY_HANDLE_VALIDATION_RU.md").read_text(encoding="utf-8-sig")

checks = {
    "absolute attribute-only entry point exists": "TryOpenFileHandleByPath(" in GUARD,
    "absolute handle entry point requires fully-qualified path": "Path.IsPathFullyQualified(absoluteFilePath)" in GUARD,
    "absolute handle entry point preserves original components": "absoluteFilePath[rootDirectory.Length..]" in GUARD,
    "absolute handle entry point delegates to handle-relative traversal": "TryOpenFileHandleWithinDirectory(" in GUARD[GUARD.index("TryOpenFileHandleByPath("):],
    "GameCenter.ini is read via guarded absolute stream": "TryOpenReadFileByPath(" in VK,
    "GameCenter.ini read has a strict 1 MiB cap": "MaxGameCenterIniBytes = 1024L * 1024" in VK,
    "GameCenter.ini size is checked from opened handle": "fileLength <= 0 || fileLength > MaxGameCenterIniBytes" in VK,
    "GameCenter.ini reader retains BOM detection": "detectEncodingFromByteOrderMarks: true" in VK,
    "VK Play no longer uses File.ReadLines for INI": "File.ReadLines(" not in VK,
    "VK Play no longer uses File.ReadAllText": "File.ReadAllText(" not in VK,
    "local GameCenter.exe requires guarded ordinary file open": "IsSafeRegularFileByPath(localCandidate)" in VK,
    "registry-discovered GameCenter.exe candidates require guarded open": "candidates.FirstOrDefault(IsSafeRegularFileByPath)" in VK,
    "GameCenter executable path requires .exe extension": 'Path.GetExtension(path).Equals(".exe"' in VK,
    "shortcut is opened by absolute handle before COM": "TryOpenFileHandleByPath(" in VK and "TryReadShortcutWhilePinned(shortcutPath" in VK,
    "shortcut lease remains alive around COM read": "using (shortcutLease)" in VK and "CreateShortcut" in VK,
    "shortcut size is capped": "MaxShortcutBytes = 1024L * 1024" in VK,
    "candidate launch extensions are checked before native open": VK.index("var extension = Path.GetExtension(path);", VK.index("private static bool IsLaunchTarget")) < VK.index("TryOpenFileHandleByPath(", VK.index("private static bool IsLaunchTarget")),
    "launch target candidate is checked via absolute handle open": "TryOpenFileHandleByPath(" in VK[VK.index("private static bool IsLaunchTarget"):],
    "FileVersionInfo path access occurs while handle lease is held": "using (executableLease)" in VK and VK.index("using (executableLease)") < VK.index("FileVersionInfo.GetVersionInfo(path)"),
    "attribute-only file handle tests include absolute path success": "absolute path opens through an attribute-only handle lease" in HARNESS,
    "attribute-only handle tests reject dot-segments": "attribute-only absolute path entry point rejects dot-segments" in HARNESS,
    "attribute-only handle tests reject relative paths": "attribute-only absolute path entry point rejects relative paths" in HARNESS,
    "attribute-only handle test verifies rename pinning": "absolute attribute-only lease prevents the validated file from being renamed" in HARNESS,
    "absolute attribute-only handle test rejects symlink leaf": "absolute attribute-only open rejects a symbolic-link file" in HARNESS,
    "VK Play regression still exercises reparse-point directory": "VK Play scanner imported an executable through a directory reparse point" in REGRESSION,
    "VK Play regression still exercises reparse-point file": "VK Play scanner imported an executable through a file reparse point" in REGRESSION,
    "VK Play regression checks returned target exists": "VK Play fixture scan must return an existing launch target after handle validation" in REGRESSION,
    "README explains guarded GameCenter.ini and targets": "GameCenter.ini читается из ограниченного handle-guarded stream" in README,
    "roadmap documents Stage 3.18.4": "## Stage 3.18.4 — VK Play handle-based source and target validation" in ROADMAP,
    "VK Play no longer uses path-based directory enumeration": "Directory.EnumerateFiles(" not in VK and "Directory.EnumerateDirectories(" not in VK,
    "VK Play roots are validated through absolute directory handles": "TryValidateDirectoryByPath(" in VK,
    "VK Play recursive discovery uses guarded directory snapshots": "TryEnumerateSafeDirectory(" in VK and "TryEnumerateDirectoryByPath(" in VK,
    "stage 3.18.4 document records the enumeration limitation at that point in history": "Directory.EnumerateFiles" in DOC and "EnumerateDirectories" in DOC,
    "stage document records COM handle limitation": "COM API `WScript.Shell` принимает путь, а не уже открытый handle" in DOC,
    "stage document records launch-time limitation": "более поздний `Process.Start`" in DOC,
}

failures = 0
for label, passed in checks.items():
    print(("[PASS] " if passed else "[FAIL] ") + label)
    failures += not passed
print(f"RESULT: {len(checks) - failures} PASS / {failures} FAIL")
sys.exit(1 if failures else 0)
