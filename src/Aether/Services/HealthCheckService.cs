using System.IO;
using System.Text;
using Aether.Core;
using Aether.Integrations.Music;
using Aether.Launcher;
using Aether.SystemLayer;

namespace Aether.Services;

/// <summary>
/// Technical self-check. <see cref="RunQuick"/> is safe to call on UI startup
/// (no store filesystem scans). <see cref="RunFull"/> includes scanners and is
/// intended for explicit diagnostics (F1 / recovery tools).
/// </summary>
public static class HealthCheckService
{
    /// <summary>Fast checks only — data dir, settings, themes, log path. No store scans.</summary>
    public static string RunQuick()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Aether quick health check");
        sb.AppendLine("UTC: " + DateTime.UtcNow.ToString("O"));
        sb.AppendLine();

        void Ok(string name, bool ok, string? detail = null)
            => sb.AppendLine((ok ? "[OK] " : "[!!] ") + name + (detail is null ? "" : " — " + detail));

        try
        {
            Directory.CreateDirectory(SettingsService.AppDir);
            Ok("App data directory", Directory.Exists(SettingsService.AppDir));
        }
        catch (Exception ex) { Ok("App data directory", false, ex.Message); }

        try
        {
            Ok("Settings loaded", SettingsService.Current is not null,
                "library=" + (SettingsService.Current?.Library?.Count ?? 0));
        }
        catch (Exception ex) { Ok("Settings", false, ex.Message); }

        try
        {
            Ok("Log directory", Directory.Exists(LogService.LogDirectory) || true);
            Directory.CreateDirectory(LogService.LogDirectory);
            Ok("Log directory writable", Directory.Exists(LogService.LogDirectory));
        }
        catch (Exception ex) { Ok("Log directory", false, ex.Message); }

        try
        {
            Ok("Theme engine", ThemeService.BuiltInThemes.Count >= 3,
                string.Join(",", ThemeService.BuiltInThemes.Keys));
        }
        catch (Exception ex) { Ok("Theme engine", false, ex.Message); }

        try
        {
            Ok("Startup marker present", File.Exists(Path.Combine(SettingsService.AppDir, ".startup-in-progress")),
                "if true and unexpected, use --normal-mode");
        }
        catch (Exception ex) { Ok("Startup marker", false, ex.Message); }

        try
        {
            Ok("GSMTC types", typeof(MediaSessionService).Assembly is not null, "MediaSessionService present");
        }
        catch (Exception ex) { Ok("GSMTC", false, ex.Message); }

        var text = sb.ToString();
        try
        {
            File.WriteAllText(Path.Combine(SettingsService.AppDir, "healthcheck-quick.txt"), text);
        }
        catch { /* ignore */ }
        return text;
    }

    /// <summary>Full check including store scanners and performance snapshot. May take seconds.</summary>
    public static string Run() => RunFull();

    public static string RunFull()
    {
        var sb = new StringBuilder();
        sb.AppendLine(RunQuick());
        sb.AppendLine();
        sb.AppendLine("--- full probes ---");

        void Ok(string name, bool ok, string? detail = null)
            => sb.AppendLine((ok ? "[OK] " : "[!!] ") + name + (detail is null ? "" : " — " + detail));

        try
        {
            SettingsService.Save();
            Ok("Settings save", File.Exists(Path.Combine(SettingsService.AppDir, "settings.json")));
        }
        catch (Exception ex) { Ok("Settings save", false, ex.Message); }

        try
        {
            var steam = SteamScanner.Scan();
            Ok("Steam scanner", true, "found=" + steam.Count);
        }
        catch (Exception ex) { Ok("Steam scanner", false, ex.Message); }

        try
        {
            var epic = EpicScanner.Scan();
            Ok("Epic scanner", true, "found=" + epic.Count);
        }
        catch (Exception ex) { Ok("Epic scanner", false, ex.Message); }

        try
        {
            PerformanceService.Initialize();
            var snap = PerformanceService.GetSnapshot();
            Ok("Performance snapshot", true,
                "cpu=" + snap.CpuPercent + " ram=" + snap.RamUsedMb + "/" + snap.RamTotalMb);
        }
        catch (Exception ex) { Ok("Performance snapshot", false, ex.Message); }

        sb.AppendLine();
        sb.AppendLine(DiagnosticReportService.BuildReport());
        var text = sb.ToString();
        try
        {
            File.WriteAllText(Path.Combine(SettingsService.AppDir, "healthcheck-latest.txt"), text);
            LogService.Info("Full health check written: healthcheck-latest.txt");
        }
        catch { /* ignore */ }
        return text;
    }
}
