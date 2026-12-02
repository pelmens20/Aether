#!/usr/bin/env python3
"""Stage 3.23 checks for data-only visual theme packs and live WPF theme resources."""
from pathlib import Path, PurePosixPath
import hashlib
import json
import math
import re
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
THEME_SERVICE_PATH = ROOT / "src/Aether/Services/ThemeService.cs"
THEME_SERVICE = THEME_SERVICE_PATH.read_text(encoding="utf-8-sig")
APP_XAML = (ROOT / "src/Aether/App.xaml").read_text(encoding="utf-8-sig")
SHELL_XAML_PATH = ROOT / "src/Aether/Desktop/ShellWindow.xaml"
SHELL_XAML = SHELL_XAML_PATH.read_text(encoding="utf-8-sig")
MUSIC_XAML_PATH = ROOT / "src/Aether/Integrations/Music/MusicPlayerControl.xaml"
MUSIC_XAML = MUSIC_XAML_PATH.read_text(encoding="utf-8-sig")
VIDEO_XAML_PATH = ROOT / "src/Aether/Desktop/VideoMiniPlayerWindow.xaml"
VIDEO_XAML = VIDEO_XAML_PATH.read_text(encoding="utf-8-sig")
DOC = ROOT / "docs/60_STAGE3_23_THEME_PACKS_RU.md"
MEDIA_DOC = (ROOT / "docs/54_MEDIA_AND_THEMES_RU.md").read_text(encoding="utf-8-sig")
INDEX = (ROOT / "docs/00_README.md").read_text(encoding="utf-8-sig")
DOC_VALIDATOR = (ROOT / "tests/Validate-Aether-Documentation.py").read_text(encoding="utf-8-sig")
STATIC = (ROOT / "tests/Validate-Aether-Static.py").read_text(encoding="utf-8-sig")
STAGE322_VALIDATOR = (ROOT / "tests/Validate-Aether-Stage322.py").read_text(encoding="utf-8-sig")
STAGE324_MANIFEST_PATHS = (ROOT / "STAGE-3.24-MANIFEST.txt", ROOT / "STAGE-3.24.1-MANIFEST.txt", ROOT / "STAGE-3.25-MANIFEST.txt")
WORKFLOW = (ROOT / ".github/workflows/plugin-worker-environment.yml").read_text(encoding="utf-8-sig")
MANIFEST_PATH = ROOT / "STAGE-3.23-MANIFEST.txt"

checks: list[tuple[str, bool]] = []

def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))

# Three complete theme packs: colors, typography, geometry and visual identity.
pack_data: dict[str, dict] = {}
for folder, theme_id, surface in (
    ("Warhammer", "warhammer", "imperial"),
    ("Crimson", "crimson", "crimson"),
    ("Warface", "warface", "tactical"),
):
    path = ROOT / "src/Aether/Themes" / folder / "palette.json"
    try:
        data = json.loads(path.read_text(encoding="utf-8-sig"))
        pack_data[theme_id] = data
        colors = data["colors"]
        visual = data["visual"]
        required_colors = {
            "accent", "accentHover", "windowBg", "panelBg", "panelBgElevated",
            "textMain", "textMuted", "textDim", "borderSubtle", "progressTrack", "success", "danger"
        }
        color_valid = set(colors) == required_colors and all(
            isinstance(value, str) and re.fullmatch(r"#[0-9A-Fa-f]{6}", value)
            for value in colors.values()
        )
        geometry_keys = {
            "panelRadius", "cardRadius", "buttonRadius", "posterRadius", "panelPadding",
            "cardPaddingX", "cardPaddingY", "buttonPaddingX", "buttonPaddingY", "borderThickness"
        }
        geometry_valid = geometry_keys.issubset(visual) and all(
            isinstance(visual[key], (int, float)) and math.isfinite(visual[key])
            for key in geometry_keys
        )
        valid = (
            data.get("schemaVersion") == 1
            and data.get("id") == theme_id
            and isinstance(data.get("displayName"), str)
            and 1 <= len(data["displayName"]) <= 64
            and color_valid
            and geometry_valid
            and visual.get("surfaceStyle") == surface
            and isinstance(visual.get("accentGlow"), bool)
            and visual.get("bodyFontFamily") in {"Segoe UI", "Segoe UI Variable", "Bahnschrift"}
            and visual.get("headingFontFamily") in {"Georgia", "Segoe UI Variable", "Bahnschrift"}
        )
        check(f"{theme_id}: complete schema-v1 palette and visual pack", valid)
    except (OSError, ValueError, KeyError, TypeError):
        check(f"{theme_id}: complete schema-v1 palette and visual pack", False)

check("Three built-in themes have distinct visual profiles", len(pack_data) == 3 and len({
    (p["visual"]["surfaceStyle"], p["visual"]["panelRadius"], p["visual"]["bodyFontFamily"])
    for p in pack_data.values()
}) == 3)

# Loader is constrained to known pack IDs, bounded files, strict version and allowed values.
for label, token in (
    ("User overrides are loaded from the Aether data directory", 'Path.Combine(SettingsService.AppDir, "Themes", folderName, "palette.json")'),
    ("Bundled theme pack is the fallback candidate", 'Path.Combine(AppContext.BaseDirectory, "Themes", folderName, "palette.json")'),
    ("Theme folder names come from a fixed allowlist", 'private static readonly IReadOnlyDictionary<string, string> ThemeFolders'),
    ("Theme JSON size is capped at 32 KiB", "info.Length is <= 0 or > 32 * 1024"),
    ("Unknown JSON fields are rejected", "UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow"),
    ("Schema version and matching pack ID are validated", "pack.SchemaVersion != 1" in THEME_SERVICE and "pack.Id, expectedId" in THEME_SERVICE),
    ("Theme fonts are constrained to allowlists", "AllowedBodyFonts" in THEME_SERVICE and "AllowedHeadingFonts" in THEME_SERVICE),
    ("Color values must be strict #RRGGBB", '"^#[0-9A-Fa-f]{6}$"' in THEME_SERVICE),
    ("Visual metrics are finite and bounded", "double.IsFinite(value)" in THEME_SERVICE and "ValidateRange(v.PanelRadius" in THEME_SERVICE),
    ("Invalid user packs fall back instead of crashing the host", "trying fallback" in THEME_SERVICE and "return fallback;" in THEME_SERVICE),
    ("Themes do not load XAML, assemblies, scripts or executable code", "Assembly.Load" not in THEME_SERVICE and "XamlReader" not in THEME_SERVICE and "Process.Start" not in THEME_SERVICE),
    ("Theme selection is saved using safe SettingsService persistence", "SettingsService.TrySave()" in THEME_SERVICE),
):
    if isinstance(token, bool):
        ok = token
    else:
        ok = token in THEME_SERVICE if label not in ("User overrides are loaded from the Aether data directory", "Bundled theme pack is the fallback candidate") else token in THEME_SERVICE
    check(label, ok)

# Shared DynamicResource surface reaches the complete minimal-shell experience.
required_resources = (
    "ThemeBodyFontFamily", "ThemeHeadingFontFamily", "PanelCornerRadius", "CardCornerRadius",
    "ButtonCornerRadius", "PosterCornerRadius", "PanelPadding", "CardPadding", "ButtonPadding",
    "ThemePanelSurfaceBrush", "ThemeCardSurfaceBrush", "ThemeHeaderSurfaceBrush",
    "ThemePanelBorderBrush", "ThemePanelShadow", "ThemeHeaderAccentWidth"
)
check("App.xaml contains usable base values for every visual theme resource", all(
    f'x:Key="{key}"' in APP_XAML for key in required_resources
))
check("Compiled WPF XAML uses CLR-mapped sys:Double instead of unsupported XAML 2009 x:Double", 'xmlns:sys="clr-namespace:System;assembly=mscorlib"' in APP_XAML and APP_XAML.count("<sys:Double") == 2 and "<x:Double" not in APP_XAML)
check("Main shell consumes theme fonts and surface resources", all(
    token in SHELL_XAML for token in (
        'FontFamily="{DynamicResource ThemeBodyFontFamily}"',
        'Background="{DynamicResource ThemeHeaderSurfaceBrush}"',
        'Background="{DynamicResource ThemePanelSurfaceBrush}"',
        'CornerRadius="{DynamicResource PanelCornerRadius}"',
        'CornerRadius="{DynamicResource CardCornerRadius}"',
        'CornerRadius="{DynamicResource PosterCornerRadius}"'
    )
))
check("Music widget consumes theme card surface, geometry and shadow", all(
    token in MUSIC_XAML for token in (
        "ThemeCardSurfaceBrush", "ThemePanelBorderBrush", "CardCornerRadius", "CardPadding", "ThemePanelShadow"
    )
))
check("Video player consumes live theme resources without hard-coded colors", all(
    token in VIDEO_XAML for token in (
        "DynamicResource WindowBg", "DynamicResource ThemeCardSurfaceBrush", "DynamicResource ThemePanelSurfaceBrush",
        "DynamicResource ThemePanelBorderBrush", "DynamicResource ThemeBodyFontFamily", "DynamicResource ButtonPadding"
    )
) and not re.search(r"#[0-9A-Fa-f]{6,8}", VIDEO_XAML))
check("Theme service exposes display name from the selected loaded pack", "_currentDisplayName = palette.DisplayName" in THEME_SERVICE and "return _currentDisplayName;" in THEME_SERVICE)

# All XAML documents remain well-formed.
for label, path in (
    ("App.xaml parses", ROOT / "src/Aether/App.xaml"),
    ("ShellWindow.xaml parses", SHELL_XAML_PATH),
    ("MusicPlayerControl.xaml parses", MUSIC_XAML_PATH),
    ("VideoMiniPlayerWindow.xaml parses", VIDEO_XAML_PATH),
):
    try:
        ET.parse(path)
        check(label, True)
    except ET.ParseError:
        check(label, False)

# Documentation and validator chain.
check("Theme guide documents override location, schema, constraints and fallback", DOC.is_file() and all(
    token in DOC.read_text(encoding="utf-8-sig") for token in (
        "schemaVersion", "%LOCALAPPDATA%", "32 КиБ", "fallback", "DLL", "XAML"
    )
))
check("Documentation index links the theme guide", "60_STAGE3_23_THEME_PACKS_RU.md" in INDEX)
check("Media guide accurately describes three data-only theme packs", all(
    token in MEDIA_DOC for token in ("Stage 3.23", "Warhammer", "Crimson", "Warface", "palette.json", "data-only")
))
check("Documentation validator includes the theme guide", "60_STAGE3_23_THEME_PACKS_RU.md" in DOC_VALIDATOR)
check("Cumulative static gate runs Stage 3.23 validator", '"tests/Validate-Aether-Stage323.py"' in STATIC)
check("Stage 3.22 validator resolves later Stage 3.23-3.25 payload overrides", "STAGE-3.23-MANIFEST.txt" in STAGE322_VALIDATOR and "overrides.get(relative)" in STAGE322_VALIDATOR)
check("Windows CI watches visual pack inputs and executes Stage 3.23 validator", all(
    token in WORKFLOW for token in (
        "STAGE-3.23-MANIFEST.txt", "src/Aether/Services/ThemeService.cs", "src/Aether/Themes/**",
        "tests/Validate-Aether-Stage323.py", "Run Stage 3.23 visual theme pack validator"
    )
))

# C# lexical delimiters; this is structural validation, not compilation.
try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    source = THEME_SERVICE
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
    check("ThemeService C# lexical delimiters are balanced", valid and not stack)
except ImportError:
    check("Pygments is installed for ThemeService lexical validation", False)

# Later increments may intentionally replace Stage 3.23 payloads. Resolve the newest
# known Stage 3.24 manifest override without weakening checks for untouched files.
later_overrides: dict[str, tuple[int, str]] = {}
later_manifest_ok = all(path.is_file() for path in STAGE324_MANIFEST_PATHS)
if later_manifest_ok:
    try:
        for later_manifest_path in STAGE324_MANIFEST_PATHS:
            for line in later_manifest_path.read_text(encoding="utf-8-sig").splitlines():
                fields = line.split("\t")
                if len(fields) == 3 and fields[1].endswith(" bytes"):
                    later_overrides[fields[0]] = (int(fields[1][:-6]), fields[2])
    except (OSError, ValueError):
        later_manifest_ok = False

# Stage 3.23 manifest exact payload verification.
manifest_ok = MANIFEST_PATH.is_file()
self_size_ok = False
payload_count = 0
seen: set[str] = set()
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
        safe = PurePosixPath(relative)
        if relative in seen or safe.is_absolute() or ".." in safe.parts or "\\" in relative:
            manifest_ok = False
            continue
        seen.add(relative)
        try:
            expected_size = int(size_field[:-6])
            override = later_overrides.get(relative)
            if override is not None:
                expected_size, hash_field = override
            target = ROOT / relative
            if relative == MANIFEST_PATH.name:
                self_size_ok = target.stat().st_size == expected_size and hash_field == "SHA-256 omitted (self-reference)"
                entries[relative] = (expected_size, hash_field)
                continue
            payload = target.read_bytes()
            valid_hash = bool(re.fullmatch(r"SHA-256 [0-9a-f]{64}", hash_field))
            manifest_ok = manifest_ok and valid_hash and len(payload) == expected_size
            manifest_ok = manifest_ok and hashlib.sha256(payload).hexdigest() == hash_field.removeprefix("SHA-256 ")
            entries[relative] = (expected_size, hash_field)
            payload_count += 1
        except (OSError, ValueError):
            manifest_ok = False
required_payloads = {
    ".github/workflows/plugin-worker-environment.yml", "README.md", "docs/00_README.md", "docs/06_ROADMAP.md",
    "docs/51_USER_GUIDE_RU.md", "docs/52_DEVELOPER_GUIDE_RU.md", "docs/54_MEDIA_AND_THEMES_RU.md",
    "docs/60_STAGE3_23_THEME_PACKS_RU.md", "src/Aether/App.xaml", "src/Aether/Desktop/ShellWindow.xaml",
    "src/Aether/Desktop/VideoMiniPlayerWindow.xaml", "src/Aether/Integrations/Music/MusicPlayerControl.xaml",
    "src/Aether/Services/ThemeService.cs", "src/Aether/Themes/Warhammer/palette.json",
    "src/Aether/Themes/Crimson/palette.json", "src/Aether/Themes/Warface/palette.json",
    "tests/Validate-Aether-Documentation.py", "tests/Validate-Aether-Static.py",
    "tests/Validate-Aether-Stage31812.py", "tests/Validate-Aether-Stage31813.py",
    "tests/Validate-Aether-Stage31814.py", "tests/Validate-Aether-Stage31818.py",
    "tests/Validate-Aether-Stage320.py", "tests/Validate-Aether-Stage321.py",
    "tests/Validate-Aether-Stage3211.py", "tests/Validate-Aether-Stage3212.py",
    "tests/Validate-Aether-Stage322.py", "tests/Validate-Aether-Stage323.py"
}
check("Stage 3.23 manifest covers every changed/new project file", required_payloads.issubset(entries))
check("Stage 3.23 manifest contains unique safe paths and exact SHA-256 values", manifest_ok and payload_count == len(required_payloads))
check("Stage 3.23 manifest records exact self-size", self_size_ok)
check("Stage 3.24, 3.24.1 and 3.25 override manifests are available for superseded Stage 3.23 payloads", later_manifest_ok)

failures = 0
for label, passed in checks:
    print(("PASS | " if passed else "FAIL | ") + label)
    failures += not passed
print(f"RESULT: {len(checks) - failures}/{len(checks)} PASS")
sys.exit(1 if failures else 0)
