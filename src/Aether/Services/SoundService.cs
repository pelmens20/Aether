using System.IO;
using System.Windows.Media;
using Aether.Core;

namespace Aether.Services;

/// <summary>
/// Optional UI sounds from Themes/{id}/sounds. Disabled by default (TZ).
/// Uses WPF MediaPlayer so no extra NuGet package is required.
/// </summary>
public static class SoundService
{
    private static MediaPlayer? _player;

    public static void Play(string name)
    {
        if (!SettingsService.Current.SoundsEnabled) return;
        try
        {
            var theme = ThemeService.CurrentThemeId ?? "warface";
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "Themes", theme, "sounds", name + ".wav"),
                Path.Combine(AppContext.BaseDirectory, "Assets", "sounds", name + ".wav"),
            };
            var path = candidates.FirstOrDefault(File.Exists);
            if (path is null) return;

            _player ??= new MediaPlayer();
            _player.Stop();
            _player.Open(new Uri(path, UriKind.Absolute));
            _player.Play();
        }
        catch (Exception ex)
        {
            LogService.Warn("Sound play failed: " + ex.Message);
        }
    }

    public static void Click() => Play("click");
    public static void Launch() => Play("launch");
    public static void ThemeChange() => Play("theme");
}
