#!/usr/bin/env python3
"""Technical static checks for Aether (no .NET required)."""
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parents[1]
SRC = ROOT / "src" / "Aether"
failed = 0
passed = 0

def ok(cond, msg):
    global failed, passed
    if cond:
        passed += 1
    else:
        failed += 1
        print("FAIL:", msg)

ok(SRC.is_dir(), "src/Aether exists")
cs = list(SRC.rglob("*.cs"))
ok(len(cs) >= 20, f"enough .cs files ({len(cs)})")

required = [
    "Core/SettingsService.cs",
    "Core/GameSessionService.cs",
    "Core/ProcessWatchService.cs",
    "Launcher/SteamScanner.cs",
    "Launcher/EpicScanner.cs",
    "Launcher/LibraryScanService.cs",
    "Launcher/ProcessLaunchService.cs",
    "Services/ThemeService.cs",
    "Services/LogService.cs",
    "Services/HealthCheckService.cs",
    "System/PerformanceService.cs",
    "Integrations/Music/MediaSessionService.cs",
]
for rel in required:
    ok((SRC / rel).is_file(), f"required {rel}")

for path in cs:
    text = path.read_text(encoding="utf-8", errors="replace")
    ok(text.count("{") == text.count("}"), f"braces {path.relative_to(SRC)}")
    if path.name == "App.xaml.cs":
        ok("System.Windows.Application" in text, "App inherits System.Windows.Application")

# ScanResult has EaAdded
lib = (SRC / "Launcher/LibraryScanService.cs").read_text(encoding="utf-8")
ok("EaAdded" in lib, "LibraryScanService EaAdded")
ok("EaAppScanner" in lib, "LibraryScanService uses EaAppScanner")

# Settings atomic save
settings = (SRC / "Core/SettingsService.cs").read_text(encoding="utf-8")
ok(".tmp" in settings and ".bak" in settings, "settings tmp/bak recovery")

print(f"passed={passed} failed={failed}")
sys.exit(1 if failed else 0)
