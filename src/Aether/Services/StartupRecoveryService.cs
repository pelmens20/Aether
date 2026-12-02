using System.IO;
using System.Text;
using Aether.Core;

namespace Aether.Services;

/// <summary>
/// Persists a small marker while the host shell is running. If the next process finds the
/// marker, the previous Aether process did not confirm a healthy shutdown and the shell
/// should start in its reduced-feature mode. The marker contains no user or library data.
/// </summary>
public static class StartupRecoveryService
{
    private static readonly object Gate = new();
    private static readonly string MarkerPath = Path.Combine(SettingsService.AppDir, ".startup-in-progress");

    /// <summary>
    /// Returns true when a marker from an earlier unclean run was present, then writes a
    /// fresh marker for the current process. The caller should hold the single-instance
    /// mutex before calling this method.
    /// </summary>
    public static bool BeginStartup()
    {
        lock (Gate)
        {
            Directory.CreateDirectory(SettingsService.AppDir);
            var previousRunWasInterrupted = File.Exists(MarkerPath);
            var payload = Encoding.UTF8.GetBytes(
                $"ProcessId={Environment.ProcessId}{Environment.NewLine}StartedAtUtc={DateTime.UtcNow:O}{Environment.NewLine}");

            using var stream = new FileStream(MarkerPath, FileMode.Create, FileAccess.Write, FileShare.Read);
            stream.Write(payload);
            stream.Flush(flushToDisk: true);

            if (previousRunWasInterrupted)
                LogService.Warn("A previous Aether startup marker was found; the shell will use Safe Mode unless --normal-mode is supplied.");
            return previousRunWasInterrupted;
        }
    }

    /// <summary>Removes the marker only after the main shell reports a healthy startup.</summary>
    public static void MarkCleanShutdown()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(MarkerPath))
                    File.Delete(MarkerPath);
            }
            catch (Exception ex)
            {
                LogService.Warn("Could not remove the clean-shutdown marker: " + ex.Message);
            }
        }
    }
}
