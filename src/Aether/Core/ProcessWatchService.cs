using System.Diagnostics;
using Aether.Services;

namespace Aether.Core;

/// <summary>
/// Tracks process lifetime and reports elapsed seconds on exit. Thread-safe, UI-agnostic.
/// </summary>
public static class ProcessWatchService
{
    public static void Watch(Process process, Action<long> onCompleted)
    {
        if (process is null) return;
        var started = DateTime.UtcNow;
        var gate = 0;
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            if (Interlocked.Exchange(ref gate, 1) != 0) return;
            var elapsed = Math.Max(1L, (long)(DateTime.UtcNow - started).TotalSeconds);
            try { onCompleted(elapsed); }
            catch (Exception ex) { LogService.Warn("ProcessWatch callback: " + ex.Message); }
            finally
            {
                try
                {
                    if (handler is not null) process.Exited -= handler;
                    process.Dispose();
                }
                catch { /* ignore */ }
            }
        };

        try
        {
            process.Exited += handler;
            process.EnableRaisingEvents = true;
            if (process.HasExited)
                handler(process, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            LogService.Warn("ProcessWatch attach failed: " + ex.Message);
        }
    }
}
