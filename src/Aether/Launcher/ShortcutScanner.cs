using System.IO;
using Aether.Core;
using Aether.Services;
using Microsoft.Win32;

namespace Aether.Launcher;

/// <summary>
/// Imports .lnk shortcuts from Start Menu / Desktop as library entries.
/// Uses WScript.Shell COM via late binding to resolve targets.
/// </summary>
public static class ShortcutScanner
{
    public static List<LibraryItemDto> Scan()
    {
        var result = new List<LibraryItemDto>();
        var folders = new List<string>();

        void AddDir(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path) &&
                !folders.Contains(path, StringComparer.OrdinalIgnoreCase))
                folders.Add(path);
        }

        AddDir(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        AddDir(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
        AddDir(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu));
        AddDir(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu));
        AddDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Windows", "Start Menu", "Programs"));
        AddDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Microsoft", "Windows", "Start Menu", "Programs"));

        // Games folder if present
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders");
            var games = key?.GetValue("{EDACCF80-7F0C-4B83-AD15-C2C928970279}") as string;
            AddDir(games);
        }
        catch { /* ignore */ }

        Type? shellType = null;
        object? shell = null;
        try
        {
            shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is not null)
                shell = Activator.CreateInstance(shellType);
        }
        catch (Exception ex)
        {
            LogService.Warn("WScript.Shell unavailable: " + ex.Message);
        }

        foreach (var folder in folders)
        {
            try
            {
                foreach (var lnk in Directory.EnumerateFiles(folder, "*.lnk", SearchOption.AllDirectories).Take(500))
                {
                    try
                    {
                        var title = Path.GetFileNameWithoutExtension(lnk);
                        if (IsNoise(title)) continue;

                        string? target = null;
                        string? args = null;
                        if (shell is not null && shellType is not null)
                        {
                            var shortcut = shellType.InvokeMember("CreateShortcut",
                                System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                            if (shortcut is not null)
                            {
                                target = shortcut.GetType().InvokeMember("TargetPath",
                                    System.Reflection.BindingFlags.GetProperty, null, shortcut, null) as string;
                                args = shortcut.GetType().InvokeMember("Arguments",
                                    System.Reflection.BindingFlags.GetProperty, null, shortcut, null) as string;
                            }
                        }

                        if (string.IsNullOrWhiteSpace(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (!File.Exists(target)) continue;
                        if (IsSystemNoisePath(target)) continue;

                        result.Add(new LibraryItemDto
                        {
                            Title = title,
                            Path = target,
                            LaunchArguments = string.IsNullOrWhiteSpace(args) ? null : args.Trim(),
                            Category = GuessCategory(title, target),
                            ItemType = GuessCategory(title, target) == "Apps" ? "app" : "game",
                            Source = "shortcut"
                        });
                    }
                    catch { /* skip single lnk */ }
                }
            }
            catch (Exception ex)
            {
                LogService.Warn("Shortcut folder scan: " + ex.Message);
            }
        }

        // Dedup by path
        result = result
            .GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        LogService.Info($"Shortcut scan found {result.Count} entries");
        return result;
    }

    private static bool IsNoise(string title)
    {
        var t = title.ToLowerInvariant();
        string[] skip =
        {
            "uninstall", "help", "readme", "manual", "documentation", "support",
            "url", "website", "release notes", "eula", "license", "update"
        };
        return skip.Any(s => t.Contains(s));
    }

    private static bool IsSystemNoisePath(string path)
    {
        var p = path.ToLowerInvariant();
        return p.Contains(@"\windows\")
            || p.Contains(@"\system32\")
            || p.EndsWith("uninstall.exe")
            || p.EndsWith("unins000.exe");
    }

    private static string GuessCategory(string title, string path)
    {
        var t = (title + " " + path).ToLowerInvariant();
        if (t.Contains("steam") || t.Contains("epic") || t.Contains("game") ||
            t.Contains("ubisoft") || t.Contains("battle.net") || t.Contains("xbox"))
            return "Games";
        return "Apps";
    }
}
