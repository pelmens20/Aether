using System.Diagnostics;
using System.IO;
using Aether.Core;
using Microsoft.Win32;

namespace Aether.Services;

/// <summary>
/// Registers/unregisters Aether in HKCU Run for start with Windows.
/// </summary>
public static class StartupRegistrationService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AetherShell";

    public static bool IsRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            return key?.GetValue(ValueName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch (Exception ex)
        {
            LogService.Warn("Startup IsRegistered: " + ex.Message);
            return false;
        }
    }

    public static bool Apply(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKey, true);
            if (key is null) return false;

            if (enable)
            {
                var exe = Environment.ProcessPath
                    ?? Process.GetCurrentProcess().MainModule?.FileName
                    ?? Path.Combine(AppContext.BaseDirectory, "Aether.exe");
                if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                {
                    LogService.Warn("Cannot register startup: exe not found");
                    return false;
                }
                key.SetValue(ValueName, "\"" + exe + "\"");
                LogService.Info("Registered start with Windows: " + exe);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                LogService.Info("Unregistered start with Windows");
            }

            SettingsService.Current.StartWithWindows = enable;
            SettingsService.Save();
            return true;
        }
        catch (Exception ex)
        {
            LogService.Error("Startup registration failed", ex);
            return false;
        }
    }

    public static void SyncFromSettings()
    {
        var want = SettingsService.Current.StartWithWindows;
        var have = IsRegistered();
        if (want != have)
            Apply(want);
    }
}
