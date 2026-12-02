using System.Diagnostics;
using System.IO;
using Aether.Services;
using Aether.Launcher;

namespace Aether.Integrations.Music;

/// <summary>
/// Bridge to Yandex Music Controller (prepared as 1.2.0-Aether).
/// Can launch the standalone controller or, later, host an embedded control.
/// FR-I5 / FR-I6 — failure is non-fatal.
/// </summary>
public static class MusicWidgetService
{
    public static string? Status { get; private set; } = "Виджет не запущен";

    /// <summary>
    /// Tries to start YandexMusicController in background/mini-player mode
    /// and apply the current Aether theme.
    /// </summary>
    public static bool TryStart(string? aetherThemeId, out string message)
    {
        try
        {
            var exe = FindControllerExe();
            if (exe is null)
            {
                message = "YandexMusicController не найден. Положите его рядом с Aether или в PATH.";
                Status = message;
                return false;
            }

            var theme = aetherThemeId?.ToLowerInvariant() switch
            {
                "warhammer" => "warhammer",
                "crimson" => "crimson",
                _ => "warface"
            };

            var arguments = new[] { "--background", "--aether-theme=" + theme };
            if (!ProcessLaunchService.TryStartGuardedExecutable(
                    exe, arguments, out var playerProcess, out var launchFailure))
            {
                message = "Безопасный запуск музыкального плеера отклонён: "
                    + (launchFailure ?? "не удалось проверить исполняемый файл");
                Status = message;
                LogService.Warn(message);
                return false;
            }

            playerProcess?.Dispose();
            message = "Плеер Яндекс.Музыки запущен";
            Status = message;
            LogService.Info(message + " (" + exe + ")");
            return true;
        }
        catch (Exception ex)
        {
            message = "Не удалось запустить плеер: " + ex.Message;
            Status = message;
            LogService.Error("MusicWidgetService.TryStart", ex);
            return false;
        }
    }

    private static string? FindControllerExe()
    {
        // 1) Next to Aether
        var local = Path.Combine(AppContext.BaseDirectory, "YandexMusicController.exe");
        if (File.Exists(local)) return local;

        // 2) Common publish folder relative to repo
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "..", "YandexMusicController", "YandexMusicController.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "YandexMusicController", "YandexMusicController.exe"),
        };
        var candidate = candidates.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
        if (candidate is not null) return candidate;

        // The status text promises PATH support, so also resolve the executable there.
        var pathEntries = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator)
            ?? Array.Empty<string>();
        foreach (var entry in pathEntries)
        {
            if (string.IsNullOrWhiteSpace(entry)) continue;
            try
            {
                var pathCandidate = Path.Combine(entry.Trim('"'), "YandexMusicController.exe");
                if (File.Exists(pathCandidate)) return pathCandidate;
            }
            catch { /* ignore malformed PATH entries */ }
        }
        return null;
    }
}
