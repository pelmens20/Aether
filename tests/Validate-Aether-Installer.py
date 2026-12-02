#!/usr/bin/env python3
"""Static checks for the per-user installer, uninstaller and GitHub release workflow."""
from pathlib import Path
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
checks: list[tuple[str, bool]] = []
def check(name: str, ok: bool) -> None:
    checks.append((name, bool(ok)))

def read(rel: str) -> str:
    path = ROOT / rel
    return path.read_text(encoding="utf-8-sig") if path.is_file() else ""

installer = read("Install-Aether.ps1")
uninstaller = read("Uninstall-Aether.ps1")
workflow = read(".github/workflows/release.yml")
readme = read("README.md")
install_doc = read("docs/69_INSTALLATION_AND_RELEASE_RU.md")

check("Installer script exists", bool(installer))
check("Uninstaller script exists", bool(uninstaller))
check("Installer supports both release package and source checkout", "Aether.exe" in installer and "src\\Aether\\Aether.csproj" in installer)
check("Source install publishes self-contained win-x64", "--self-contained true" in installer and "win-x64" in installer)
check("Missing SDK installation is opt-in and requires user confirmation", "Read-Host" in installer and "winget" in installer and "SkipSdkInstall" in installer)
check("Install is per-user and does not request elevation", "$env:LOCALAPPDATA" in installer and "RunAs" not in installer and "Start-Process -Verb RunAs" not in installer)
check("Installer verifies executable before switching install directory", installer.index("Package verification failed") < installer.index("Move-Item -LiteralPath $target") and "Installed executable verification failed" in installer)
check("Installer preserves app data and installs shortcuts", "%LOCALAPPDATA%\\Aether" in installer and "New-AetherShortcut" in installer)
check("Installer refuses to replace a running Aether process", "Get-Process -Name Aether" in installer and "Close Aether" in installer)
check("Uninstaller preserves user data by default", "if ($RemoveUserData" in uninstaller and "User data was kept" in uninstaller)
check("User data deletion requires explicit switch and typed confirmation", "$RemoveUserData" in uninstaller and "DELETE AETHER DATA" in uninstaller and "-RemoveUserData" in install_doc)
check("Release workflow is tag-triggered and has manual dispatch", "tags: ['v*']" in workflow and "workflow_dispatch" in workflow)
check("Release workflow publishes self-contained win-x64", "--runtime win-x64 --self-contained true" in workflow)
check("PowerShell parser is part of Windows release workflow", "Parser]::ParseFile" in workflow and "Install-Aether.ps1" in workflow and "Uninstall-Aether.ps1" in workflow)
check("Release workflow runs source validation and regression suites", all(token in workflow for token in ("Validate-Aether-Static.py", "Aether.HandleGuard.Tests.csproj", "Run-Aether-RegressionTests.ps1", "Run-Aether-ScannerIntegrationTests.ps1")))
check("Release workflow creates and uploads named ZIP", "Aether-win-x64.zip" in workflow and "upload-artifact@v4" in workflow)
check("Release workflow publishes GitHub Release from tags", "softprops/action-gh-release@v2" in workflow and "startsWith(github.ref, 'refs/tags/')" in workflow)
check("README and docs expose installation and visual system guides", "69_INSTALLATION_AND_RELEASE_RU.md" in readme and "70_VISUAL_DESIGN_SYSTEM_RU.md" in readme and "Install-Aether.ps1" in readme)
check("Install guide warns that WebView2 Runtime is separate", "WebView2 Runtime" in install_doc)

# Ensure the README banner is a valid, local SVG rather than a broken remote asset.
try:
    ET.parse(ROOT / "docs/assets/aether-github-banner.svg")
    svg_ok = True
except (ET.ParseError, OSError):
    svg_ok = False
check("GitHub README banner is valid SVG", svg_ok)

try:
    import yaml
    yaml.safe_load(workflow)
    yaml_ok = True
except Exception:
    yaml_ok = False
check("GitHub release workflow parses as YAML", yaml_ok)

failures = 0
for name, ok in checks:
    print(("PASS | " if ok else "FAIL | ") + name)
    failures += not ok
print(f"RESULT: {len(checks)-failures}/{len(checks)} PASS")
sys.exit(1 if failures else 0)
