using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Aether.Services;

namespace Aether.SystemLayer;

/// <summary>
/// Best-effort GPU 3D engine utilization and dedicated VRAM via PDH counters.
/// When counters are unavailable the UI shows "—" (NaN sentinel values).
/// </summary>
public static class GpuMonitor
{
    private static readonly object Gate = new();
    private static bool _initialized;
    private static bool _available;
    private static IntPtr _query = IntPtr.Zero;
    private static IntPtr _gpu3dCounter = IntPtr.Zero;
    private static IntPtr _vramCounter = IntPtr.Zero;

    public readonly struct Snapshot
    {
        public double Gpu3dPercent { get; init; }
        public double DedicatedMemoryMb { get; init; }
    }

    public static Snapshot GetSnapshot()
    {
        lock (Gate)
        {
            EnsureInitialized();
            if (!_available)
                return new Snapshot { Gpu3dPercent = double.NaN, DedicatedMemoryMb = double.NaN };

            try
            {
                PdhCollectQueryData(_query);
                double gpu3d = double.NaN;
                double vram = double.NaN;

                if (_gpu3dCounter != IntPtr.Zero)
                {
                    var fmt = new PdhFmtCounterValue();
                    if (PdhGetFormattedCounterValue(_gpu3dCounter, PdhFmtDouble, IntPtr.Zero, ref fmt) == 0)
                        gpu3d = Math.Clamp(fmt.DoubleValue, 0, 100);
                }

                if (_vramCounter != IntPtr.Zero)
                {
                    var fmt = new PdhFmtCounterValue();
                    if (PdhGetFormattedCounterValue(_vramCounter, PdhFmtDouble, IntPtr.Zero, ref fmt) == 0)
                        vram = Math.Max(0, fmt.DoubleValue / (1024.0 * 1024.0));
                }

                return new Snapshot { Gpu3dPercent = gpu3d, DedicatedMemoryMb = vram };
            }
            catch (Exception ex)
            {
                LogService.Warn("GpuMonitor sample failed: " + ex.Message);
                return new Snapshot { Gpu3dPercent = double.NaN, DedicatedMemoryMb = double.NaN };
            }
        }
    }

    public static void Dispose()
    {
        lock (Gate)
        {
            if (_query != IntPtr.Zero)
            {
                try { PdhCloseQuery(_query); } catch { }
                _query = IntPtr.Zero;
            }
            _gpu3dCounter = IntPtr.Zero;
            _vramCounter = IntPtr.Zero;
            _initialized = false;
            _available = false;
        }
    }

    private static void EnsureInitialized()
    {
        if (_initialized) return;
        _initialized = true;

        try
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out _query) != 0 || _query == IntPtr.Zero)
                return;

            // GPU Engine(*)\Utilization Percentage is instance-heavy; prefer a single aggregate when present.
            // Fallbacks keep the host running when the driver does not publish counters.
            string[] gpuCandidates =
            {
                @"\GPU Engine(*engtype_3D)\Utilization Percentage",
                @"\GPU Engine(*)\Utilization Percentage",
            };
            foreach (var path in gpuCandidates)
            {
                if (PdhAddEnglishCounter(_query, path, IntPtr.Zero, out _gpu3dCounter) == 0 &&
                    _gpu3dCounter != IntPtr.Zero)
                    break;
                _gpu3dCounter = IntPtr.Zero;
            }

            string[] vramCandidates =
            {
                @"\GPU Adapter Memory(*)\Dedicated Usage",
                @"\GPU Process Memory(*)\Dedicated Usage",
            };
            foreach (var path in vramCandidates)
            {
                if (PdhAddEnglishCounter(_query, path, IntPtr.Zero, out _vramCounter) == 0 &&
                    _vramCounter != IntPtr.Zero)
                    break;
                _vramCounter = IntPtr.Zero;
            }

            // First collect primes the counters; values become meaningful on subsequent samples.
            PdhCollectQueryData(_query);
            _available = _gpu3dCounter != IntPtr.Zero || _vramCounter != IntPtr.Zero;
            if (!_available)
                LogService.Info("GpuMonitor: PDH GPU counters not available on this system.");
        }
        catch (Exception ex)
        {
            LogService.Warn("GpuMonitor init failed: " + ex.Message);
            _available = false;
        }
    }

    private const uint PdhFmtDouble = 0x00000200;

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValue
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQuery(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounter(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterValue(IntPtr hCounter, uint dwFormat, IntPtr lpdwType, ref PdhFmtCounterValue pValue);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr hQuery);
}
