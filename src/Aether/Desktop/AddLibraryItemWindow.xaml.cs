using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Aether.Desktop;

public partial class AddLibraryItemWindow : Window
{
    private string _suggestedTitle = "";

    public string SelectedPath { get; private set; } = "";
    public string ItemTitle { get; private set; } = "";
    public string Category { get; private set; } = "Games";
    /// <summary>Optional icon path chosen by the user; null when not set.</summary>
    public string? SelectedIconPath { get; private set; }
    /// <summary>Normalized item type: "game" or "app".</summary>
    public string ItemType { get; private set; } = "game";

    public AddLibraryItemWindow()
    {
        InitializeComponent();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Выберите исполняемый файл",
            Filter = "Программы (*.exe)|*.exe|Все файлы (*.*)|*.*",
            CheckFileExists = true
        };

        if (!string.IsNullOrWhiteSpace(PathTextBox.Text))
        {
            try { dialog.InitialDirectory = Path.GetDirectoryName(PathTextBox.Text); }
            catch { /* ignore invalid path */ }
        }

        if (dialog.ShowDialog(this) != true) return;

        SelectedPath = dialog.FileName;
        PathTextBox.Text = SelectedPath;

        var fileTitle = Path.GetFileNameWithoutExtension(SelectedPath);
        if (string.IsNullOrWhiteSpace(TitleTextBox.Text)
            || string.Equals(TitleTextBox.Text, _suggestedTitle, StringComparison.Ordinal))
        {
            TitleTextBox.Text = fileTitle;
        }
        _suggestedTitle = fileTitle;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        SelectedPath = PathTextBox.Text.Trim();
        ItemTitle = TitleTextBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(SelectedPath) || !File.Exists(SelectedPath))
        {
            System.Windows.MessageBox.Show("Выберите существующий исполняемый файл.", "Aether",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(ItemTitle))
        {
            System.Windows.MessageBox.Show("Укажите название элемента.", "Aether",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            TitleTextBox.Focus();
            return;
        }

        var isApp = (CategoryComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "Apps";
        Category = isApp ? "Apps" : "Games";
        ItemType = isApp ? "app" : "game";
        // Icon path is optional; when absent Shell uses the EXE itself / theme defaults.
        SelectedIconPath = null;
        DialogResult = true;
    }
}
