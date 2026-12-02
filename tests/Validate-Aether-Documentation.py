#!/usr/bin/env python3
"""Checks the current documentation entry points, local links and implementation status claims."""
from pathlib import Path
import re
import sys
from urllib.parse import unquote

ROOT = Path(__file__).resolve().parents[1]
checks: list[tuple[str, bool]] = []

def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

entry_docs = [
    "README.md",
    "docs/00_README.md",
    "docs/51_USER_GUIDE_RU.md",
    "docs/52_DEVELOPER_GUIDE_RU.md",
    "docs/54_MEDIA_AND_THEMES_RU.md",
    "docs/55_TROUBLESHOOTING_RU.md",
    "docs/56_RELEASE_CHECKLIST_RU.md",
    "docs/59_STAGE3_22_WEBVIEW2_VIDEO_PLAYER_RU.md",
    "docs/60_STAGE3_23_THEME_PACKS_RU.md",
    "docs/61_STAGE3_24_PERFORMANCE_REPORTS_RU.md",
    "docs/63_STAGE3_25_BASELINE_DELTAS_RU.md",
    "docs/69_INSTALLATION_AND_RELEASE_RU.md",
    "docs/70_VISUAL_DESIGN_SYSTEM_RU.md",
    "docs/71_STAGE3_27_GITHUB_RELEASE_AND_THEME_POLISH_RU.md",
    "docs/02_ARCHITECTURE.md",
    "docs/53_PERFORMANCE_BOOST_RU.md",
    "docs/58_STAGE3_21_2_RECOVERY_FAILSAFE_RU.md",
    "docs/11_DATA_RECOVERY.md",
]
for relative in entry_docs:
    check(f"Documentation entry exists: {relative}", (ROOT / relative).is_file())

required_index_tokens = [
    "51_USER_GUIDE_RU.md", "52_DEVELOPER_GUIDE_RU.md",
    "53_PERFORMANCE_BOOST_RU.md", "54_MEDIA_AND_THEMES_RU.md",
    "55_TROUBLESHOOTING_RU.md", "56_RELEASE_CHECKLIST_RU.md",
    "59_STAGE3_22_WEBVIEW2_VIDEO_PLAYER_RU.md", "60_STAGE3_23_THEME_PACKS_RU.md",
    "61_STAGE3_24_PERFORMANCE_REPORTS_RU.md", "63_STAGE3_25_BASELINE_DELTAS_RU.md",
]
index = (ROOT / "docs/00_README.md").read_text(encoding="utf-8-sig")
check("Documentation index links every current guide", all(token in index for token in required_index_tokens))

# Validate local Markdown links in the root entry point, docs index and current guides.
link_sources = [ROOT / relative for relative in entry_docs]
missing_links: list[str] = []
link_pattern = re.compile(r"(?<!!)\[[^\]]+\]\(([^)]+)\)")
for source in link_sources:
    if not source.is_file():
        continue
    text = source.read_text(encoding="utf-8-sig")
    for raw_target in link_pattern.findall(text):
        target = raw_target.strip().split()[0].strip("<>")
        if not target or target.startswith(("http://", "https://", "mailto:", "#")):
            continue
        target = unquote(target.split("#", 1)[0])
        if not target:
            continue
        resolved = (source.parent / target).resolve()
        try:
            resolved.relative_to(ROOT.resolve())
        except ValueError:
            missing_links.append(f"{source.relative_to(ROOT)} -> {raw_target} (outside project)")
            continue
        if not resolved.exists():
            missing_links.append(f"{source.relative_to(ROOT)} -> {raw_target}")
check("Local Markdown links in current entry guides resolve", not missing_links)
if missing_links:
    for item in missing_links:
        print("BROKEN LINK | " + item)

# Avoid carrying historical/nonexistent launcher commands into current instructions.
for relative in ("README.md", "docs/58_STAGE3_21_2_RECOVERY_FAILSAFE_RU.md", "docs/11_DATA_RECOVERY.md", "docs/51_USER_GUIDE_RU.md", "docs/52_DEVELOPER_GUIDE_RU.md"):
    content = (ROOT / relative).read_text(encoding="utf-8-sig")
    check(f"Current instructions do not refer to missing scripts: {relative}",
          all(token not in content for token in ("start-safe.bat", "start-normal.bat", "tests\\Validate-Aether.ps1")))

user = (ROOT / "docs/51_USER_GUIDE_RU.md").read_text(encoding="utf-8-sig")
boost = (ROOT / "docs/53_PERFORMANCE_BOOST_RU.md").read_text(encoding="utf-8-sig")
media = (ROOT / "docs/54_MEDIA_AND_THEMES_RU.md").read_text(encoding="utf-8-sig")
architecture = (ROOT / "docs/02_ARCHITECTURE.md").read_text(encoding="utf-8-sig")
check("User guide documents manual scanning and GSMTC", "Сканировать игры" in user and "GSMTC" in user)
check("User guide explains exact EXE rules and hard Discord protection", ("полному пути EXE" in user or "полный путь EXE" in user or "полного пути EXE" in user) and "Discord" in user and "BelowNormal" in user)
check("Boost guide documents non-suspending and reversible behavior", all(token in boost.lower() for token in ("не приостанавливает", "не завершаются", "recovery journal", "creation time")))
check("Media guide describes the implemented WebView2 player and its limitations", all(token in media for token in ("WebView2", "HTML5", "DRM", "очередь", "загрузка видео")) and "59_STAGE3_22_WEBVIEW2_VIDEO_PLAYER_RU.md" in index)
check("Architecture describes actual services and startup recovery", all(token in architecture for token in ("StartupRecoveryService", "ResourceGovernorService", "MediaSessionService", "GameSessionTracker")))
check("Docs distinguish resource telemetry from FPS", "не FPS" in user and "не метрика FPS" in boost)
check("Docs identify Stage 3.22 video and Stage 3.23 theme milestones", "Stage 3.22" in (ROOT / "docs/06_ROADMAP.md").read_text(encoding="utf-8-sig") and "Stage 3.23" in (ROOT / "docs/06_ROADMAP.md").read_text(encoding="utf-8-sig"))
check("Theme guide documents data-only user overrides and fallback", all(token in (ROOT / "docs/60_STAGE3_23_THEME_PACKS_RU.md").read_text(encoding="utf-8-sig") for token in ("schemaVersion", "32 КиБ", "%LOCALAPPDATA%", "fallback")))
report_doc = (ROOT / "docs/61_STAGE3_24_PERFORMANCE_REPORTS_RU.md").read_text(encoding="utf-8-sig")
delta_doc = (ROOT / "docs/63_STAGE3_25_BASELINE_DELTAS_RU.md").read_text(encoding="utf-8-sig")
check("Performance report guide describes sampling cadence, CSV fields, privacy and memory bounds", all(token in report_doc for token in ("2 секунды", "CSV", "PID", "1800", "5 последних", "не сохраняет")))
check("Stage 3.25 explains all four baseline-relative CSV delta columns", all(token in delta_doc for token in ("cpu_delta_pp", "ram_used_delta_mb", "gpu_3d_delta_pp", "vram_dedicated_delta_mb", "before-game")))
check("CSV documentation distinguishes missing baseline from a zero delta", "пустыми" in delta_doc and "не была" in delta_doc)
check("User guide describes in-game metrics export", "Экспорт замеров" in user and "CSV" in user)
install_doc = (ROOT / "docs/69_INSTALLATION_AND_RELEASE_RU.md").read_text(encoding="utf-8-sig")
visual_doc = (ROOT / "docs/70_VISUAL_DESIGN_SYSTEM_RU.md").read_text(encoding="utf-8-sig")
check("Install guide explains per-user install, update and data-preserving uninstall", all(token in install_doc for token in ("%LOCALAPPDATA%\\Programs\\Aether", "Uninstall-Aether.ps1", "-RemoveUserData", "self-contained")))
check("Visual design guide covers all three visual identities and accessibility rules", all(token in visual_doc for token in ("Imperium", "Crimson", "Tactical", "Контраст важнее свечения", "IsHitTestVisible=false")))
check("Installation and visual-system guides are linked from documentation index", "69_INSTALLATION_AND_RELEASE_RU.md" in index and "70_VISUAL_DESIGN_SYSTEM_RU.md" in index)
release_doc = (ROOT / "docs/56_RELEASE_CHECKLIST_RU.md").read_text(encoding="utf-8-sig")
check("Release checklist covers installer acceptance and user-data preservation", all(token in release_doc for token in ("Install-Aether.ps1", "Uninstall-Aether.ps1", "-RemoveUserData", "%LOCALAPPDATA%")))

failed = 0
for label, passed in checks:
    print(("PASS | " if passed else "FAIL | ") + label)
    failed += not passed
print(f"RESULT: {len(checks)-failed}/{len(checks)} PASS")
sys.exit(1 if failed else 0)
