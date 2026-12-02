using System.IO;
using System.Linq;
using System.Text;
using Aether.Core;

namespace Aether.Services;

/// <summary>Small, failure-isolated file logger with bounded file size and retention.</summary>
public static class LogService
{
    private static readonly object Gate = new();
    private static readonly string LogDir = Path.Combine(SettingsService.AppDir, "logs");
    private const long MaxLogFileBytes = 5L * 1024 * 1024;
    private const int RetainedRotations = 3;
    private const int MaxEntryCharacters = 128 * 1024;
    private static DateTime _lastRetentionSweepUtc = DateTime.MinValue;

    private static string LogFile
    {
        get
        {
            // Isolated plugin workers write to per-plugin logs so concurrent processes do not
            // rotate/append the host's log file using only process-local synchronization.
            var workerId = Environment.GetEnvironmentVariable("AETHER_PLUGIN_WORKER_PLUGIN_ID");
            var safeWorkerId = !string.IsNullOrWhiteSpace(workerId) && workerId.Length <= 64
                && workerId.All(ch => (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')
                                      || (ch >= '0' && ch <= '9') || ch is '.' or '-' or '_')
                ? workerId : null;
            var prefix = safeWorkerId is null ? "aether" : "aether-plugin-" + safeWorkerId;
            return Path.Combine(LogDir, $"{prefix}-{DateTime.Now:yyyyMMdd}.log");
        }
    }

    public static string LogDirectory => LogDir;
    public static string CurrentLogFile => LogFile;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? ex = null)
    {
        // Exception.ToString includes nested/inner exceptions and stack traces, which are
        // essential when diagnosing a startup failure that otherwise looks like a silent exit.
        var text = ex is null ? message : message + Environment.NewLine + ex;
        Write("ERROR", text);
    }

    private static void Write(string level, string message)
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            if (message.Length > MaxEntryCharacters)
                message = message[..MaxEntryCharacters] + Environment.NewLine + "[log entry truncated]";

            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
            var path = LogFile;
            lock (Gate)
            {
                RotateIfNeeded(path, Encoding.UTF8.GetByteCount(line));
                using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
                {
                    writer.Write(line);
                    writer.Flush();
                }

                RunRetentionSweepIfDue();
            }
#if DEBUG
            System.Diagnostics.Debug.WriteLine(line.TrimEnd());
#endif
        }
        catch { /* diagnostics must never crash the application */ }
    }

    private static void RotateIfNeeded(string path, int incomingBytes)
    {
        try
        {
            if (!File.Exists(path)) return;
            var currentSize = new FileInfo(path).Length;
            if (currentSize + incomingBytes <= MaxLogFileBytes) return;

            for (var index = RetainedRotations; index >= 1; index--)
            {
                var source = index == 1 ? path : path + "." + (index - 1);
                var destination = path + "." + index;
                if (File.Exists(destination)) File.Delete(destination);
                if (File.Exists(source)) File.Move(source, destination);
            }
        }
        catch (Exception ex)
        {
            // Continue appending rather than dropping the diagnostic that triggered rotation.
            System.Diagnostics.Debug.WriteLine("Aether log rotation failed: " + ex.Message);
        }
    }

    private static void RunRetentionSweepIfDue()
    {
        var now = DateTime.UtcNow;
        if (now - _lastRetentionSweepUtc < TimeSpan.FromHours(12)) return;
        _lastRetentionSweepUtc = now;

        try
        {
            foreach (var file in Directory.EnumerateFiles(LogDir, "aether-*.log*", SearchOption.TopDirectoryOnly).Take(256))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < now.AddDays(-14))
                        File.Delete(file);
                }
                catch { /* a log may be open in a viewer */ }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Aether log retention sweep failed: " + ex.Message);
        }
    }
}
