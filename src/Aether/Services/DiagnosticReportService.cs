using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Aether.Core;
using Aether.SystemLayer;

namespace Aether.Services;

/// <summary>Builds a privacy-conscious diagnostic summary without game titles or absolute install paths.</summary>
public static class DiagnosticReportService
{
    public static string BuildReport()
    {
        var settings = SettingsService.Current;
        var snapshot = PerformanceService.GetSnapshot();
        var library = settings.Library ?? new List<LibraryItemDto>();
        var games = library.Count(item => string.Equals(item.ItemType, "game", StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Category, "Games", StringComparison.OrdinalIgnoreCase));
        var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown";

        var report = new StringBuilder();
        report.AppendLine("Aether diagnostic report");
        report.AppendLine("Generated UTC: " + DateTime.UtcNow.ToString("O"));
        report.AppendLine();
        report.AppendLine("[Application]");
        report.AppendLine("Version: " + version);
        report.AppendLine("Framework: " + RuntimeInformation.FrameworkDescription);
        report.AppendLine("OS: " + RuntimeInformation.OSDescription);
        report.AppendLine("Process id: " + Environment.ProcessId);
        report.AppendLine();
        report.AppendLine("[Startup]");
        report.AppendLine("Data directory exists: " + Directory.Exists(SettingsService.AppDir));
        report.AppendLine("Startup marker present: " + File.Exists(Path.Combine(SettingsService.AppDir, ".startup-in-progress")));
        report.AppendLine("Boot log present: " + File.Exists(Path.Combine(SettingsService.AppDir, "boot.log")));
        report.AppendLine("Log directory present: " + Directory.Exists(LogService.LogDirectory));
        report.AppendLine();
        report.AppendLine("[Library]");
        report.AppendLine("Total entries: " + library.Count);
        report.AppendLine("Games (approx): " + games);
        report.AppendLine("Active game sessions: " + (settings.ActiveGameSessions?.Count ?? 0));
        report.AppendLine("Saved game sessions: " + (settings.GameSessionHistory?.Count ?? 0));
        report.AppendLine("Settings backup available: " + File.Exists(Path.Combine(SettingsService.AppDir, "settings.json.bak")));
        report.AppendLine("Pending settings save available: " + File.Exists(Path.Combine(SettingsService.AppDir, "settings.json.tmp")));
        report.AppendLine();
        report.AppendLine("[Performance]");
        report.AppendLine("Profile: " + snapshot.ProfileName);
        report.AppendLine("CPU percent: " + snapshot.CpuPercent.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        report.AppendLine("RAM used MB: " + snapshot.RamUsedMb.ToString("0", System.Globalization.CultureInfo.InvariantCulture));
        report.AppendLine("RAM total MB: " + snapshot.RamTotalMb.ToString("0", System.Globalization.CultureInfo.InvariantCulture));
        report.AppendLine();
        report.AppendLine("[Privacy]");
        report.AppendLine("This report does not include game titles, installation paths, account names, or settings contents.");
        return report.ToString();
    }
}
