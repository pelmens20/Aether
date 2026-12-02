#!/usr/bin/env python3
"""Focused source-contract and package-integrity checks for Stage 3.22 WebView2 player."""
from pathlib import Path, PurePosixPath
import hashlib
import re
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
PROJECT_PATH = ROOT / "src/Aether/Aether.csproj"
SHELL_XAML_PATH = ROOT / "src/Aether/Desktop/ShellWindow.xaml"
PLAYER_XAML_PATH = ROOT / "src/Aether/Desktop/VideoMiniPlayerWindow.xaml"
SHELL_CS_PATH = ROOT / "src/Aether/Desktop/ShellWindow.xaml.cs"
PLAYER_CS_PATH = ROOT / "src/Aether/Desktop/VideoMiniPlayerWindow.xaml.cs"
GOVERNOR_PATH = ROOT / "src/Aether/System/ResourceGovernorService.cs"
MEDIA_DOC_PATH = ROOT / "docs/54_MEDIA_AND_THEMES_RU.md"
GUIDE_PATH = ROOT / "docs/59_STAGE3_22_WEBVIEW2_VIDEO_PLAYER_RU.md"
INDEX_PATH = ROOT / "docs/00_README.md"
RECOVERY_DOC_PATH = ROOT / "docs/11_DATA_RECOVERY.md"
STATIC_PATH = ROOT / "tests/Validate-Aether-Static.py"
DOC_VALIDATOR_PATH = ROOT / "tests/Validate-Aether-Documentation.py"
WORKFLOW_PATH = ROOT / ".github/workflows/plugin-worker-environment.yml"
MANIFEST_PATH = ROOT / "STAGE-3.22-MANIFEST.txt"
OVERRIDE_MANIFEST_PATHS = (ROOT / "STAGE-3.23-MANIFEST.txt", ROOT / "STAGE-3.24-MANIFEST.txt", ROOT / "STAGE-3.24.1-MANIFEST.txt", ROOT / "STAGE-3.25-MANIFEST.txt")

PROJECT = PROJECT_PATH.read_text(encoding="utf-8-sig")
SHELL_XAML = SHELL_XAML_PATH.read_text(encoding="utf-8-sig")
PLAYER_XAML = PLAYER_XAML_PATH.read_text(encoding="utf-8-sig")
SHELL_CS = SHELL_CS_PATH.read_text(encoding="utf-8-sig")
PLAYER_CS = PLAYER_CS_PATH.read_text(encoding="utf-8-sig")
GOVERNOR = GOVERNOR_PATH.read_text(encoding="utf-8-sig")
MEDIA_DOC = MEDIA_DOC_PATH.read_text(encoding="utf-8-sig")
GUIDE = GUIDE_PATH.read_text(encoding="utf-8-sig")
INDEX = INDEX_PATH.read_text(encoding="utf-8-sig")
RECOVERY_DOC = RECOVERY_DOC_PATH.read_text(encoding="utf-8-sig")
STATIC = STATIC_PATH.read_text(encoding="utf-8-sig")
DOC_VALIDATOR = DOC_VALIDATOR_PATH.read_text(encoding="utf-8-sig")
WORKFLOW = WORKFLOW_PATH.read_text(encoding="utf-8-sig")

checks: list[tuple[str, bool]] = []

# Later incremental stages may intentionally replace shared source, XAML, docs or
# validator files. Resolve each Stage 3.22 payload to the latest Stage 3.23 hash.
overrides: dict[str, tuple[int, str]] = {}
override_manifest_ok = all(path.is_file() for path in OVERRIDE_MANIFEST_PATHS)
if override_manifest_ok:
    try:
        for manifest_path in OVERRIDE_MANIFEST_PATHS:
            for line in manifest_path.read_text(encoding="utf-8-sig").splitlines():
                fields = line.split("\t")
                if len(fields) == 3 and fields[1].endswith(" bytes"):
                    overrides[fields[0]] = (int(fields[1][:-6]), fields[2])
    except (OSError, ValueError):
        override_manifest_ok = False

def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

# Build dependency and WPF control.
try:
    project_xml = ET.parse(PROJECT_PATH).getroot()
    package = next((node for node in project_xml.iter() if node.tag.endswith("PackageReference")
                    and node.attrib.get("Include") == "Microsoft.Web.WebView2"), None)
    check("WebView2 stable package reference is pinned to 1.0.4370.26", package is not None and package.attrib.get("Version") == "1.0.4370.26")
except ET.ParseError:
    check("Aether.csproj parses and contains a WebView2 package reference", False)

check("Video window resolves its colors and dimensions from live theme resources", all(token in PLAYER_XAML for token in ("DynamicResource WindowBg", "DynamicResource ThemePanelSurfaceBrush", "DynamicResource ThemePanelBorderBrush", "DynamicResource ButtonPadding")))
check("Mini-player is a real WPF WebView2 control", 'xmlns:wv2="clr-namespace:Microsoft.Web.WebView2.Wpf;assembly=Microsoft.Web.WebView2.Wpf"' in PLAYER_XAML and '<wv2:WebView2 x:Name="Browser"' in PLAYER_XAML)
check("Main shell exposes the embedded video player action", 'x:Name="VideoPlayerButton"' in SHELL_XAML and 'Click="OpenVideoMiniPlayer_Click"' in SHELL_XAML and "private void OpenVideoMiniPlayer_Click" in SHELL_CS)
check("Shell owns a single modeless video-player window and closes it with the shell", "private VideoMiniPlayerWindow? _videoPlayerWindow" in SHELL_CS and "_videoPlayerWindow.Closed" in SHELL_CS and "_videoPlayerWindow?.Close()" in SHELL_CS)
check("Safe Mode disables and rejects video-player launch", "FindName(\"VideoPlayerButton\") is Button videoButton" in SHELL_CS and "Видеоплеер отключён в безопасном режиме" in SHELL_CS)

# Initialization, local profile and fail-soft behavior.
check("WebView2 initialization is asynchronous and uses a private LocalAppData profile", "CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder)" in PLAYER_CS and 'Path.Combine(localAppData, "Aether", "WebView2")' in PLAYER_CS)
check("Missing WebView2 Runtime does not crash the main shell", "catch (Exception ex)" in PLAYER_CS and "Установите Microsoft Edge WebView2 Runtime" in PLAYER_CS)
check("WebView2 settings disable DevTools/status bar and host-object bridge", "AreDevToolsEnabled = false" in PLAYER_CS and "IsStatusBarEnabled = false" in PLAYER_CS and "AreHostObjectsAllowed = false" in PLAYER_CS)

# Navigation security boundary.
check("Address input is bounded, accepts only HTTP/HTTPS, and rejects URL user-info", "MaximumAddressLength = 2048" in PLAYER_CS and "IsAllowedWebUri" in PLAYER_CS and "Uri.UriSchemeHttp" in PLAYER_CS and "Uri.UriSchemeHttps" in PLAYER_CS and "string.IsNullOrEmpty(uri.UserInfo)" in PLAYER_CS)
check("Disallowed navigation schemes are canceled", "Browser_NavigationStarting" in PLAYER_CS and "e.Cancel = true" in PLAYER_CS)
check("New windows are handled in the current WebView instead of spawning another window", "e.Handled = true" in PLAYER_CS and "Browser_NewWindowRequested" in PLAYER_CS)
check("External URI schemes are explicitly canceled", "LaunchingExternalUriScheme += Browser_LaunchingExternalUriScheme" in PLAYER_CS and "e.Cancel = true" in PLAYER_CS)
check("WebView2 permissions are denied and downloads are canceled", "e.State = CoreWebView2PermissionState.Deny" in PLAYER_CS and "e.Cancel = true" in PLAYER_CS and "Browser_DownloadStarting" in PLAYER_CS)

# Playback controls and queue behavior.
for label, token in (
    ("HTML5 video play/pause command", "v.paused"),
    ("HTML5 video backward seek command", "v.currentTime-10"),
    ("HTML5 video forward seek command", "v.currentTime+10"),
    ("HTML5 video volume command", "v.volume={volume}"),
    ("Queue entry model and observable binding", "ObservableCollection<VideoQueueEntry>"),
    ("Add-current-page queue action", "AddCurrent_Click"),
    ("Queue item removal action", "RemoveQueueItem_Click"),
    ("Queue previous/next navigation", "MoveQueue(-1)"),
    ("Queue double-click navigation", "PlayQueueIndex(QueueListBox.SelectedIndex)"),
    ("Always-on-top option", "Topmost = TopMostCheckBox.IsChecked == true"),
    ("Compact mode hides queue column", "QueuePanel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible"),
):
    check(label, token in PLAYER_CS)
check("Manual navigation does not overwrite the title of a previous queue item", "_currentQueueIndex = -1;\n        QueueListBox.SelectedIndex = -1;" in PLAYER_CS)

# Game-governor compatibility.
check("WebView2 renderer is protected from user background-throttling rules", '"msedgewebview2"' in GOVERNOR and '"msedge"' in GOVERNOR)

# Documentation and current scope.
check("Media documentation distinguishes GSMTC music from WebView2 video", all(token in MEDIA_DOC for token in ("GSMTC", "WebView2", "HTML5", "DRM", "очередь")))
check("Stage guide documents Runtime prerequisite and limitations", all(token in GUIDE for token in ("WebView2 Runtime", "HTTP/HTTPS", "cross-origin iframe", "DRM", "не сохраняется")))
check("Documentation index links the Stage 3.22 player guide", "59_STAGE3_22_WEBVIEW2_VIDEO_PLAYER_RU.md" in INDEX)
check("Data recovery guide documents the isolated WebView2 profile and safe reset", all(token in RECOVERY_DOC for token in ("WebView2\\", "cookies", "WebView2.backup", "Не удаляйте каталог при работающем Aether")))
check("Documentation integrity validator recognizes the implemented WebView2 guide", "59_STAGE3_22_WEBVIEW2_VIDEO_PLAYER_RU.md" in DOC_VALIDATOR and "Media guide describes the implemented WebView2 player" in DOC_VALIDATOR)
check("Cumulative static gate runs the Stage 3.22 and Stage 3.23 validators", '"tests/Validate-Aether-Stage322.py"' in STATIC and '"tests/Validate-Aether-Stage323.py"' in STATIC)
check("Windows CI watches Stage 3.22 inputs and runs its focused validator", all(token in WORKFLOW for token in (
    "STAGE-3.22-MANIFEST.txt", "VideoMiniPlayerWindow.xaml.cs", "VideoMiniPlayerWindow.xaml", "Validate-Aether-Stage322.py", "Run Stage 3.22 WebView2 player validator")))

# XML and C# source structure.
for label, path in (("Video player XAML parses", PLAYER_XAML_PATH), ("Shell XAML parses", SHELL_XAML_PATH)):
    try:
        ET.parse(path)
        check(label, True)
    except ET.ParseError:
        check(label, False)

try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    for relative in ("src/Aether/Desktop/VideoMiniPlayerWindow.xaml.cs", "src/Aether/Desktop/ShellWindow.xaml.cs"):
        source = (ROOT / relative).read_text(encoding="utf-8-sig")
        stack: list[str] = []
        valid = True
        pairs = {")": "(", "]": "[", "}": "{"}
        for token_type, value in lex(source, CSharpLexer()):
            if token_type in Token.Comment or token_type in Token.Literal.String:
                continue
            for character in value:
                if character in "([{":
                    stack.append(character)
                elif character in ")]}":
                    if not stack or stack.pop() != pairs[character]:
                        valid = False
                        break
            if not valid:
                break
        check(f"C# lexical delimiters are balanced: {relative}", valid and not stack)
except ImportError:
    check("Pygments is installed for C# lexical checks", False)

# Incremental manifest integrity.
manifest_ok = MANIFEST_PATH.is_file()
self_size_ok = False
payload_count = 0
seen: set[str] = set()
required = {
    ".github/workflows/plugin-worker-environment.yml",
    "README.md",
    "docs/00_README.md",
    "docs/06_ROADMAP.md",
    "docs/51_USER_GUIDE_RU.md",
    "docs/52_DEVELOPER_GUIDE_RU.md",
    "docs/54_MEDIA_AND_THEMES_RU.md",
    "docs/55_TROUBLESHOOTING_RU.md",
    "docs/56_RELEASE_CHECKLIST_RU.md",
    "docs/59_STAGE3_22_WEBVIEW2_VIDEO_PLAYER_RU.md",
    "docs/11_DATA_RECOVERY.md",
    "src/Aether/Aether.csproj",
    "src/Aether/Desktop/ShellWindow.xaml",
    "src/Aether/Desktop/ShellWindow.xaml.cs",
    "src/Aether/Desktop/VideoMiniPlayerWindow.xaml",
    "src/Aether/Desktop/VideoMiniPlayerWindow.xaml.cs",
    "src/Aether/System/ResourceGovernorService.cs",
    "tests/Validate-Aether-Stage31812.py",
    "tests/Validate-Aether-Stage31813.py",
    "tests/Validate-Aether-Stage31814.py",
    "tests/Validate-Aether-Stage31818.py",
    "tests/Validate-Aether-Stage320.py",
    "tests/Validate-Aether-Stage321.py",
    "tests/Validate-Aether-Stage3211.py",
    "tests/Validate-Aether-Stage3212.py",
    "tests/Validate-Aether-Stage322.py",
    "tests/Validate-Aether-Documentation.py",
    "tests/Validate-Aether-Static.py",
}
entries: dict[str, tuple[int, str]] = {}
if manifest_ok:
    try:
        lines = MANIFEST_PATH.read_text(encoding="utf-8-sig").splitlines()
    except OSError:
        lines = []
        manifest_ok = False
    for line in lines:
        fields = line.split("\t")
        if len(fields) != 3 or not fields[1].endswith(" bytes"):
            continue
        relative, size_field, hash_field = fields
        if relative in seen:
            manifest_ok = False
            continue
        seen.add(relative)
        safe_path = PurePosixPath(relative)
        if safe_path.is_absolute() or ".." in safe_path.parts or "\\" in relative:
            manifest_ok = False
            continue
        try:
            expected_size = int(size_field[:-6])
            override = overrides.get(relative)
            if override is not None:
                expected_size, hash_field = override
            target = ROOT / relative
            if relative == MANIFEST_PATH.name:
                self_size_ok = target.stat().st_size == expected_size and hash_field == "SHA-256 omitted (self-reference)"
                entries[relative] = (expected_size, hash_field)
                continue
            payload = target.read_bytes()
            if not re.fullmatch(r"SHA-256 [0-9a-f]{64}", hash_field):
                manifest_ok = False
                continue
            manifest_ok = manifest_ok and len(payload) == expected_size
            manifest_ok = manifest_ok and hashlib.sha256(payload).hexdigest() == hash_field.removeprefix("SHA-256 ")
            entries[relative] = (expected_size, hash_field)
            payload_count += 1
        except (OSError, ValueError):
            manifest_ok = False
check("Stage 3.22 manifest covers every changed/new project file", required.issubset(entries))
check("Stage 3.22 manifest uses unique safe paths and exact size/SHA-256 values", manifest_ok and payload_count == len(required))
check("Stage 3.22 manifest records its exact self-size", self_size_ok)
check("Stage 3.23 and Stage 3.24 override manifests are available for superseded Stage 3.22 payloads", override_manifest_ok)
check("Stage 3.23 validator is included in the cumulative static gate", '"tests/Validate-Aether-Stage323.py"' in STATIC)

failures = 0
for label, passed in checks:
    print(("PASS | " if passed else "FAIL | ") + label)
    failures += not passed
print(f"RESULT: {len(checks) - failures}/{len(checks)} PASS")
sys.exit(1 if failures else 0)
