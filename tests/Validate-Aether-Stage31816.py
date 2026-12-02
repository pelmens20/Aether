#!/usr/bin/env python3
"""Static contract checks for strict Stage 3.18.16 worker IPC framing."""
from pathlib import Path
import hashlib
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
checks = []
def check(name, condition):
    checks.append((name, bool(condition)))
def read(path):
    p = ROOT / path
    return p.read_text(encoding="utf-8-sig") if p.is_file() else ""

host = read("src/Aether/Plugins/PluginWorkerHost.cs")
manager = read("src/Aether/Plugins/PluginManager.cs")
tests = read("tests/Aether.PluginWorker.Tests/Program.cs")
ci = read(".github/workflows/plugin-worker-environment.yml")
docs = read("docs/40_STAGE3_18_16_STRICT_PLUGIN_IPC_RU.md")

check("IPC validates messages before serialization", "ValidateMessage(message);" in host and host.index("ValidateMessage(message);") < host.index("JsonSerializer.SerializeToUtf8Bytes(message") )
check("IPC validates deserialized messages", "ValidateMessage(message);" in host and "JsonSerializer.Deserialize<PluginWorkerMessage>" in host)
check("IPC rejects unsupported protocol versions", "message.ProtocolVersion != 1" in host)
check("IPC uses a closed message-kind allowlist", all(f'"{kind}"' in host for kind in ("auth", "start", "ready", "stop", "stopped", "failed")) and "_ => false" in host)
check("Auth message is restricted to token field", '"auth" => Bounded(message.Token, 64)' in host)
check("Authentication token is Base64 for exactly 32 bytes", "Convert.FromBase64String(message.Token!).Length != 32" in host)
check("Start message requires bounded plugin identity and paths", '"start" => Empty(message.Token) && Bounded(message.PluginId, 64)' in host and 'Bounded(message.DataDirectory, 32768)' in host)
check("Lifecycle messages reject unrelated payload fields", '"ready" or "stop" or "stopped"' in host and 'Empty(message.Error)' in host)
check("Failure diagnostic is bounded and control-character-free", 'message.Error.Length <= 512' in host and '!message.Error.Any(char.IsControl)' in host)
check("Unknown kinds and extra fields are rejected", "_ => false" in host and "unsupported fields or invalid values" in host)
check("Frame size remains bounded", "MaximumFrameBytes = 64 * 1024" in host and "payload.Length > MaximumFrameBytes" in host)
check("Partial frame reads remain detected", "headerBytes != header.Length" in host and "payloadBytes != payload.Length" in host)
check("Worker and host continue using the same protocol type", "PluginWorkerProtocol.ReadAsync" in host and "PluginWorkerProtocol.WriteAsync" in host)
check("IPC failure path returns nonzero worker status", "return 30;" in host and 'Kind = "failed"' in host)
check("Windows CI executes the cumulative static gate", "tests/Validate-Aether-Static.py" in ci)
check("Windows CI executes the dedicated worker test harness", "Aether.PluginWorker.Tests.csproj" in ci)
check("Documentation describes strict message schemas", "закрытый набор типов" in docs and "32 байта" in docs)

# Ensure the previous stage's manifest is still internally consistent after the shared host file update.
manifest = read("STAGE-3.18.15-MANIFEST.txt")
manifest_ok = bool(manifest)
superseded_paths = set()
for later_manifest_name in ("STAGE-3.18.17-MANIFEST.txt", "STAGE-3.18.18-MANIFEST.txt", "STAGE-3.18.19-MANIFEST.txt"):
    for later_line in read(later_manifest_name).splitlines():
        later_fields = later_line.split("\t")
        if len(later_fields) == 3 and later_fields[1].endswith(" bytes"):
            superseded_paths.add(later_fields[0])
for line in manifest.splitlines():
    fields = line.split("\t")
    if len(fields) != 3 or fields[0] == "STAGE-3.18.15-MANIFEST.txt" or not fields[1].endswith(" bytes"):
        continue
    if fields[0] in superseded_paths:
        continue
    target = ROOT / fields[0]
    try:
        data = target.read_bytes()
        manifest_ok &= len(data) == int(fields[1][:-6]) and hashlib.sha256(data).hexdigest() == fields[2].replace("SHA-256 ", "", 1)
    except (OSError, ValueError):
        manifest_ok = False
check("Stage 3.18.15 payload manifest remains consistent", manifest_ok)

failed = 0
for name, passed in checks:
    print(("[PASS] " if passed else "[FAIL] ") + name)
    failed += not passed
print(f"RESULT: {len(checks)-failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
