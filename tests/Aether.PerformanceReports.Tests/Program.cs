using Aether.Services;
using Aether.SystemLayer;

static PerformanceService.Snapshot Snapshot(double cpu, double ramUsed, double? gpu = 40, double? vram = 2048) => new()
{
    CpuPercent = cpu,
    RamUsedMb = ramUsed,
    RamTotalMb = 32768,
    Gpu3dPercent = gpu,
    GpuDedicatedMb = vram
};

var assertionCount = 0;
void Assert(bool condition, string message)
{
    assertionCount++;
    if (!condition) throw new InvalidOperationException(message);
}

var root = Path.Combine(Path.GetTempPath(), "Aether.PerformanceReports.Tests", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var empty = new GamePerformanceReportService();
    var protectedTarget = Path.Combine(root, "must-remain-unchanged.csv");
    File.WriteAllText(protectedTarget, "keep-existing-report");
    var emptyExportRejected = false;
    try { empty.ExportCompletedReports(protectedTarget); }
    catch (InvalidOperationException) { emptyExportRejected = true; }
    Assert(emptyExportRejected, "Export without completed sessions must be rejected.");
    Assert(File.ReadAllText(protectedTarget) == "keep-existing-report", "An empty export must not overwrite an existing report.");
    Assert(!Directory.EnumerateFiles(root, ".*.tmp").Any(), "An empty export must not create temporary files.");

    var service = new GamePerformanceReportService();
    var started = DateTime.UtcNow;
    service.BeginSession(Snapshot(12.5, 8000), started.AddSeconds(-2), Snapshot(65.5, 12000), started);
    service.Record(Snapshot(72.5, 13000, 88, 4096), started.AddSeconds(2));
    service.Record(Snapshot(35.5, 9000, double.NaN, double.PositiveInfinity), started.AddSeconds(3));
    service.EndSession(started.AddSeconds(4));
    Assert(!service.IsRecording, "Session should stop recording after EndSession.");
    Assert(service.CompletedSessionCount == 1, "One completed report should be retained.");

    var output = Path.Combine(root, "performance.csv");
    File.WriteAllText(output, "old-content");
    var exported = service.ExportCompletedReports(output);
    Assert(exported == 1, "Export should report one completed session.");
    var csv = File.ReadAllText(output);
    Assert(csv.Contains("before-game", StringComparison.Ordinal), "Pre-game baseline is missing.");
    Assert(csv.Contains("in-game", StringComparison.Ordinal), "In-game samples are missing.");
    Assert(csv.Contains("12.5", StringComparison.Ordinal) && !csv.Contains("12,5", StringComparison.Ordinal), "CSV numbers must use invariant decimal formatting.");
    Assert(csv.Contains("gpu_3d_percent", StringComparison.Ordinal) && csv.Contains("vram_dedicated_mb", StringComparison.Ordinal), "GPU columns are missing.");
    Assert(!csv.Contains("NaN", StringComparison.Ordinal) && !csv.Contains("Infinity", StringComparison.Ordinal), "Non-finite optional metrics must be omitted.");
    Assert(!csv.Contains("game_name", StringComparison.OrdinalIgnoreCase) && !csv.Contains("executable_path", StringComparison.OrdinalIgnoreCase) && !csv.Contains("pid", StringComparison.OrdinalIgnoreCase), "Private game/process identifiers must not enter the CSV.");
    Assert(!csv.Contains("old-content", StringComparison.Ordinal), "Atomic export should replace the old target.");
    Assert(!Directory.EnumerateFiles(root, ".*.tmp").Any(), "Temporary export files must be cleaned up.");

    var rows = csv.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
    var header = rows[0].TrimStart('\uFEFF').Split(',');
    var cpuDeltaIndex = Array.IndexOf(header, "cpu_delta_pp");
    var ramDeltaIndex = Array.IndexOf(header, "ram_used_delta_mb");
    var gpuDeltaIndex = Array.IndexOf(header, "gpu_3d_delta_pp");
    var vramDeltaIndex = Array.IndexOf(header, "vram_dedicated_delta_mb");
    Assert(cpuDeltaIndex >= 0 && ramDeltaIndex >= 0 && gpuDeltaIndex >= 0 && vramDeltaIndex >= 0,
        "CSV must expose baseline-relative delta columns.");

    var baselineRow = rows.Select(row => row.Split(',')).First(fields => fields[4] == "before-game");
    Assert(baselineRow[cpuDeltaIndex] == "0" && baselineRow[ramDeltaIndex] == "0",
        "The baseline row must report zero CPU and RAM deltas.");

    var inGameRows = rows.Select(row => row.Split(',')).Where(fields => fields[4] == "in-game").ToArray();
    Assert(inGameRows[0][cpuDeltaIndex] == "+53" && inGameRows[0][ramDeltaIndex] == "+4000",
        "First in-game CPU/RAM deltas must be measured against the pre-game baseline.");
    Assert(inGameRows[1][gpuDeltaIndex] == "+48" && inGameRows[1][vramDeltaIndex] == "+2048",
        "GPU/VRAM deltas must be measured against the pre-game baseline.");
    Assert(inGameRows[2][gpuDeltaIndex] == string.Empty && inGameRows[2][vramDeltaIndex] == string.Empty,
        "Unavailable GPU/VRAM samples must keep their delta fields empty.");

    var retained = new GamePerformanceReportService();
    for (var index = 0; index < 6; index++)
    {
        var time = started.AddMinutes(index);
        retained.BeginSession(null, null, Snapshot(10 + index, 7000 + index), time);
        retained.EndSession(time.AddSeconds(2));
    }
    Assert(retained.CompletedSessionCount == 5, "Only the latest five reports should be retained.");
    var retainedPath = Path.Combine(root, "retained.csv");
    Assert(retained.ExportCompletedReports(retainedPath) == 5, "Export should include five retained reports.");
    var retainedRows = File.ReadAllLines(retainedPath);
    var retainedHeader = retainedRows[0].TrimStart('\uFEFF').Split(',');
    var retainedFirstRow = retainedRows[1].Split(',');
    var retainedDeltaFields = new[] { "cpu_delta_pp", "ram_used_delta_mb", "gpu_3d_delta_pp", "vram_dedicated_delta_mb" }
        .Select(name => retainedFirstRow[Array.IndexOf(retainedHeader, name)]);
    Assert(retainedDeltaFields.All(value => value.Length == 0),
        "Sessions without a pre-game baseline must leave every delta field empty.");

    var lowerLoad = new GamePerformanceReportService();
    lowerLoad.BeginSession(Snapshot(50, 16000, 80, 4096), started.AddSeconds(-2), Snapshot(20, 8000, 35, 2048), started);
    lowerLoad.EndSession(started.AddSeconds(2));
    var lowerLoadPath = Path.Combine(root, "lower-load.csv");
    lowerLoad.ExportCompletedReports(lowerLoadPath);
    var lowerLoadFields = File.ReadAllLines(lowerLoadPath)[2].Split(',');
    Assert(lowerLoadFields[11] == "-30" && lowerLoadFields[12] == "-8000"
        && lowerLoadFields[13] == "-45" && lowerLoadFields[14] == "-2048",
        "Lower resource usage must be represented by signed negative deltas.");

    var bounded = new GamePerformanceReportService();
    bounded.BeginSession(Snapshot(10, 4000), started.AddSeconds(-2), Snapshot(20, 5000), started);
    for (var index = 1; index <= 1800; index++)
        bounded.Record(Snapshot(20 + (index % 70), 5000 + index), started.AddSeconds(index * 2));
    bounded.EndSession(started.AddSeconds(3602));
    var boundedPath = Path.Combine(root, "bounded.csv");
    bounded.ExportCompletedReports(boundedPath);
    var boundedLines = File.ReadAllLines(boundedPath);
    Assert(boundedLines.Length == 1801, "A session must never exceed 1800 sample rows plus the header.");
    Assert(boundedLines[1].Contains("before-game", StringComparison.Ordinal), "The baseline row must survive sample truncation.");
    Assert(boundedLines[^1].Contains("true", StringComparison.Ordinal), "Truncation must be recorded in the CSV.");

    Console.WriteLine($"Performance report tests: passed={assertionCount}; failed=0");
}
finally
{
    try { Directory.Delete(root, recursive: true); } catch { }
}
