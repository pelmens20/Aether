using System.Diagnostics;
using System.IO;
using Aether.Services;
using Aether.Launcher;
using Microsoft.Win32;

namespace Aether.Integrations;

/// <summary>
/// Locates and launches Steam, Discord, Cent Browser (and generic apps).
/// Failures are soft — never crash the shell (FR-I6).
/// </summary>
public static class AppLauncher
{
    public static bool TryLaunchSteam(out string message)
    {
        var path = FindSteamExe();
        if (path is null)
        {
            message = "Steam не найден";
            return false;
        }
        return TryStart(path, Array.Empty<string>(), out message);
    }

    public static bool TryLaunchDiscord(out string message)
    {
        var path = FindDiscordExe();
        if (path is null)
        {
            message = "Discord не найден";
            return false;
        }
        return TryStart(path, Array.Empty<string>(), out message);
    }

    public static bool TryLaunchCentBrowser(string? url, out string message)
    {
        var path = FindCentBrowserExe();
        if (path is null)
        {
            // Fallback to default browser
            if (!string.IsNullOrWhiteSpace(url))
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
                    message = "Открыто в браузере по умолчанию";
                    return true;
                }
                catch (Exception ex)
                {
                    message = "Браузер недоступен: " + ex.Message;
                    return false;
                }
            }
            message = "Cent Browser не найден";
            return false;
        }

        var args = string.IsNullOrWhiteSpace(url) ? Array.Empty<string>() : new[] { url! };
        return TryStart(path, args, out message);
    }

    public static bool TryLaunchVkPlay(out string message)
    {
        var path = FindVkPlayExe();
        if (path is null)
        {
            message = "VK Play не найден";
            return false;
        }
        return TryStart(path, Array.Empty<string>(), out message);
    }

    public static bool TryStart(string exePath, IReadOnlyList<string> arguments, out string message)
    {
        try
        {
            if (Path.GetExtension(exePath).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                if (!ProcessLaunchService.TryStartGuardedExecutable(
                        exePath, arguments, out var guardedProcess, out var failureReason))
                {
                    message = "Безопасный запуск отклонён: " + (failureReason ?? "не удалось проверить EXE");
                    LogService.Warn(message);
                    return false;
                }

                guardedProcess?.Dispose();
                message = "Запущено: " + Path.GetFileName(exePath);
                LogService.Info(message);
                return true;
            }

            if (!File.Exists(exePath))
            {
                message = "Файл не найден: " + exePath;
                return false;
            }

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory,
                UseShellExecute = false
            };
            foreach (var argument in arguments)
                psi.ArgumentList.Add(argument);
            Process.Start(psi)?.Dispose();
            message = "Запущено: " + Path.GetFileName(exePath);
            LogService.Info(message);
            return true;
        }
        catch (Exception ex)
        {
            message = "Ошибка запуска: " + ex.Message;
            LogService.Error("AppLauncher.TryStart", ex);
            return false;
        }
    }

    private static string? FindVkPlayExe()
    {
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var candidates = new[]
            {
                Path.Combine(local, "GameCenter", "GameCenter.exe"),
                Path.Combine(local, "VK Play", "GameCenter.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VK Play", "GameCenter.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "VK Play", "GameCenter.exe"),
            };
            foreach (var c in candidates)
                if (File.Exists(c)) return c;

            // Optional: GameCenter.ini next to launcher often points at install dir
            var ini = Path.Combine(local, "GameCenter", "GameCenter.ini");
            if (File.Exists(ini))
            {
                foreach (var line in File.ReadLines(ini))
                {
                    if (line.StartsWith("InstallPath=", StringComparison.OrdinalIgnoreCase) ||
                        line.StartsWith("Path=", StringComparison.OrdinalIgnoreCase))
                    {
                        var value = line.Split('=', 2)[1].Trim().Trim('"');
                        var exe = Path.Combine(value, "GameCenter.exe");
                        if (File.Exists(exe)) return exe;
                    }
                }
            }
        }
        catch { /* soft fail */ }
        return null;
    }

    private static string? FindSteamExe()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")
                         ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam")
                         ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Valve\Steam");
            var root = key?.GetValue("SteamPath") as string ?? key?.GetValue("InstallPath") as string;
            if (!string.IsNullOrWhiteSpace(root))
            {
                var normalizedRoot = root.Replace('/', Path.DirectorySeparatorChar).Replace("\\\\", "\\");
                var exe = Path.Combine(normalizedRoot, "steam.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        catch { /* ignore */ }

        foreach (var c in new[]
        {
            @"C:\Program Files (x86)\Steam\steam.exe",
            @"C:\Program Files\Steam\steam.exe"
        })
            if (File.Exists(c)) return c;
        return null;
    }

    private static string? FindDiscordExe()
    {
        // Discord lives under %LOCALAPPDATA%\Discord\app-*\Discord.exe
        try
        {
            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Discord");
            if (!Directory.Exists(root)) return null;
            var appDirs = Directory.GetDirectories(root, "app-*")
                .OrderByDescending(GetDiscordVersion)
                .ToList();
            foreach (var dir in appDirs)
            {
                var exe = Path.Combine(dir, "Discord.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        catch { /* ignore */ }
        return null;
    }

    private static Version GetDiscordVersion(string directory)
    {
        var name = Path.GetFileName(directory);
        var versionText = name.StartsWith("app-", StringComparison.OrdinalIgnoreCase)
            ? name[4..]
            : name;
        return Version.TryParse(versionText, out var version) ? version : new Version(0, 0);
    }

    private static string? FindCentBrowserExe()
    {
        // Common install locations for Cent Browser
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CentBrowser", "Application", "chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "CentBrowser", "Application", "chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "CentBrowser", "Application", "chrome.exe"),
        };
        return candidates.FirstOrDefault(File.Exists);
    }
}
