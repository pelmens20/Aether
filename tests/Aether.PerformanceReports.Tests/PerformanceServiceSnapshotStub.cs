namespace Aether.SystemLayer;

// Portable test double for the immutable telemetry shape used by the production recorder.
public static class PerformanceService
{
    public sealed class Snapshot
    {
        public double CpuPercent { get; init; }
        public double RamUsedMb { get; init; }
        public double RamTotalMb { get; init; }
        public double? Gpu3dPercent { get; init; }
        public double? GpuDedicatedMb { get; init; }
    }
}
