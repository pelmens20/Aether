using System;
using System.IO;
using Microsoft.Win32;
using Aether.Services;

namespace Aether.Launcher;

/// <summary>
/// Resolves the Steam installation root from the Windows registry and common paths.
/// </summary>
public static class SteamInstallLocator
{
    public static string? FindSteamRoot()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")
                            ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam")
                            ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Valve\Steam");
            var path = key?.GetValue("SteamPath") as string
                       ?? key?.GetValue("InstallPath") as string;
            if (!string.IsNullOrWhiteSpace(path))
            {
                path = path.Replace('/', Path.DirectorySeparatorChar).TrimEnd('\\', '/');
                if (Directory.Exists(path))
                    return path;
            }
        }
        catch (Exception ex)
        {
            LogService.Warn("Steam registry lookup failed: " + ex.Message);
        }

        foreach (var candidate in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"),
                     @"C:\Program Files (x86)\Steam",
                     @"C:\Program Files\Steam",
                     @"D:\Steam",
                     @"E:\Steam"
                 })
        {
            try
            {
                if (Directory.Exists(candidate) &&
                    (File.Exists(Path.Combine(candidate, "steam.exe")) ||
                     File.Exists(Path.Combine(candidate, "steamapps", "libraryfolders.vdf"))))
                    return candidate;
            }
            catch { /* inaccessible */ }
        }

        return null;
    }

    public static string? FindSteamExe()
    {
        var root = FindSteamRoot();
        if (root is null) return null;
        var exe = Path.Combine(root, "steam.exe");
        return File.Exists(exe) ? exe : null;
    }
}
