using System.IO;
using System.Globalization;
using System.Text;
using Aether.SystemLayer;

namespace Aether.Services;

/// <summary>
/// Keeps a small, privacy-safe in-memory record of the latest completed game sessions.
/// Reports include only system resource metrics; no game names, executable paths, or PIDs.
/// </summary>
public sealed class GamePerformanceReportService
{
    private const int MaxSamplesPerSession = 1800; // 60 minutes at the normal 2-second cadence.
    private const int MaxCompletedSessions = 5;
    private readonly object _gate = new();
    private readonly Queue<SessionReport> _completed = new();
    private List<Sample>? _activeSamples;
    private DateTime _activeStartedUtc;
    private bool _activeWasTruncated;

    public bool IsRecording
    {
        get { lock (_gate) return _activeSamples is not null; }
    }

    public int CompletedSessionCount
    {
        get { lock (_gate) return _completed.Count; }
    }

    public void BeginSession(
        PerformanceService.Snapshot? latestPreGameSnapshot,
        DateTime? latestPreGameSampleUtc,
        PerformanceService.Snapshot firstInGameSnapshot,
        DateTime firstInGameSampleUtc)
    {
        ArgumentNullException.ThrowIfNull(firstInGameSnapshot);
        lock (_gate)
        {
            if (_activeSamples is not null) CompleteActiveSessionLocked(DateTime.UtcNow);

            _activeStartedUtc = NormalizeUtc(firstInGameSampleUtc);
            _activeWasTruncated = false;
            _activeSamples = new List<Sample>(Math.Min(MaxSamplesPerSession, 256));

            if (latestPreGameSnapshot is not null)
            {
                var baselineUtc = latestPreGameSampleUtc.HasValue
                    ? NormalizeUtc(latestPreGameSampleUtc.Value)
                    : _activeStartedUtc;
                AddSampleLocked(CreateSample("before-game", baselineUtc, latestPreGameSnapshot));
            }

            AddSampleLocked(CreateSample("in-game", _activeStartedUtc, firstInGameSnapshot));
        }
    }

    public void Record(PerformanceService.Snapshot snapshot, DateTime sampleUtc)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            if (_activeSamples is null) return;
            AddSampleLocked(CreateSample("in-game", NormalizeUtc(sampleUtc), snapshot));
        }
    }

    public void EndSession(DateTime? endedUtc = null)
    {
        lock (_gate)
        {
            if (_activeSamples is null) return;
            CompleteActiveSessionLocked(endedUtc.HasValue ? NormalizeUtc(endedUtc.Value) : DateTime.UtcNow);
        }
    }

    /// <summary>Writes every retained completed session to a user-selected CSV path via an atomic same-directory replace.</summary>
    public int ExportCompletedReports(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            throw new ArgumentException("A destination path is required.", nameof(targetPath));

        SessionReport[] reports;
        lock (_gate) reports = _completed.ToArray();
        if (reports.Length == 0)
            throw new InvalidOperationException("There are no completed game performance reports to export.");

        var fullPath = Path.GetFullPath(targetPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException("The selected report path has no parent directory.");

        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, FileOptions.WriteThrough))
            {
                using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), 16 * 1024, leaveOpen: true))
                {
                    writer.Write(BuildCsv(reports));
                    writer.Flush();
                }
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, fullPath, overwrite: true);
            return reports.Length;
        }
        finally
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private void AddSampleLocked(Sample sample)
    {
        if (_activeSamples is null) return;
        if (_activeSamples.Count >= MaxSamplesPerSession)
        {
            // Preserve the pre-game baseline at index 0 while retaining the newest in-game samples.
            var removeIndex = _activeSamples.Count > 1 && _activeSamples[0].Phase == "before-game" ? 1 : 0;
            _activeSamples.RemoveAt(removeIndex);
            _activeWasTruncated = true;
        }
        _activeSamples.Add(sample);
    }

    private void CompleteActiveSessionLocked(DateTime endedUtc)
    {
        if (_activeSamples is null) return;
        if (_activeSamples.Count > 0)
        {
            _completed.Enqueue(new SessionReport(_activeStartedUtc, endedUtc, _activeSamples.ToArray(), _activeWasTruncated));
            while (_completed.Count > MaxCompletedSessions) _completed.Dequeue();
        }
        _activeSamples = null;
        _activeWasTruncated = false;
    }

    private Sample CreateSample(string phase, DateTime timestampUtc, PerformanceService.Snapshot snapshot)
    {
        var elapsed = (timestampUtc - _activeStartedUtc).TotalSeconds;
        return new Sample(
            timestampUtc, elapsed, phase,
            ClampMetric(snapshot.CpuPercent, 0, 100) ?? 0,
            ClampMetric(snapshot.RamUsedMb, 0, double.MaxValue) ?? 0,
            ClampMetric(snapshot.RamTotalMb, 0, double.MaxValue) ?? 0,
            ClampMetric(snapshot.Gpu3dPercent, 0, 100),
            ClampMetric(snapshot.GpuDedicatedMb, 0, double.MaxValue));
    }

    private static double? ClampMetric(double? value, double minimum, double maximum)
    {
        if (!value.HasValue || !double.IsFinite(value.Value)) return null;
        return Math.Clamp(value.Value, minimum, maximum);
    }

    private static DateTime NormalizeUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();

    private static string BuildCsv(IReadOnlyList<SessionReport> reports)
    {
        var builder = new StringBuilder(Math.Max(256, reports.Sum(report => report.Samples.Length) * 112));
        builder.AppendLine("session_started_utc,session_ended_utc,sample_timestamp_utc,elapsed_seconds,phase,cpu_percent,ram_used_mb,ram_total_mb,gpu_3d_percent,vram_dedicated_mb,samples_truncated,cpu_delta_pp,ram_used_delta_mb,gpu_3d_delta_pp,vram_dedicated_delta_mb");
        foreach (var report in reports)
        {
            var started = report.StartedUtc.ToString("O", CultureInfo.InvariantCulture);
            var ended = report.EndedUtc.ToString("O", CultureInfo.InvariantCulture);
            var baseline = report.Samples.FirstOrDefault(sample => sample.Phase == "before-game");
            foreach (var sample in report.Samples)
            {
                builder.Append(started).Append(',')
                    .Append(ended).Append(',')
                    .Append(sample.TimestampUtc.ToString("O", CultureInfo.InvariantCulture)).Append(',')
                    .Append(sample.ElapsedSeconds.ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
                    .Append(sample.Phase).Append(',')
                    .Append(sample.CpuPercent.ToString("0.#", CultureInfo.InvariantCulture)).Append(',')
                    .Append(sample.RamUsedMb.ToString("0.#", CultureInfo.InvariantCulture)).Append(',')
                    .Append(sample.RamTotalMb.ToString("0.#", CultureInfo.InvariantCulture)).Append(',')
                    .Append(FormatOptional(sample.Gpu3dPercent)).Append(',')
                    .Append(FormatOptional(sample.GpuDedicatedMb)).Append(',')
                    .Append(report.WasTruncated ? "true" : "false").Append(',')
                    .Append(FormatDelta(sample.CpuPercent, baseline?.CpuPercent)).Append(',')
                    .Append(FormatDelta(sample.RamUsedMb, baseline?.RamUsedMb)).Append(',')
                    .Append(FormatDelta(sample.Gpu3dPercent, baseline?.Gpu3dPercent)).Append(',')
                    .Append(FormatDelta(sample.GpuDedicatedMb, baseline?.GpuDedicatedMb))
                    .AppendLine();
            }
        }
        return builder.ToString();
    }

    private static string FormatOptional(double? value) =>
        value.HasValue ? value.Value.ToString("0.#", CultureInfo.InvariantCulture) : string.Empty;

    private static string FormatDelta(double? current, double? baseline)
    {
        if (!current.HasValue || !baseline.HasValue
            || !double.IsFinite(current.Value) || !double.IsFinite(baseline.Value))
            return string.Empty;

        var delta = current.Value - baseline.Value;
        return double.IsFinite(delta)
            ? delta.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)
            : string.Empty;
    }

    private sealed record Sample(
        DateTime TimestampUtc, double ElapsedSeconds, string Phase, double CpuPercent,
        double RamUsedMb, double RamTotalMb, double? Gpu3dPercent, double? GpuDedicatedMb);

    private sealed record SessionReport(
        DateTime StartedUtc, DateTime EndedUtc, Sample[] Samples, bool WasTruncated);
}
