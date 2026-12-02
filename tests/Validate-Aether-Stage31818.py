#!/usr/bin/env python3
"""Stage 3.18.18 validation for the cumulative incremental manifest chain."""
from __future__ import annotations

import hashlib
import re
import sys
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parents[1]
STAGES = tuple(range(12, 24))
checks: list[tuple[str, bool]] = []


def check(label: str, ok: bool) -> None:
    checks.append((label, bool(ok)))


def parse_manifest(stage: int) -> tuple[Path, dict[str, tuple[int, str]], bool]:
    path = ROOT / f"STAGE-3.18.{stage}-MANIFEST.txt"
    if not path.is_file():
        check(f"Stage 3.18.{stage} manifest exists", False)
        return path, {}, False

    entries: dict[str, tuple[int, str]] = {}
    valid = True
    self_reference_seen = False
    try:
        lines = path.read_text(encoding="utf-8-sig").splitlines()
    except OSError:
        check(f"Stage 3.18.{stage} manifest is readable", False)
        return path, {}, False

    for line_number, line in enumerate(lines, start=1):
        if "\t" not in line:
            continue
        fields = line.split("\t")
        if len(fields) != 3:
            valid = False
            continue

        relative, size_field, hash_field = fields
        if not relative or relative in entries:
            valid = False
            continue
        relative_path = PurePosixPath(relative)
        if relative_path.is_absolute() or ".." in relative_path.parts or "\\" in relative:
            valid = False
            continue
        if not re.fullmatch(r"[0-9]+ bytes", size_field):
            valid = False
            continue

        try:
            expected_size = int(size_field[:-6])
        except ValueError:
            valid = False
            continue

        if relative == path.name:
            if self_reference_seen or hash_field != "SHA-256 omitted (self-reference)":
                valid = False
            self_reference_seen = True
        elif not re.fullmatch(r"SHA-256 [0-9a-f]{64}", hash_field):
            valid = False

        entries[relative] = (expected_size, hash_field)

    check(f"Stage 3.18.{stage} manifest rows are well-formed and unique", valid)
    if self_reference_seen:
        declared_size = entries[path.name][0]
        check(f"Stage 3.18.{stage} self-reference records its final size", path.stat().st_size == declared_size)
    else:
        # Stage 3.18.16 and 3.18.17 have no self-reference row; their own
        # file integrity is anchored by the containing later-stage manifests.
        check(f"Stage 3.18.{stage} manifest self-reference policy is valid", stage in (16, 17))
    check(f"Stage 3.18.{stage} manifest contains a non-empty payload", len(entries) >= 6)
    return path, entries, valid


parsed: dict[int, tuple[Path, dict[str, tuple[int, str]], bool]] = {
    stage: parse_manifest(stage) for stage in STAGES
}

# The project continued through product-scope stages after 3.18.23. Their manifests
# remain part of the same incremental chain and supersede shared files from 3.18.
later_manifest_paths = [ROOT / name for name in (
    "STAGE-3.19.0-MANIFEST.txt",
    "STAGE-3.19.1-MANIFEST.txt",
    "STAGE-3.20-MANIFEST.txt",
    "STAGE-3.21-MANIFEST.txt",
    "STAGE-3.21.1-MANIFEST.txt",
    "STAGE-3.21.2-MANIFEST.txt",
    "STAGE-3.22-MANIFEST.txt",
    "STAGE-3.23-MANIFEST.txt",
    "STAGE-3.24-MANIFEST.txt",
    "STAGE-3.24.1-MANIFEST.txt",
    "STAGE-3.25-MANIFEST.txt",
)]
later_manifest_entries: list[dict[str, tuple[int, str]]] = []
for later_path in later_manifest_paths:
    entries: dict[str, tuple[int, str]] = {}
    if later_path.is_file():
        try:
            for line in later_path.read_text(encoding="utf-8-sig").splitlines():
                fields = line.split("\t")
                if len(fields) != 3 or not fields[1].endswith(" bytes"):
                    continue
                entries[fields[0]] = (int(fields[1][:-6]), fields[2])
        except (OSError, ValueError):
            entries = {}
    later_manifest_entries.append(entries)

# Resolve each historical payload entry to the newest later-stage manifest that
# lists the same path. This preserves immutable history while checking current bytes.
for stage in STAGES:
    manifest_path, entries, parse_ok = parsed[stage]
    if not parse_ok:
        check(f"Stage 3.18.{stage} payload matches its latest declared checksums", False)
        continue

    payload_ok = True
    payload_count = 0
    for relative, (expected_size, hash_field) in entries.items():
        if relative == manifest_path.name:
            continue

        expected_hash = hash_field.removeprefix("SHA-256 ")
        for later_stage in STAGES:
            if later_stage <= stage:
                continue
            later_entries = parsed[later_stage][1]
            if relative in later_entries:
                later_size, later_hash_field = later_entries[relative]
                # Self-reference rows are never valid overrides for another payload.
                if later_hash_field == "SHA-256 omitted (self-reference)":
                    payload_ok = False
                    continue
                expected_size = later_size
                expected_hash = later_hash_field.removeprefix("SHA-256 ")

        for later_entries in later_manifest_entries:
            if relative in later_entries:
                later_size, later_hash_field = later_entries[relative]
                if later_hash_field == "SHA-256 omitted (self-reference)":
                    payload_ok = False
                    continue
                expected_size = later_size
                expected_hash = later_hash_field.removeprefix("SHA-256 ")

        target = ROOT / relative
        try:
            payload = target.read_bytes()
            payload_ok = payload_ok and len(payload) == expected_size
            payload_ok = payload_ok and hashlib.sha256(payload).hexdigest() == expected_hash
        except OSError:
            payload_ok = False
        payload_count += 1

    check(
        f"Stage 3.18.{stage} payload resolves to current bytes through latest overrides",
        payload_ok and payload_count >= 5,
    )


legacy12 = (ROOT / "tests/Validate-Aether-Stage31812.py").read_text(encoding="utf-8-sig")
legacy13 = (ROOT / "tests/Validate-Aether-Stage31813.py").read_text(encoding="utf-8-sig")
legacy14 = (ROOT / "tests/Validate-Aether-Stage31814.py").read_text(encoding="utf-8-sig")
static_runner = (ROOT / "tests/Validate-Aether-Static.py").read_text(encoding="utf-8-sig")
chain_source = (ROOT / "tests/Validate-Aether-Stage31818.py").read_text(encoding="utf-8-sig")
workflow = (ROOT / ".github/workflows/plugin-worker-environment.yml").read_text(encoding="utf-8-sig")
check("Stage 3.18.12 validator recognizes overrides through Stage 3.25", "STAGE-3.25-MANIFEST.txt" in legacy12)
check("Stage 3.18.13 validator recognizes overrides through Stage 3.25", "STAGE-3.25-MANIFEST.txt" in legacy13)
check("Stage 3.18.14 validator recognizes overrides through Stage 3.25", "STAGE-3.25-MANIFEST.txt" in legacy14)
check("Cross-stage manifest resolver includes the Stage 3.19/3.20/3.22/3.25 payload chain", all(path.name in chain_source for path in later_manifest_paths))
check("Cumulative static gate runs Stage 3.18.17", '"tests/Validate-Aether-Stage31817.py"' in static_runner)
check("Cumulative static gate runs Stage 3.18.18", '"tests/Validate-Aether-Stage31818.py"' in static_runner)
check("Cumulative static gate runs Stage 3.18.22", '"tests/Validate-Aether-Stage31822.py"' in static_runner)
check("Cumulative static gate runs Stage 3.18.23", '"tests/Validate-Aether-Stage31823.py"' in static_runner)
check("Cumulative static gate runs Stage 3.18.19", '"tests/Validate-Aether-Stage31819.py"' in static_runner)
check("Windows CI watches and runs the Stage 3.18.18 validator", "tests/Validate-Aether-Stage31818.py" in workflow and "Run Stage 3.18.18 manifest chain validator" in workflow)
check("Windows CI is triggered by stage manifest or Stage 3.18.18 documentation changes", "STAGE-3.18.*-MANIFEST.txt" in workflow and "docs/42_STAGE3_18_18_MANIFEST_CHAIN_RU.md" in workflow)
check("Windows CI executes the Stage 3.18.22 active-process validator", "tests/Validate-Aether-Stage31822.py" in workflow and "Run Stage 3.18.22 active process limit validator" in workflow)
check("Windows CI executes the Stage 3.18.23 resource-governor validator", "tests/Validate-Aether-Stage31823.py" in workflow and "Run Stage 3.18.23 game resource governor validator" in workflow)
check("Windows CI executes the Stage 3.18.19 restricted-token validator", "tests/Validate-Aether-Stage31819.py" in workflow and "Run Stage 3.18.19 restricted-token validator" in workflow)

failed = 0
for label, passed in checks:
    print(("[PASS] " if passed else "[FAIL] ") + label)
    failed += not passed
print(f"RESULT: {len(checks) - failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
