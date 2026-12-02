#!/usr/bin/env python3
"""Stage 3.27 productization and visual polish source/manifest gate."""
from pathlib import Path, PurePosixPath
import hashlib
import re
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
MANIFEST = ROOT / "STAGE-3.27-MANIFEST.txt"
LATER_MANIFEST = ROOT / "STAGE-3.28-MANIFEST.txt"
checks: list[tuple[str, bool]] = []
def check(name: str, ok: bool) -> None:
    checks.append((name, bool(ok)))

def read(rel: str) -> str:
    path = ROOT / rel
    return path.read_text(encoding="utf-8-sig") if path.is_file() else ""

required = (
    "README.md", "Install-Aether.ps1", "Uninstall-Aether.ps1", "CONTRIBUTING.md", "SECURITY.md",
    "docs/69_INSTALLATION_AND_RELEASE_RU.md", "docs/70_VISUAL_DESIGN_SYSTEM_RU.md",
    "docs/71_STAGE3_27_GITHUB_RELEASE_AND_THEME_POLISH_RU.md",
    ".github/workflows/release.yml", ".github/PULL_REQUEST_TEMPLATE.md",
    ".github/ISSUE_TEMPLATE/bug_report.yml", ".github/ISSUE_TEMPLATE/feature_request.yml",
    "docs/assets/aether-github-banner.svg", "tests/Validate-Aether-Installer.py",
)
for rel in required:
    check(f"Stage 3.27 payload exists: {rel}", (ROOT / rel).is_file())

for rel in ("src/Aether/App.xaml", "src/Aether/Desktop/ShellWindow.xaml"):
    try:
        ET.parse(ROOT / rel)
        check(f"WPF XAML parses: {rel}", True)
    except (OSError, ET.ParseError):
        check(f"WPF XAML parses: {rel}", False)

workflow = read(".github/workflows/release.yml")
try:
    import yaml
    yaml.safe_load(workflow)
    yaml_ok = True
except Exception:
    yaml_ok = False
check("Release workflow parses as YAML", yaml_ok)
check("Release workflow is Windows x64 self-contained and tag driven", all(token in workflow for token in ("windows-latest", "--runtime win-x64 --self-contained true", "tags: ['v*']", "Aether-win-x64.zip")))
check("README identifies current baseline and all three themes", all(token in read("README.md") for token in ("Stage 3.28", "Warhammer", "Crimson", "Warface", "Install-Aether.ps1")))
check("Theme ambience is accent-derived and non-interactive", "CreateAmbientGlow(palette)" in read("src/Aether/Services/ThemeService.cs") and 'Grid.RowSpan="3" IsHitTestVisible="False"' in read("src/Aether/Desktop/ShellWindow.xaml"))
try:
    from pygments import lex
    from pygments.lexers import CSharpLexer
    from pygments.token import Token
    code = read("src/Aether/Services/ThemeService.cs")
    stack: list[str] = []
    pairs = {")": "(", "]": "[", "}": "{"}
    valid = True
    for token_type, value in lex(code, CSharpLexer()):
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
    check("ThemeService C# delimiters are balanced", valid and not stack)
except ImportError:
    check("Pygments is available for ThemeService lexical validation", False)

later_overrides: dict[str, tuple[int, str]] = {}
if LATER_MANIFEST.is_file():
    for later_line in LATER_MANIFEST.read_text(encoding="utf-8-sig").splitlines():
        later_fields = later_line.split("\t")
        if len(later_fields) == 3 and later_fields[1].endswith(" bytes") and later_fields[0] != LATER_MANIFEST.name:
            later_hash = re.fullmatch(r"SHA-256 ([0-9a-f]{64})", later_fields[2])
            if later_hash:
                later_overrides[later_fields[0]] = (int(later_fields[1][:-6]), later_hash.group(1))

manifest_ok = MANIFEST.is_file()
self_size_ok = False
payload_count = 0
seen: set[str] = set()
if manifest_ok:
    for line in MANIFEST.read_text(encoding="utf-8-sig").splitlines():
        fields = line.split("\t")
        if len(fields) != 3 or not fields[1].endswith(" bytes"):
            continue
        relative, size_text, hash_field = fields
        safe = PurePosixPath(relative)
        if relative in seen or safe.is_absolute() or ".." in safe.parts or "\\" in relative:
            manifest_ok = False
            continue
        seen.add(relative)
        try:
            expected_size = int(size_text[:-6])
            target = ROOT / relative
            if relative == MANIFEST.name:
                self_size_ok = target.stat().st_size == expected_size and hash_field == "SHA-256 omitted (self-reference)"
                continue
            match = re.fullmatch(r"SHA-256 ([0-9a-f]{64})", hash_field)
            if relative in later_overrides:
                expected_size, expected_hash = later_overrides[relative]
            else:
                expected_hash = match.group(1) if match else ""
            if not expected_hash or not target.is_file():
                manifest_ok = False
                continue
            payload = target.read_bytes()
            manifest_ok = manifest_ok and len(payload) == expected_size and hashlib.sha256(payload).hexdigest() == expected_hash
            payload_count += 1
        except (OSError, ValueError):
            manifest_ok = False
check("Stage 3.27 manifest validates exact payload sizes and SHA-256", manifest_ok and payload_count >= len(required))
check("Stage 3.27 manifest records its exact self-size", self_size_ok)

failures = 0
for label, passed in checks:
    print(("PASS | " if passed else "FAIL | ") + label)
    failures += not passed
print(f"RESULT: {len(checks)-failures}/{len(checks)} PASS")
sys.exit(1 if failures else 0)
