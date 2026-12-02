using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Aether.Core;

namespace Aether.Desktop;

public class SessionHistoryWindow : Window
{
    public SessionHistoryWindow()
    {
        Title = "История игровых сессий";
        Width = 640;
        Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(20, 22, 26));
        Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(240, 242, 244));

        var root = new DockPanel { Margin = new Thickness(16) };
        var title = new TextBlock
        {
            Text = "История сессий",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        };
        DockPanel.SetDock(title, Dock.Top);
        root.Children.Add(title);

        var close = new Button { Content = "Закрыть", Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(16, 8, 16, 8), HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Bottom);
        root.Children.Add(close);

        var list = new ListBox
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(28, 32, 38)),
            Foreground = Foreground,
            BorderThickness = new Thickness(0)
        };
        foreach (var s in SettingsService.Current.GameSessionHistory.Take(100))
        {
            var mins = s.DurationSeconds / 60.0;
            var recovered = s.Recovered ? " · восстановлено" : "";
            list.Items.Add($"{s.EndedAtUtc:yyyy-MM-dd HH:mm}  {s.Title}  —  {mins:0.#} мин{recovered}");
        }
        if (list.Items.Count == 0)
            list.Items.Add("Пока нет сохранённых сессий. Запускайте игры из Aether.");
        root.Children.Add(list);
        Content = root;
    }
}
