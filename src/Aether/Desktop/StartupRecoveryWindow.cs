using System.IO;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Aether.Core;
using Aether.Services;

namespace Aether.Desktop;

/// <summary>
/// Code-only recovery UI. It deliberately avoids application XAML resources so it can still
/// be displayed when App.xaml or the primary ShellWindow fails to load.
/// </summary>
public sealed class StartupRecoveryWindow : Window
{
    private readonly TextBox _details;

    public event EventHandler? SafeModeRequested;
    public event EventHandler? NormalModeRequested;

    public StartupRecoveryWindow(Exception exception)
    {
        Title = "Aether — режим восстановления";
        Width = 780;
        Height = 560;
        MinWidth = 560;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(17, 20, 25));
        Foreground = new SolidColorBrush(Color.FromRgb(235, 239, 244));

        var root = new Grid { Margin = new Thickness(22) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var title = new TextBlock
        {
            Text = "Не удалось запустить основной интерфейс Aether",
            FontSize = 21,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        root.Children.Add(title);

        var intro = new TextBlock
        {
            Text = "Приложение не закрывается молча. Ниже ошибка и пути к журналам. "
                 + "«Обычный режим» сбрасывает маркер Safe Mode после аварийного выхода. "
                 + "«Безопасный режим» отключает темы, медиа и мониторинг.",
            Foreground = new SolidColorBrush(Color.FromRgb(164, 174, 187)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14)
        };
        Grid.SetRow(intro, 1);
        root.Children.Add(intro);

        _details = new TextBox
        {
            Text = BuildDetails(exception),
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = new SolidColorBrush(Color.FromRgb(9, 11, 14)),
            Foreground = new SolidColorBrush(Color.FromRgb(219, 225, 233)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(55, 64, 76)),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Padding = new Thickness(12)
        };
        Grid.SetRow(_details, 2);
        root.Children.Add(_details);

        var buttons = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        buttons.Children.Add(CreateButton("Открыть журнал", OpenLogDirectory));
        buttons.Children.Add(CreateButton("Папка данных", OpenDataDirectory));
        buttons.Children.Add(CreateButton("Сбросить Safe Mode", ResetSafeModeMarker));
        buttons.Children.Add(CreateButton("Копировать ошибку", CopyError));
        buttons.Children.Add(CreateButton("Обычный режим", () => NormalModeRequested?.Invoke(this, EventArgs.Empty)));
        buttons.Children.Add(CreateButton("Безопасный режим", () => SafeModeRequested?.Invoke(this, EventArgs.Empty), accent: true));
        buttons.Children.Add(CreateButton("Закрыть", Close));
        Grid.SetRow(buttons, 3);
        root.Children.Add(buttons);
        Content = root;
    }

    public void AppendFailure(Exception exception)
    {
        _details.AppendText(Environment.NewLine + Environment.NewLine + "SAFE MODE FAILURE" + Environment.NewLine + BuildDetails(exception));
        _details.ScrollToEnd();
    }

    private static string BuildDetails(Exception exception)
    {
        var builder = new StringBuilder();
        builder.AppendLine("UTC: " + DateTime.UtcNow.ToString("O"));
        builder.AppendLine("Data directory: " + SettingsService.AppDir);
        builder.AppendLine("Log directory: " + LogService.LogDirectory);
        builder.AppendLine("Log file: " + LogService.CurrentLogFile);
        builder.AppendLine("Boot log: " + Path.Combine(SettingsService.AppDir, "boot.log"));
        builder.AppendLine("Startup marker present: " + File.Exists(Path.Combine(SettingsService.AppDir, ".startup-in-progress")));
        builder.AppendLine();
        try
        {
            var boot = Path.Combine(SettingsService.AppDir, "boot.log");
            if (File.Exists(boot))
            {
                builder.AppendLine("--- boot.log (tail) ---");
                var lines = File.ReadAllLines(boot);
                var start = Math.Max(0, lines.Length - 20);
                for (var i = start; i < lines.Length; i++)
                    builder.AppendLine(lines[i]);
                builder.AppendLine();
            }
        }
        catch { /* ignore */ }
        builder.AppendLine(exception.ToString());
        return builder.ToString();
    }

    private static Button CreateButton(string label, Action action, bool accent = false)
    {
        var button = new Button
        {
            Content = label,
            Padding = new Thickness(13, 9, 13, 9),
            Margin = new Thickness(6, 0, 0, 6),
            MinWidth = 112,
            Background = new SolidColorBrush(accent ? Color.FromRgb(224, 138, 42) : Color.FromRgb(38, 44, 53)),
            Foreground = new SolidColorBrush(accent ? Color.FromRgb(17, 19, 22) : Color.FromRgb(235, 239, 244)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(68, 78, 91)),
            BorderThickness = new Thickness(1)
        };
        button.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception ex) { LogService.Error("Recovery window action failed", ex); }
        };
        return button;
    }

    private static void OpenLogDirectory()
    {
        Directory.CreateDirectory(LogService.LogDirectory);
        Process.Start(new ProcessStartInfo { FileName = LogService.LogDirectory, UseShellExecute = true });
    }

    private static void OpenDataDirectory()
    {
        Directory.CreateDirectory(SettingsService.AppDir);
        Process.Start(new ProcessStartInfo { FileName = SettingsService.AppDir, UseShellExecute = true });
    }

    private void ResetSafeModeMarker()
    {
        try
        {
            StartupRecoveryService.MarkCleanShutdown();
            _details.AppendText(Environment.NewLine + Environment.NewLine + "Safe Mode marker cleared. Next launch can use normal mode.");
            _details.ScrollToEnd();
            MessageBox.Show(
                "Маркер Safe Mode сброшен.\nСледующий запуск может идти в обычном режиме (или нажмите «Обычный режим»).",
                "Aether",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            LogService.Error("Could not clear Safe Mode marker", ex);
            MessageBox.Show("Не удалось сбросить маркер: " + ex.Message, "Aether", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CopyError()
    {
        Clipboard.SetText(_details.Text);
    }
}
