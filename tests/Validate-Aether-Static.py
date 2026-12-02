#!/usr/bin/env python3
"""Current cumulative static gate for the Aether source tree.

The former monolithic validator described obsolete pre-3.18.10 scanner APIs. It is
preserved as Validate-Aether-Static-Legacy.py for historical reference; this entrypoint
runs the focused validators that match the actual cumulative source tree.
"""
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
VALIDATORS = [
    "tests/Validate-Aether-Documentation.py",
    "tests/Validate-Aether-Stage31812.py",
    "tests/Validate-Aether-Stage325.py",
    "tests/Validate-Aether-Theme-Identity.py",
    "tests/Validate-Aether-Installer.py",
    "tests/Validate-Aether-Stage327.py",
    "tests/Validate-Aether-Stage328.py",
]

failures = []
for relative in VALIDATORS:
    path = ROOT / relative
    print(f"\n===== {relative} =====", flush=True)
    if not path.is_file():
        print("[FAIL] validator file is missing", flush=True)
        failures.append((relative, "missing"))
        continue
    result = subprocess.run([sys.executable, str(path)], cwd=ROOT, text=True)
    if result.returncode != 0:
        failures.append((relative, f"exit={result.returncode}"))

print("\n===== CUMULATIVE SUMMARY =====")
if failures:
    for path, reason in failures:
        print(f"[FAIL] {path}: {reason}")
    print(f"CURRENT STATIC VALIDATION: FAIL ({len(failures)} validator(s))")
    sys.exit(1)

print(f"CURRENT STATIC VALIDATION: PASS ({len(VALIDATORS)} validator suites)")
sys.exit(0)
