using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Aether.Core;

namespace Aether.Desktop;

/// <summary>
/// Aggregate play-time statistics derived from library items and session history.
/// </summary>
public sealed class GameStatisticsWindow : Window
{
    public GameStatisticsWindow()
    {
        Title = "Статистика — Aether";
        Width = 560;
        Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(20, 22, 26));
        Foreground = new SolidColorBrush(Color.FromRgb(240, 242, 244));

        var root = new DockPanel { Margin = new Thickness(16) };
        var title = new TextBlock
        {
            Text = "Статистика игрового времени",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        };
        DockPanel.SetDock(title, Dock.Top);
        root.Children.Add(title);

        var close = new Button
        {
            Content = "Закрыть",
            Margin = new Thickness(0, 12, 0, 0),
            Padding = new Thickness(16, 8, 16, 8),
            HorizontalAlignment = HorizontalAlignment.Right,
            IsCancel = true
        };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Bottom);
        root.Children.Add(close);

        var list = new ListBox
        {
            Background = new SolidColorBrush(Color.FromRgb(28, 32, 38)),
            Foreground = Foreground,
            BorderThickness = new Thickness(0)
        };

        var library = SettingsService.Current.Library ?? new();
        var totalPlay = library.Sum(i => Math.Max(0, i.PlayTimeSeconds));
        var totalSessions = SettingsService.Current.GameSessionHistory?.Count ?? 0;
        var favorites = library.Count(i => i.IsFavorite);
        var hidden = library.Count(i => i.IsHidden);

        list.Items.Add($"Всего элементов в библиотеке: {library.Count}");
        list.Items.Add($"Избранное: {favorites} · Скрытые: {hidden}");
        list.Items.Add($"Суммарное время (из записей библиотеки): {FormatDuration(totalPlay)}");
        list.Items.Add($"Записей в истории сессий: {totalSessions}");
        list.Items.Add("");
        list.Items.Add("Топ по времени (библиотека):");

        foreach (var item in library
                     .Where(i => i.PlayTimeSeconds > 0)
                     .OrderByDescending(i => i.PlayTimeSeconds)
                     .Take(15))
        {
            list.Items.Add($"  {item.Title} — {FormatDuration(item.PlayTimeSeconds)}  [{item.Source}]");
        }

        if (library.All(i => i.PlayTimeSeconds <= 0))
            list.Items.Add("  Пока нет накопленного времени. Запускайте игры из Aether.");

        root.Children.Add(list);
        Content = root;
    }

    private static string FormatDuration(long seconds)
    {
        if (seconds < 60) return $"{seconds} с";
        var mins = seconds / 60.0;
        if (mins < 60) return $"{mins:0.#} мин";
        var hours = mins / 60.0;
        return $"{hours:0.##} ч";
    }
}
