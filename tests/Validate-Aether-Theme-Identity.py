#!/usr/bin/env python3
"""Focused checks for the three distinct Aether visual identities and motion profiles."""
from pathlib import Path
import json
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
THEMES = {
    "warhammer": ROOT / "src/Aether/Themes/Warhammer/palette.json",
    "crimson": ROOT / "src/Aether/Themes/Crimson/palette.json",
    "warface": ROOT / "src/Aether/Themes/Warface/palette.json",
}

results: list[tuple[str, bool]] = []

def check(name: str, ok: bool) -> None:
    results.append((name, bool(ok)))
    print(("PASS | " if ok else "FAIL | ") + name)
    if not ok:
        raise SystemExit(1)

packs = {key: json.loads(path.read_text(encoding="utf-8")) for key, path in THEMES.items()}
check("Three valid built-in theme packs load", len(packs) == 3)
check("Each theme has a distinct body/heading font pairing", len({(p["visual"]["bodyFontFamily"], p["visual"]["headingFontFamily"]) for p in packs.values()}) == 3)
check("Warhammer carries imperial insignia and command language", "✠" in packs["warhammer"]["strings"]["brandSubtitle"] and "ЗА ИМПЕРАТОРА" == packs["warhammer"]["strings"]["launchVerb"])
check("Crimson carries its own red-protocol identity", "CRIMSON" in packs["crimson"]["strings"]["brandSubtitle"] and packs["crimson"]["motion"]["style"] == "crimson")
check("Warface carries tactical operations language", "TACTICAL" in packs["warface"]["strings"]["brandSubtitle"] and packs["warface"]["motion"]["style"] == "tactical")
check("All themes define bounded, independent motion profiles", all(50 <= p["motion"]["themeTransitionMs"] <= 600 and 50 <= p["motion"]["contentFadeMs"] <= 600 and 0 <= p["motion"]["staggerMs"] <= 80 and 50 <= p["motion"]["launchPulseMs"] <= 600 for p in packs.values()))
service = (ROOT / "src/Aether/Services/ThemeService.cs").read_text(encoding="utf-8")
shell = (ROOT / "src/Aether/Desktop/ShellWindow.xaml.cs").read_text(encoding="utf-8")
check("Theme service exposes theme-specific gradients and motion style", all(token in service for token in ("ThemeMotionStyle", "LinearGradientBrush", "ThemePanelSurfaceBrush", "ThemeHeaderSurfaceBrush")))
check("Theme transition implements imperial, crimson and tactical motion", all(token in shell for token in ('"imperial"', '"crimson"', '"tactical"', "ScaleTransform", "TranslateTransform")))
check("Library content uses per-item stagger and launch pulse", "CurrentMotion.StaggerMs" in shell and "PlayLaunchPulse" in shell and "CurrentMotion.LaunchPulseMs" in shell)
check("Theme-specific insignia and launch verb are applied", "BrandSigilText" in shell and "CurrentStrings.LaunchVerb" in shell)
check("Each pack supplies unique insignia, motto and section labels", len({p["strings"]["sigil"] for p in packs.values()}) == 3 and len({p["strings"]["brandMotto"] for p in packs.values()}) == 3 and all(all(key in p["strings"] for key in ("actionsHeader", "actionsHint", "filtersHeader", "monitorHeader", "mediaHeader")) for p in packs.values()))
check("Theme strings remain inside the bounded pack limit", all(len(value) <= 80 for p in packs.values() for value in p["strings"].values() if isinstance(value, str)))
check("Theme service publishes backdrop, emblem and header identity resources", all(token in service for token in ("ThemeBackdropBrush", "ThemeEmblemBrush", "ThemeHeaderPlateBrush", "ThemePanelCaptionBrush", "ThemeSigilText", "CreateBackdrop")))
check("Shell displays emblem watermark, motto and theme-specific monitoring/media labels", all(token in (ROOT / "src/Aether/Desktop/ShellWindow.xaml").read_text(encoding="utf-8") for token in ("ThemeBackdropEmblem", "BrandMottoText", "MonitorHeaderText", "MediaHeaderText")))
check("Primary add button receives the same pack-specific label as the empty-state button", "SidebarAddButton" in (ROOT / "src/Aether/Desktop/ShellWindow.xaml").read_text(encoding="utf-8") and 'FindName("SidebarAddButton")' in shell)
check("Every game row has a themed launch button wired to the guarded launch pipeline", "ThemeLaunchButtonText" in service and "ThemeLaunchButtonText" in (ROOT / "src/Aether/App.xaml").read_text(encoding="utf-8") and "ThemeLaunchButtonText" in (ROOT / "src/Aether/Desktop/ShellWindow.xaml").read_text(encoding="utf-8") and "LibraryItemLaunchButton_Click" in shell and "LaunchItem(item)" in shell)
check("Launch debounce only suppresses repeat clicks for the same game", "ReferenceEquals(_lastRowLaunchClickItem, item)" in shell and "_lastRowLaunchClickItem = item" in shell)
check("Shared buttons animate hover and pressed states", "IsMouseOver" in (ROOT / "src/Aether/App.xaml").read_text(encoding="utf-8") and "IsPressed" in (ROOT / "src/Aether/App.xaml").read_text(encoding="utf-8") and "ScaleTransform ScaleX=\"1.018\"" in (ROOT / "src/Aether/App.xaml").read_text(encoding="utf-8"))
app_xaml = (ROOT / "src/Aether/App.xaml").read_text(encoding="utf-8")
service = (ROOT / "src/Aether/Services/ThemeService.cs").read_text(encoding="utf-8")
shell_xaml = (ROOT / "src/Aether/Desktop/ShellWindow.xaml").read_text(encoding="utf-8")
check("Keyboard focus has a visible theme-aware outline", "IsKeyboardFocused" in app_xaml and "IsKeyboardFocusWithin" in shell_xaml and "AccentHover" in app_xaml)
check("Game titles use a dedicated high-contrast brush instead of generic body text", 'Foreground="{DynamicResource ThemeGameTitleBrush}"' in shell_xaml and 'Foreground="{DynamicResource TextMain}"' not in shell_xaml[shell_xaml.find('<TextBlock Grid.Column="1" Text="{Binding Title}"'):shell_xaml.find('</StackPanel>', shell_xaml.find('<TextBlock Grid.Column="1" Text="{Binding Title}"'))])
check("Each visual identity defines distinct title gradients, sigils and archive labels", all(token in service for token in ("titleLight", "titleDeep", 'imperial ? "✠"', 'crimson ? "◈"', '"⌖"', "ThemeGameKickerText")))
check("Game rows use themed title plates, metadata chips and animated hover rails", all(token in shell_xaml for token in ("ThemeGameTitlePlateBrush", "ThemeGameMetaPillBrush", "CardRail", "ScaleX=\"1.006\"")))
check("Poster placeholders and frames are theme-specific", all(token in shell_xaml for token in ("ThemeGamePosterFallbackText", "ThemeGamePosterFrameBrush", "ThemeGamePosterRailBrush")) and all(token in service for token in ("ThemeGamePosterBrush", "ThemeGamePosterFallbackText")))
check("Theme defaults include every library visual resource", all(f'x:Key="{key}"' in app_xaml for key in ("ThemeGameTitleBrush", "ThemeGameTitleGlow", "ThemeGameTitlePlateBrush", "ThemeGameCardBrush", "ThemeGameCardHoverBrush", "ThemeGameCardSelectedBrush", "ThemeGamePosterBrush", "ThemeGameMetaPillBrush")))
check("Theme ambient glow is dynamically bound and non-interactive", "ThemeAmbientGlowBrush" in app_xaml and "CreateAmbientGlow(palette)" in service and 'Grid.RowSpan="3" IsHitTestVisible="False"' in shell_xaml)
check("Theme ambient line follows active accent", "ThemeAmbientLineBrush" in service and "palette.Accent.R" in service)
for path in (ROOT / "src/Aether/App.xaml", ROOT / "src/Aether/Desktop/ShellWindow.xaml"):
    ET.parse(path)
check("WPF application and shell XAML remain well-formed", True)
passed = sum(1 for _, ok in results if ok)
print(f"RESULT | {passed}/{len(results)} PASS")
