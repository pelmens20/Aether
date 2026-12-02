using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Aether.Core;
using Microsoft.Win32;

namespace Aether.Desktop;

/// <summary>
/// Edit dialog for a single library entry. Exposes the fields ShellWindow expects after ShowDialog.
/// </summary>
public sealed class EditLibraryItemWindow : Window
{
    private readonly TextBox _titleBox;
    private readonly TextBox _pathBox;
    private readonly TextBox _iconBox;
    private readonly TextBox _argsBox;
    private readonly TextBox _categoryBox;
    private readonly ComboBox _typeBox;
    private readonly CheckBox _useLauncherBox;

    private readonly string _originalPath;
    private readonly bool _originalUseLauncher;

    public string EditedTitle { get; private set; } = "";
    public string EditedPath { get; private set; } = "";
    public string? EditedIconPath { get; private set; }
    public string EditedCategory { get; private set; } = "Games";
    public string EditedItemType { get; private set; } = "game";
    public string? EditedLaunchArguments { get; private set; }
    public bool UseLauncher { get; private set; }
    public bool PathWasCustomized { get; private set; }
    public bool LaunchModeWasCustomized { get; private set; }

    public EditLibraryItemWindow(LibraryItemDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);

        Title = "Редактировать — " + (string.IsNullOrWhiteSpace(dto.Title) ? "элемент" : dto.Title);
        Width = 520;
        Height = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x1a, 0x1a, 0x1e));
        Foreground = Brushes.WhiteSmoke;

        _originalPath = dto.Path ?? "";
        _originalUseLauncher = dto.LaunchViaUri;

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        root.Children.Add(new TextBlock
        {
            Text = "Редактирование элемента библиотеки",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        });

        var form = new StackPanel();
        Grid.SetRow(form, 1);

        _titleBox = AddLabeledTextBox(form, "Название", dto.Title);
        _pathBox = AddLabeledTextBox(form, "Путь / EXE", dto.Path ?? string.Empty);
        var pathRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var browse = new Button { Content = "Обзор…", Padding = new Thickness(10, 4, 10, 4) };
        browse.Click += BrowsePath;
        pathRow.Children.Add(browse);
        form.Children.Add(pathRow);

        _iconBox = AddLabeledTextBox(form, "Иконка (необязательно)", dto.IconPath ?? string.Empty);
        _argsBox = AddLabeledTextBox(form, "Аргументы запуска", dto.LaunchArguments ?? "");
        _categoryBox = AddLabeledTextBox(form, "Категория", string.IsNullOrWhiteSpace(dto.Category) ? "Games" : dto.Category);

        form.Children.Add(new TextBlock { Text = "Тип", Margin = new Thickness(0, 4, 0, 4) });
        _typeBox = new ComboBox
        {
            Background = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x14)),
            Foreground = Brushes.WhiteSmoke,
            Margin = new Thickness(0, 0, 0, 8)
        };
        _typeBox.Items.Add("game");
        _typeBox.Items.Add("app");
        var initialType = string.IsNullOrWhiteSpace(dto.ItemType)
            ? (string.Equals(dto.Category, "Apps", StringComparison.OrdinalIgnoreCase) ? "app" : "game")
            : dto.ItemType;
        _typeBox.SelectedItem = initialType is "app" or "game" ? initialType : "game";
        form.Children.Add(_typeBox);

        _useLauncherBox = new CheckBox
        {
            Content = "Запускать через URI / лаунчер (LaunchViaUri)",
            IsChecked = dto.LaunchViaUri,
            Margin = new Thickness(0, 8, 0, 0),
            Foreground = Brushes.WhiteSmoke
        };
        form.Children.Add(_useLauncherBox);

        root.Children.Add(form);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        Grid.SetRow(buttons, 2);
        var ok = new Button { Content = "Сохранить", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        ok.Click += Save;
        var cancel = new Button { Content = "Отмена", Padding = new Thickness(14, 6, 14, 6), IsCancel = true };
        cancel.Click += (_, _) => DialogResult = false;
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);

        Content = root;
    }

    private static TextBox AddLabeledTextBox(Panel parent, string label, string value)
    {
        parent.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 4, 0, 4) });
        var box = new TextBox
        {
            Text = value ?? "",
            Padding = new Thickness(8, 6, 8, 6),
            Background = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x14)),
            Foreground = Brushes.WhiteSmoke,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3a, 0x3a, 0x40)),
            Margin = new Thickness(0, 0, 0, 4)
        };
        parent.Children.Add(box);
        return box;
    }

    private void BrowsePath(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите исполняемый файл",
            Filter = "Программы (*.exe)|*.exe|Все файлы (*.*)|*.*",
            CheckFileExists = true
        };
        if (!string.IsNullOrWhiteSpace(_pathBox.Text))
        {
            try { dialog.InitialDirectory = Path.GetDirectoryName(_pathBox.Text); } catch { }
        }
        if (dialog.ShowDialog(this) == true)
            _pathBox.Text = dialog.FileName;
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        EditedTitle = _titleBox.Text.Trim();
        EditedPath = _pathBox.Text.Trim();
        EditedIconPath = string.IsNullOrWhiteSpace(_iconBox.Text) ? null : _iconBox.Text.Trim();
        EditedLaunchArguments = string.IsNullOrWhiteSpace(_argsBox.Text) ? null : _argsBox.Text.Trim();
        EditedCategory = string.IsNullOrWhiteSpace(_categoryBox.Text) ? "Games" : _categoryBox.Text.Trim();
        EditedItemType = (_typeBox.SelectedItem as string) ?? "game";
        UseLauncher = _useLauncherBox.IsChecked == true;

        if (string.IsNullOrWhiteSpace(EditedTitle))
        {
            MessageBox.Show("Укажите название.", "Aether", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        PathWasCustomized = !string.Equals(EditedPath, _originalPath, StringComparison.OrdinalIgnoreCase);
        LaunchModeWasCustomized = UseLauncher != _originalUseLauncher;
        DialogResult = true;
    }
}
