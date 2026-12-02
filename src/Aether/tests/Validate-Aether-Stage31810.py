from pathlib import Path
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
SCANNER = (ROOT / "Launcher/AdditionalStoreScanner.cs").read_text(encoding="utf-8-sig")
HANDLE_GUARD = (ROOT / "Launcher/AdditionalStoreHandleGuard.cs").read_text(encoding="utf-8-sig")
GAME_SCAN = (ROOT / "Launcher/GameLibraryScanner.cs").read_text(encoding="utf-8-sig")
BATTLE_NET_FACADE = (ROOT / "Launcher/BattleNetScanner.cs").read_text(encoding="utf-8-sig")
EA_FACADE = (ROOT / "Launcher/EaAppScanner.cs").read_text(encoding="utf-8-sig")
UBISOFT_FACADE = (ROOT / "Launcher/UbisoftScanner.cs").read_text(encoding="utf-8-sig")
TESTS = (ROOT / "tests/Aether.ScannerIntegration.Tests/Program.cs").read_text(encoding="utf-8-sig")
TEST_PROJECT = ROOT / "tests/Aether.ScannerIntegration.Tests/Aether.ScannerIntegration.Tests.csproj"
APP_PROJECT = ROOT / "Aether.csproj"

checks = {
    "Battle.net scanner reads product.db only through guarded absolute-handle helper":
        "TryReadBattleNetProductDatabase(" in SCANNER and "File.ReadAllBytes" not in SCANNER,
    "Battle.net parser rejects malformed top-level data without returning partial products":
        "TryParseBattleNetProductDatabase(" in SCANNER and "products = Array.Empty<BattleNetProductRecord>();" in SCANNER,
    "Battle.net protobuf parser consumes the complete message after reaching wanted-field limit":
        "while (offset < message.Length)" in SCANNER,
    "Battle.net protobuf parser bounds repeated product records":
        "MaxBattleNetProducts, cancellationToken" in SCANNER,
    "Battle.net protobuf parser rejects invalid protobuf tags and wire types":
        "tag > uint.MaxValue" in SCANNER and "unsupported wire type" in SCANNER,
    "Battle.net protobuf parser uses strict UTF-8 decoding":
        "new(false, true)" in SCANNER and "DecoderFallbackException" in SCANNER,
    "Battle.net protobuf parser bounds string/path sizes":
        "field.Length > 131_040" in SCANNER and "candidate.Length > 32_760" in SCANNER,
    "Battle.net duplicate product codes are reserved only after directory validation":
        SCANNER.index("TryValidateInstallDirectory(product.InstallPath") < SCANNER.index("!seenCodes.Add(product.ProductCode)"),
    "All additional-store registry roots are checked through handle-based directory validation":
        SCANNER.count("TryValidateInstallDirectory(installDirectory, cancellationToken") >= 3,
    "EA installerdata.xml is read through the guarded relative-handle helper":
        "TryReadEaInstallerContentIds(" in SCANNER and "XmlReader.Create(manifest" not in SCANNER,
    "EA discovery preserves legacy Origin registry roots":
        "SOFTWARE\\Origin" in SCANNER and "SOFTWARE\\WOW6432Node\\Origin" in SCANNER,
    "EA DisplayIcon fallback is parsed as an absolute EXE and guarded before use":
        "TryParseDisplayIconExecutable" in SCANNER and "ReadRawValue(entry, \"DisplayIcon\")" in SCANNER
        and "TryOpenEaExecutable" in SCANNER and "TryOpenExecutableWithinDirectory" in SCANNER,
    "EA known executable fallback uses PE validation and guarded executable lease":
        "TryOpenExecutableWithinDirectory(" in SCANNER and "GuardedExecutableLease" in SCANNER,
    "Rockstar known executable candidates use guarded PE validation":
        "TryOpenKnownExecutable(" in SCANNER and "RockstarKnownExecutables, cancellationToken" in SCANNER,
    "AdditionalStoreScanner has no direct File.Exists or FileInfo-based executable probes":
        "File.Exists(" not in SCANNER and "Directory.Exists(" not in SCANNER and "new FileInfo(" not in SCANNER,
    "AdditionalStoreScanner has no path-based XML or bulk file reads":
        "XDocument.Load" not in SCANNER and "File.ReadAllBytes" not in SCANNER,
    "Legacy Battle.net scanner delegates to the guarded shared pipeline":
        "AdditionalStoreScanner.ScanBattleNet(cancellationToken)" in BATTLE_NET_FACADE,
    "Legacy EA scanner delegates to the guarded shared pipeline":
        "AdditionalStoreScanner.ScanEaApp(cancellationToken)" in EA_FACADE,
    "EA compatibility facade exposes the guarded asynchronous scan":
        "AdditionalStoreScanner.ScanEaAppAsync(cancellationToken)" in EA_FACADE,
    "Legacy Ubisoft scanner delegates to the guarded shared pipeline":
        "AdditionalStoreScanner.ScanUbisoftConnect(cancellationToken)" in UBISOFT_FACADE,
    "Legacy LibraryScanService still routes additional stores through guarded facades":
        all(x in (ROOT / "Launcher/LibraryScanService.cs").read_text(encoding="utf-8-sig")
            for x in ["BattleNetScanner.Scan()", "UbisoftScanner.Scan()", "EaAppScanner.Scan()"]),
    "Unified game scan invokes each additional-store adapter":
        all(x in GAME_SCAN for x in ["AdditionalStoreScanner.ScanBattleNet", "AdditionalStoreScanner.ScanUbisoftConnect", "AdditionalStoreScanner.ScanEaApp", "AdditionalStoreScanner.ScanRockstar"]),
    "Async EA parser remains available and reuses the bounded synchronous XML policy":
        "TryParseEaInstallerDataAsync" in HANDLE_GUARD and "TryParseEaInstallerData(" in HANDLE_GUARD,
    "Unified async scan invokes async EA adapter with cancellation propagation":
        "ScanAllAsync" in GAME_SCAN and "AdditionalStoreScanner.ScanEaAppAsync" in GAME_SCAN,
    "EA async adapter uses guarded async installer manifest reading":
        "ScanEaAppAsync" in SCANNER and "TryReadEaInstallerContentIdsAsync" in SCANNER,
    "WPF scan entry point awaits the async unified scan":
        "GameLibraryScanner.ScanAllAsync(vkPlayRoot, cancellationToken)" in (ROOT / "Desktop/ShellWindow.xaml.cs").read_text(encoding="utf-8-sig"),
    "Battle.net pure parser is visible only to the friend test assembly":
        "internal static bool TryParseBattleNetProductDatabase" in SCANNER and "InternalsVisibleTo(\"Aether.ScannerIntegration.Tests\")" in (ROOT / "Properties/AssemblyInfo.cs").read_text(encoding="utf-8"),
    "Main project excludes nested test harness C# sources":
        'Compile Remove="tests/**/*.cs"' in APP_PROJECT.read_text(encoding="utf-8"),
    "Dedicated integration harness references the application project":
        '<ProjectReference Include="../../Aether.csproj" />' in TEST_PROJECT.read_text(encoding="utf-8"),
    "Regression harness covers strict protobuf malformed-tail and count overflow":
        "TestBattleNetMalformedTail" in TESTS and "TestBattleNetMalformedNestedRecord" in TESTS and "TestBattleNetTooManyProducts" in TESTS,
    "Regression harness covers safe EA DisplayIcon parsing":
        "TestEaDisplayIconValid" in TESTS and "TestEaDisplayIconRejectsUnsafeValues" in TESTS,
    "Regression harness covers DTD rejection, byte boundary, UTF-16 overflow and no-partial-results":
        all(x in TESTS for x in ["TestEaRejectsDtd", "TestEaExactByteLimit", "TestEaUtf16ByteOverflow", "ids.Count == 0"]),
    "Regression harness covers async EOF-probe cancellation and caller stream ownership":
        "TestEaAsyncBoundaryCancellation" in TESTS and "stream.CanRead" in TESTS,
    "Regression harness covers async short reads and source failures without partial IDs":
        "TestEaAsyncShortReads" in TESTS and "TestEaAsyncReadFailureNoPartialResults" in TESTS
        and "Synthetic source failure" in TESTS,
    "Windows regression harness covers guarded EA and Battle.net filesystem integration":
        "TestEaGuardedFileIntegration" in TESTS and "TestBattleNetGuardedFileIntegration" in TESTS,
    "Windows regression harness covers executable PE lease validation":
        "TestGuardedExecutableLease" in TESTS and "TryOpenExecutableWithinDirectory" in TESTS,
    "PowerShell runner checks .NET SDK and propagates test exit status":
        "Get-Command dotnet" in (ROOT / "tests/Run-Aether-ScannerIntegrationTests.ps1").read_text(encoding="utf-8") and "$LASTEXITCODE" in (ROOT / "tests/Run-Aether-ScannerIntegrationTests.ps1").read_text(encoding="utf-8"),
    "Windows CI builds the WPF app and runs scanner integration tests":
        "dotnet build Aether.csproj" in (ROOT / ".github/workflows/additional-store-guarded-pipeline.yml").read_text(encoding="utf-8") and "Run-Aether-ScannerIntegrationTests.ps1" in (ROOT / ".github/workflows/additional-store-guarded-pipeline.yml").read_text(encoding="utf-8"),
    "CI path filters include async scan orchestration and the WPF caller":
        "Launcher/GameLibraryScanner.cs" in (ROOT / ".github/workflows/additional-store-guarded-pipeline.yml").read_text(encoding="utf-8")
        and "Desktop/ShellWindow.xaml.cs" in (ROOT / ".github/workflows/additional-store-guarded-pipeline.yml").read_text(encoding="utf-8"),
}

try:
    ET.parse(APP_PROJECT)
    checks["Aether application project XML parses"] = True
    ET.parse(TEST_PROJECT)
    checks["Scanner integration test project XML parses"] = True
except Exception as exc:
    checks["Project XML parsing"] = False
    print(f"[DETAIL] XML parse failed: {exc}")

failed = 0
for name, passed in checks.items():
    print(f"[{ 'PASS' if passed else 'FAIL' }] {name}")
    failed += not passed
print(f"RESULT: {len(checks) - failed} PASS / {failed} FAIL")
sys.exit(1 if failed else 0)
