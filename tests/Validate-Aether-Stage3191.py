from __future__ import annotations

import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
APP = (ROOT / "src/Aether/App.xaml.cs").read_text(encoding="utf-8-sig")
SHELL_CS = (ROOT / "src/Aether/Desktop/ShellWindow.xaml.cs").read_text(encoding="utf-8-sig")
SHELL_XAML_PATH = ROOT / "src/Aether/Desktop/ShellWindow.xaml"
SHELL_XAML = SHELL_XAML_PATH.read_text(encoding="utf-8-sig")
MUSIC_CS = (ROOT / "src/Aether/Integrations/Music/MusicPlayerControl.xaml.cs").read_text(encoding="utf-8-sig")
MUSIC_XAML_PATH = ROOT / "src/Aether/Integrations/Music/MusicPlayerControl.xaml"
MUSIC_XAML = MUSIC_XAML_PATH.read_text(encoding="utf-8-sig")
PROJECT_PATH = ROOT / "src/Aether/Aether.csproj"
PROJECT = PROJECT_PATH.read_text(encoding="utf-8-sig")
PRODUCT_DOC = (ROOT / "docs/48_PRODUCT_SCOPE_PIVOT_RU.md").read_text(encoding="utf-8-sig")
STAGE_DOC = (ROOT / "docs/49_STAGE3_19_1_MINIMAL_SHELL_RU.md").read_text(encoding="utf-8-sig")

checks: list[tuple[str, bool]] = []


def check(label: str, passed: bool) -> None:
    checks.append((label, bool(passed)))


# Main startup should not initialize optional plugins, but the worker entry point is retained.
check("Normal startup does not launch plugin discovery", "InitializePluginsSafelyAsync" not in APP)
check("Isolated plugin worker entry point remains available", "RunPluginWorkerAsync" in APP and "PluginWorkerRuntime.RunClientAsync" in APP)
check("Legacy broad governor is migrated to disabled", "settings.ResourceGovernorEnabled = false" in APP)
check("Legacy auto-minimize mode is migrated to disabled", "settings.OnlyGameModeEnabled = false" in APP)
check("Migration persists with TrySave and reports failure", "changed && !SettingsService.TrySave()" in APP and "Minimal-shell migration could not be persisted" in APP)
check("Migration runs for normal and safe-mode startup", APP.count("ApplyMinimalShellMigration();") == 2)

# Main shell opens the games library and exposes clock/date and theme switcher.
check("Games category is the default", 'private string _currentCategory = "Games";' in SHELL_CS)
check("Search prompt is game-focused", 'Text="Поиск игр…"' in SHELL_XAML)
check("Clock shows time and date", SHELL_CS.count('ToString("HH:mm  ·  dd.MM.yyyy")') == 2)
check("Theme switch cycles exactly the three named themes", all(x in SHELL_CS for x in ('"warface"', '"warhammer"', '"crimson"')) and 'var order = new[] { "warface", "warhammer", "crimson" };' in SHELL_CS)
check("Music widget is embedded in the main shell", '<music:MusicPlayerControl x:Name="MusicPlayerWidget"' in SHELL_XAML)
check("Yandex controller executable is not started by shell startup", "MusicWidgetService.TryStart" not in SHELL_CS)
check("GSMTC widget uses 1-second UI refresh", "TimeSpan.FromSeconds(1)" in MUSIC_CS)
check("GSMTC widget does not start duplicate polling", "_media.StartPolling()" not in MUSIC_CS)
check("GSMTC control keeps play/pause and track navigation", all(x in MUSIC_XAML for x in ('Click="Prev_Click"', 'Click="Play_Click"', 'Click="Next_Click"')))

# Stage 3.20 restores only explicit per-application controls; legacy automatic modes stay hidden.
import re
for name, label in (
    ("ResourceGovernorButton", "Explicit per-app governor control is visible"),
    ("ResourceGovernorStatusText", "Per-app governor status is visible"),
):
    match = re.search(rf'<(?:Button|TextBlock)\b[^>]*x:Name="{name}"[^>]*>', SHELL_XAML)
    check(label, bool(match and 'Visibility="Collapsed"' not in match.group(0)))
for name, label in (
    ("OnlyGameModeButton", "Auto-minimize mode remains hidden"),
    ("AutoScanButton", "Scheduled auto-scan control remains hidden"),
):
    match = re.search(rf'<(?:Button|TextBlock)\b[^>]*x:Name="{name}"[^>]*>', SHELL_XAML)
    check(label, bool(match and 'Visibility="Collapsed"' in match.group(0)))

configure_start = SHELL_CS.find("private void ConfigureAutoScan(bool scanIfDue)")
configure_end = SHELL_CS.find("private void ToggleAutoScan_Click", configure_start)
configure = SHELL_CS[configure_start:configure_end] if configure_start >= 0 and configure_end > configure_start else ""
check("Auto-scan scheduler is always stopped in minimal shell", "_autoScanTimer.Stop();" in configure and "_autoScanTimer.Start" not in configure)
check("Only-game legacy state is not reactivated on startup", '"legacy only-game mode state"' in SHELL_CS and "_onlyGameModeActive = false;" in SHELL_CS)
check("Shell keeps process governor release safety on exit", 'ResourceGovernorService.Release("Aether shutdown")' in SHELL_CS)

# Stage 3.19.1 leaves video pending; Stage 3.20 later adds the per-app governor.
check("Docs state that embedded video is still pending", "Встроенного видеоплеера пока нет" in PRODUCT_DOC and "Видеоплеера/WebView2" in STAGE_DOC)
check("Stage 3.19.1 records the later Stage 3.20 per-app implementation", "Stage 3.20" in STAGE_DOC and "docs/50_STAGE3_20_PER_APP_GOVERNOR_RU.md" in STAGE_DOC)
check("Docs record the Yandex Music GSMTC integration", "GSMTC" in STAGE_DOC and "MusicPlayerControl" in STAGE_DOC)
check("No WebView2 package is claimed or added in this stage", "Microsoft.Web.WebView2" not in PROJECT)

# Parse the WPF and project XML files to catch malformed XAML/project edits.
for path, label in (
    (SHELL_XAML_PATH, "Main ShellWindow XAML parses"),
    (MUSIC_XAML_PATH, "MusicPlayerControl XAML parses"),
    (PROJECT_PATH, "Aether project file parses"),
):
    try:
        ET.parse(path)
        check(label, True)
    except ET.ParseError:
        check(label, False)

failed = 0
for label, passed in checks:
    print(("PASS | " if passed else "FAIL | ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed}/{len(checks)} PASS")
sys.exit(1 if failed else 0)
