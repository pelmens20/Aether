using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Aether.Desktop;

/// <summary>
/// Dialog for assigning a category to multiple selected library items.
/// </summary>
public sealed class BulkCategoryWindow : Window
{
    private readonly TextBox _categoryBox;

    public string SelectedCategory { get; private set; } = "Games";

    public BulkCategoryWindow(string initialCategory)
    {
        Title = "Назначить категорию";
        Width = 360;
        Height = 180;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(0x1a, 0x1a, 0x1e));
        Foreground = Brushes.WhiteSmoke;

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock
        {
            Text = "Категория для выбранных элементов:",
            Margin = new Thickness(0, 0, 0, 8)
        });

        _categoryBox = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(initialCategory) ? "Games" : initialCategory,
            Padding = new Thickness(8, 6, 8, 6),
            Background = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x14)),
            Foreground = Brushes.WhiteSmoke,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3a, 0x3a, 0x40))
        };
        root.Children.Add(_categoryBox);

        var presets = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var name in new[] { "Games", "Apps", "Favorites", "Hidden" })
        {
            var b = new Button { Content = name, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 4, 8, 4) };
            var capture = name;
            b.Click += (_, _) => _categoryBox.Text = capture;
            presets.Children.Add(b);
        }
        root.Children.Add(presets);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        var ok = new Button { Content = "Применить", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        ok.Click += (_, _) =>
        {
            SelectedCategory = _categoryBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(SelectedCategory))
            {
                MessageBox.Show("Укажите категорию.", "Aether", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            DialogResult = true;
        };
        var cancel = new Button { Content = "Отмена", Padding = new Thickness(14, 6, 14, 6), IsCancel = true };
        cancel.Click += (_, _) => DialogResult = false;
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);

        Content = root;
        _categoryBox.Focus();
        _categoryBox.SelectAll();
    }
}
