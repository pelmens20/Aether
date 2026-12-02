from pathlib import Path
import json
import hashlib
import re
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
checks = []
def check(name, condition):
    checks.append((name, bool(condition)))

def text(path):
    return (ROOT / path).read_text(encoding="utf-8-sig")

app = text("src/Aether/App.xaml.cs")
settings = text("src/Aether/Core/SettingsService.cs")
shell_cs = text("src/Aether/Desktop/ShellWindow.xaml.cs")
shell_xaml = text("src/Aether/Desktop/ShellWindow.xaml")
video_cs = text("src/Aether/Desktop/VideoMiniPlayerWindow.xaml.cs")
video_xaml = text("src/Aether/Desktop/VideoMiniPlayerWindow.xaml")
state = text("src/Aether/Services/VideoPlayerStateService.cs")
app_xaml = text("src/Aether/App.xaml")

check("GUI startup no longer allocates/attaches a console", "AllocConsole" not in app and "AttachConsole" not in app)
check("console batch entry point has been removed", not (ROOT / "start.bat").exists())
check("README current stage matches 3.28", "Stage 3.28" in text("README.md"))
check("WPF project remains Windows GUI subsystem", "<OutputType>WinExe</OutputType>" in text("src/Aether/Aether.csproj"))
check("default and migration disable minimize-on-game-launch", "MinimizeOnGameLaunch { get; set; } = false" in settings and "settings.MinimizeOnGameLaunch = false" in settings)
check("game launch has no automatic minimize branch", "if (isGame && SettingsService.Current.MinimizeOnGameLaunch" not in shell_cs and "WindowState = WindowState.Minimized" not in shell_cs.split("private void MinimizeWindow_Click", 1)[0])
check("Only Game mode no longer changes window state", "_onlyGameModePreviousWindowState" not in shell_cs and "_onlyGameModeMinimizedWindow" not in shell_cs)
check("app brightness is persisted and bounded", "UiBrightness" in settings and "Math.Clamp(settings.UiBrightness, 45.0, 100.0)" in settings)
check("shell has a non-hit-test brightness overlay", 'x:Name="UiBrightnessOverlay"' in shell_xaml and 'IsHitTestVisible="False"' in shell_xaml)
check("category segments use theme style", all(x in shell_xaml for x in ('x:Name="AllCategoryButton"', 'x:Name="GamesCategoryButton"', 'x:Name="FavoritesCategoryButton"', 'Style="{StaticResource SegmentButton}"')))
check("dark ComboBox template is defined", '<Style TargetType="ComboBox">' in app_xaml and 'ThemeComboPopupBrush' in app_xaml)
check("themed Slider template is defined", '<Style TargetType="Slider">' in app_xaml and 'ThemeSliderThumbBrush' in app_xaml)
check("video window supports fullscreen and Esc exit", "Fullscreen_Click" in video_cs and "Key.Escape" in video_cs and "WindowStyle.None" in video_cs)
check("video state store validates HTTP/HTTPS URLs", "Uri.UriSchemeHttp" in state and "Uri.UriSchemeHttps" in state and "UserInfo" in state)
check("video history and queue are bounded", "MaxHistoryItems = 40" in state and "MaxQueueItems = 30" in state)
check("last video page restores after WebView2 initialization", "restoreUrl" in video_cs and "NavigateTo(restoreUri, updateHistory: false)" in video_cs)
check("video page history persists and reloads", "VideoPlayerStateService.Load()" in video_cs and "VideoPlayerStateService.Save(_savedState)" in video_cs and "RecordHistory" in video_cs)
check("video brightness and volume are saved", "VideoBrightness_ValueChanged" in video_cs and "Volume_ValueChanged" in video_cs and "Brightness =" in state and "Volume =" in state)
check("custom video controls contain history and brightness", 'x:Name="HistoryComboBox"' in video_xaml and 'x:Name="VideoBrightnessSlider"' in video_xaml and 'x:Name="FullscreenButton"' in video_xaml)
check("video window opens maximized by default", 'WindowState="Maximized"' in video_xaml)
check("plain address-bar text is routed to a YouTube search", "TryCreateAddressTarget" in video_cs and "results?search_query=" in video_cs)
check("slider initialization cannot erase restored state", "_isInitializing = true" in video_cs and "if (_isInitializing) return;" in video_cs)
check("brightness save handlers match WPF event argument types", "UiBrightnessSlider_CommitMouse(object sender, MouseButtonEventArgs e)" in shell_cs and "UiBrightnessSlider_CommitKey(object sender, KeyEventArgs e)" in shell_cs and "PlaybackPanel_CommitMouse(object sender, MouseButtonEventArgs e)" in video_cs and "PlaybackPanel_CommitKey(object sender, KeyEventArgs e)" in video_cs)
check("fullscreen hides chrome and expands the browser surface", "NavigationBar.Visibility = Visibility.Collapsed" in video_cs and "BrowserGrid.Margin = new Thickness(0)" in video_cs)
check("hidden launch path exists", (ROOT / "Start-Aether.vbs").exists() and (ROOT / "Start-Aether.ps1").exists())
check("stage documentation explains limitations", "Stage 3.28" in text("docs/72_STAGE3_28_WINDOW_AND_VIDEO_COMMAND_RU.md") and "Cross-origin iframe" in text("docs/72_STAGE3_28_WINDOW_AND_VIDEO_COMMAND_RU.md"))

# Validate the incremental manifest, including exact path safety and payload hashes.
manifest_path = ROOT / "STAGE-3.28-MANIFEST.txt"
manifest_ok = manifest_path.is_file()
manifest_payloads = 0
manifest_self_size_ok = False
seen_paths = set()
if manifest_ok:
    for line in manifest_path.read_text(encoding="utf-8-sig").splitlines():
        fields = line.split("\t")
        if len(fields) != 3 or not fields[1].endswith(" bytes"):
            continue
        relative, size_text, hash_field = fields
        target_path = Path(relative)
        if relative in seen_paths or target_path.is_absolute() or ".." in target_path.parts or "\\" in relative:
            manifest_ok = False
            continue
        seen_paths.add(relative)
        try:
            expected_size = int(size_text[:-6])
            target_file = ROOT / relative
            if relative == manifest_path.name:
                manifest_self_size_ok = target_file.stat().st_size == expected_size and hash_field == "SHA-256 omitted (self-reference)"
                continue
            expected_hash = re.fullmatch(r"SHA-256 ([0-9a-f]{64})", hash_field)
            if not expected_hash or not target_file.is_file():
                manifest_ok = False
                continue
            payload = target_file.read_bytes()
            manifest_ok = manifest_ok and len(payload) == expected_size and hashlib.sha256(payload).hexdigest() == expected_hash.group(1)
            manifest_payloads += 1
        except (OSError, ValueError):
            manifest_ok = False
check("Stage 3.28 manifest verifies exact file sizes and SHA-256", manifest_ok and manifest_payloads >= 20)
check("Stage 3.28 manifest records exact self-size", manifest_self_size_ok)

# XML well-formedness, accounting for WPF markup extension syntax as ordinary attribute strings.
for name, content in (("App.xaml", app_xaml), ("ShellWindow.xaml", shell_xaml), ("VideoMiniPlayerWindow.xaml", video_xaml)):
    try:
        ET.fromstring(content)
        check(f"{name} is well-formed XML", True)
    except ET.ParseError as exc:
        check(f"{name} is well-formed XML ({exc})", False)

# Lexical validation catches malformed C# delimiters without pretending to replace a .NET build.
try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    pairs = {")": "(", "]": "[", "}": "{"}
    for relative in (
        "src/Aether/App.xaml.cs",
        "src/Aether/Core/SettingsService.cs",
        "src/Aether/Desktop/ShellWindow.xaml.cs",
        "src/Aether/Desktop/VideoMiniPlayerWindow.xaml.cs",
        "src/Aether/Services/VideoPlayerStateService.cs",
    ):
        stack = []
        valid = True
        for token_type, value in lex(text(relative), CSharpLexer()):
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
        check(f"C# delimiters balanced: {relative}", valid and not stack)
except ImportError:
    check("Pygments available for C# delimiter validation", False)

for name, ok in checks:
    print(("[PASS] " if ok else "[FAIL] ") + name)
failed = [name for name, ok in checks if not ok]
print(f"RESULT: {len(checks)-len(failed)}/{len(checks)} passed")
sys.exit(1 if failed else 0)
