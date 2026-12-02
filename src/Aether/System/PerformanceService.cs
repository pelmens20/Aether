using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Runtime.InteropServices;
using Aether.Core;
using Aether.Services;

namespace Aether.SystemLayer;

/// <summary>
/// Performance profiles and lightweight system resource monitoring.
/// CPU/RAM metrics are system-wide; GPU 3D and dedicated VRAM are best-effort PDH counters.
/// CPU/GPU temperature sensors are not implemented.
/// </summary>
public static class PerformanceService
{
    public enum Profile
    {
        Normal,
        MaxPerformance,
        Quiet
    }

    public sealed class Snapshot
    {
        public double CpuPercent { get; init; }
        public double RamUsedMb { get; init; }
        public double RamTotalMb { get; init; }
        public double? Gpu3dPercent { get; init; }
        public double? GpuDedicatedMb { get; init; }
        public string ProfileName { get; init; } = "Normal";
    }

    private const uint SpiGetMenuAnimation = 0x1002;
    private const uint SpiSetMenuAnimation = 0x1003;
    private const uint SpiGetClientAreaAnimation = 0x1042;
    private const uint SpiSetClientAreaAnimation = 0x1043;
    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendChange = 0x02;

    private static readonly object Gate = new();
    private static bool _initialized;
    private static bool _hasCpuSample;
    private static ulong _lastIdle;
    private static ulong _lastKernel;
    private static ulong _lastUser;
    private static bool? _originalMenuAnimation;
    private static bool? _originalClientAreaAnimation;

    public static void Initialize()
    {
        lock (Gate)
        {
            if (_initialized) return;

            _hasCpuSample = TryReadSystemTimes(out _lastIdle, out _lastKernel, out _lastUser);
            _originalMenuAnimation = TryGetSystemBoolean(SpiGetMenuAnimation);
            _originalClientAreaAnimation = TryGetSystemBoolean(SpiGetClientAreaAnimation);
            _initialized = true;
        }
    }

    public static Snapshot GetSnapshot()
    {
        double cpu = 0;
        try
        {
            lock (Gate)
            {
                if (TryReadSystemTimes(out var idle, out var kernel, out var user))
                {
                    if (_hasCpuSample && kernel >= _lastKernel && user >= _lastUser && idle >= _lastIdle)
                    {
                        var idleDelta = idle - _lastIdle;
                        var totalDelta = (kernel - _lastKernel) + (user - _lastUser);
                        if (totalDelta > 0 && idleDelta <= totalDelta)
                            cpu = Math.Round((totalDelta - idleDelta) * 100.0 / totalDelta, 1);
                    }

                    _lastIdle = idle;
                    _lastKernel = kernel;
                    _lastUser = user;
                    _hasCpuSample = true;
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Warn("System CPU sample failed: " + ex.Message);
        }

        double usedMb = 0;
        double totalMb = 0;
        try
        {
            var memory = new MemoryStatusEx
            {
                Length = (uint)Marshal.SizeOf<MemoryStatusEx>()
            };
            if (GlobalMemoryStatusEx(ref memory))
            {
                totalMb = memory.TotalPhysical / (1024.0 * 1024.0);
                usedMb = (memory.TotalPhysical - memory.AvailablePhysical) / (1024.0 * 1024.0);
            }
        }
        catch (Exception ex)
        {
            LogService.Warn("RAM sample failed: " + ex.Message);
        }

        var gpu = GpuMonitor.GetSnapshot();
        return new Snapshot
        {
            CpuPercent = Math.Clamp(cpu, 0, 100),
            RamUsedMb = Math.Round(usedMb, 0),
            RamTotalMb = Math.Round(totalMb, 0),
            Gpu3dPercent = gpu.Gpu3dPercent,
            GpuDedicatedMb = gpu.DedicatedMemoryMb,
            ProfileName = SettingsService.Current.PerformanceProfile switch
            {
                "max" => "Max",
                "quiet" => "Quiet",
                _ => "Normal"
            }
        };
    }

    public static void ApplyProfile(Profile profile)
    {
        try
        {
            Initialize();
            var disableAnimations = profile == Profile.MaxPerformance;
            TrySetSystemBoolean(SpiSetClientAreaAnimation, !disableAnimations);
            TrySetSystemBoolean(SpiSetMenuAnimation, !disableAnimations);

            SettingsService.Current.PerformanceProfile = profile switch
            {
                Profile.MaxPerformance => "max",
                Profile.Quiet => "quiet",
                _ => "normal"
            };
            SettingsService.Save();
            LogService.Info("Performance profile: " + SettingsService.Current.PerformanceProfile);
        }
        catch (Exception ex)
        {
            LogService.Error("ApplyProfile failed", ex);
        }
    }

    public static void ApplyProfileFromSettings()
    {
        var profile = SettingsService.Current.PerformanceProfile?.ToLowerInvariant() switch
        {
            "max" => Profile.MaxPerformance,
            "quiet" => Profile.Quiet,
            _ => Profile.Normal
        };
        ApplyProfile(profile);
    }

    /// <summary>
    /// Best-effort priority boost for a just-started process when Max profile is active.
    /// Does not validate path/start-time (use TryBoostGameProcess for tracked game sessions).
    /// </summary>

    /// <summary>
    /// One-line summary of active game-performance tools for the shell status strip.
    /// Does not change priorities; read-only.
    /// </summary>
    public static string GetOptimizationSummary()
    {
        var profile = SettingsService.Current.PerformanceProfile ?? "normal";
        var profileLabel = profile.Equals("max", StringComparison.OrdinalIgnoreCase) ? "Max (игра AboveNormal)"
            : profile.Equals("quiet", StringComparison.OrdinalIgnoreCase) ? "Quiet"
            : "Normal";
        var governor = ResourceGovernorService.Enabled
            ? (ResourceGovernorService.IsActive ? "фон снижен" : "governor ждёт игру")
            : "governor выкл";
        return $"Профиль {profileLabel} · {governor}";
    }

    public static void BoostProcess(Process process)
    {
        if (process is null || process.HasExited) return;
        if (!string.Equals(SettingsService.Current.PerformanceProfile, "max", StringComparison.OrdinalIgnoreCase))
            return;
        try
        {
            var current = process.PriorityClass;
            if (current is ProcessPriorityClass.AboveNormal
                or ProcessPriorityClass.High
                or ProcessPriorityClass.RealTime)
                return;
            process.PriorityClass = ProcessPriorityClass.AboveNormal;
        }
        catch (Exception ex)
        {
            LogService.Warn("BoostProcess failed: " + ex.Message);
        }
    }

    /// <summary>
    /// Raises priority only after the tracker has matched the process to a game's install path.
    /// The PID, creation time and executable path are revalidated to reject PID reuse and races.
    /// The returned lease restores the previous priority when that exact process exits.
    /// </summary>
    public static ProcessPriorityLease? TryBoostGameProcess(
        int processId,
        DateTime expectedStartedAtUtc,
        string expectedExecutablePath)
    {
        if (!string.Equals(SettingsService.Current.PerformanceProfile, "max", StringComparison.OrdinalIgnoreCase))
            return null;
        if (processId <= 0 || string.IsNullOrWhiteSpace(expectedExecutablePath)) return null;

        string expectedPath;
        try { expectedPath = Path.GetFullPath(expectedExecutablePath); }
        catch { return null; }
        var expectedStartTicks = (expectedStartedAtUtc.Kind == DateTimeKind.Utc
            ? expectedStartedAtUtc
            : expectedStartedAtUtc.ToUniversalTime()).Ticks;

        try
        {
            using var process = Process.GetProcessById(processId);
            if (process.HasExited) return null;
            var actualStartedAtUtc = process.StartTime.ToUniversalTime();
            if (actualStartedAtUtc.Ticks != expectedStartTicks) return null;

            var actualModulePath = process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(actualModulePath)) return null;
            var actualPath = Path.GetFullPath(actualModulePath);
            if (!string.Equals(actualPath, expectedPath, StringComparison.OrdinalIgnoreCase)) return null;

            var originalPriority = process.PriorityClass;
            if (originalPriority is ProcessPriorityClass.AboveNormal
                or ProcessPriorityClass.High
                or ProcessPriorityClass.RealTime)
                return null;

            process.PriorityClass = ProcessPriorityClass.AboveNormal;
            if (process.PriorityClass != ProcessPriorityClass.AboveNormal) return null;

            LogService.Info($"Raised priority for verified game process '{Path.GetFileName(actualPath)}' (PID {processId}).");
            return new ProcessPriorityLease(() => RestoreProcessPriority(
                processId, expectedStartTicks, expectedPath, originalPriority));
        }
        catch (Exception ex)
        {
            LogService.Warn($"Could not raise priority for verified game process PID {processId}: {ex.Message}");
            return null;
        }
    }

    private static void RestoreProcessPriority(
        int processId,
        long expectedStartTicks,
        string expectedPath,
        ProcessPriorityClass originalPriority)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            if (process.HasExited || process.StartTime.ToUniversalTime().Ticks != expectedStartTicks) return;
            var modulePath = process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(modulePath)
                || !string.Equals(Path.GetFullPath(modulePath), expectedPath, StringComparison.OrdinalIgnoreCase))
                return;

            // Do not overwrite a priority change made by the user or another tool after our boost.
            if (process.PriorityClass == ProcessPriorityClass.AboveNormal)
            {
                process.PriorityClass = originalPriority;
                LogService.Info($"Restored priority for game process '{Path.GetFileName(expectedPath)}' (PID {processId}).");
            }
        }
        catch (ArgumentException) { /* Process already exited; nothing remains to restore. */ }
        catch (InvalidOperationException) { /* Process exited between validation and restoration. */ }
        catch (Exception ex)
        {
            LogService.Warn($"Could not restore priority for game process PID {processId}: {ex.Message}");
        }
    }

    public sealed class ProcessPriorityLease : IDisposable
    {
        private Action? _restore;

        internal ProcessPriorityLease(Action restore)
        {
            _restore = restore ?? throw new ArgumentNullException(nameof(restore));
        }

        public void Dispose()
        {
            var restore = Interlocked.Exchange(ref _restore, null);
            restore?.Invoke();
        }
    }

    /// <summary>Restores the animation settings that were active before Aether changed them.</summary>
    public static void RestoreSystemSettings()
    {
        lock (Gate)
        {
            if (!_initialized)
            {
                GpuMonitor.Dispose();
                return;
            }
            if (_originalClientAreaAnimation.HasValue)
                TrySetSystemBoolean(SpiSetClientAreaAnimation, _originalClientAreaAnimation.Value);
            if (_originalMenuAnimation.HasValue)
                TrySetSystemBoolean(SpiSetMenuAnimation, _originalMenuAnimation.Value);

            _initialized = false;
            _hasCpuSample = false;
            _originalMenuAnimation = null;
            _originalClientAreaAnimation = null;
            GpuMonitor.Dispose();
        }
    }

    private static bool? TryGetSystemBoolean(uint action)
    {
        var value = 0;
        return SystemParametersInfo(action, 0, ref value, 0)
            ? value != 0
            : null;
    }

    private static void TrySetSystemBoolean(uint action, bool value)
    {
        var nativeValue = value ? 1 : 0;
        if (!SystemParametersInfo(action, 0, ref nativeValue, SpifUpdateIniFile | SpifSendChange))
            LogService.Warn($"Windows rejected SystemParametersInfo action 0x{action:X} (error {Marshal.GetLastWin32Error()}).");
    }

    private static bool TryReadSystemTimes(out ulong idle, out ulong kernel, out ulong user)
    {
        idle = kernel = user = 0;
        if (!GetSystemTimes(out var idleTime, out var kernelTime, out var userTime))
            return false;

        idle = ToUInt64(idleTime);
        kernel = ToUInt64(kernelTime);
        user = ToUInt64(userTime);
        return true;
    }

    private static ulong ToUInt64(NativeFileTime value) =>
        ((ulong)value.HighDateTime << 32) | value.LowDateTime;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(
        out NativeFileTime idleTime,
        out NativeFileTime kernelTime,
        out NativeFileTime userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, ref int value, uint updateFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFileTime
    {
        public uint LowDateTime;
        public uint HighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }
}
