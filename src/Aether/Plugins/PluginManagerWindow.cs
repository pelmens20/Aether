using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Aether.Services;

namespace Aether.Plugins;

/// <summary>
/// Plugin catalogue UI. Filesystem discovery and manifest updates run off the WPF
/// dispatcher; closing the dialog cancels outstanding catalogue work.
/// </summary>
public sealed class PluginManagerWindow : Window
{
    private readonly ListBox _list;
    private readonly TextBlock _status;
    private readonly Button _refreshButton;
    private readonly Button _toggleButton;
    private readonly CancellationTokenSource _windowLifetime = new();
    private readonly CancellationToken _windowToken;
    private CancellationTokenSource? _reloadCancellation;
    private int _reloadVersion;
    private bool _isToggling;

    public PluginManagerWindow()
    {
        _windowToken = _windowLifetime.Token;
        Title = "Менеджер плагинов — Aether";
        Width = 560;
        Height = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x1a, 0x1a, 0x1e));
        Foreground = Brushes.WhiteSmoke;

        var root = new DockPanel { Margin = new Thickness(16) };

        var header = new TextBlock
        {
            Text = "Локальные плагины (%LOCALAPPDATA%\\Aether\\Plugins)",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 12, 0, 0)
        };
        DockPanel.SetDock(buttons, Dock.Bottom);

        _refreshButton = new Button
        {
            Content = "Обновить",
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 0, 8, 0)
        };
        _refreshButton.Click += async (_, _) => await ReloadListSafelyAsync();
        buttons.Children.Add(_refreshButton);

        _toggleButton = new Button
        {
            Content = "Вкл/Выкл выбранный",
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 0, 8, 0)
        };
        _toggleButton.Click += ToggleSelected;
        buttons.Children.Add(_toggleButton);

        var closeBtn = new Button { Content = "Закрыть", Padding = new Thickness(12, 6, 12, 6), IsCancel = true };
        closeBtn.Click += (_, _) => Close();
        buttons.Children.Add(closeBtn);

        root.Children.Add(buttons);

        _status = new TextBlock
        {
            Text = PluginManager.StatusText,
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8
        };
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);

        _list = new ListBox
        {
            Background = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x14)),
            Foreground = Brushes.WhiteSmoke,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3a, 0x3a, 0x40))
        };
        root.Children.Add(_list);

        Content = root;
        Loaded += async (_, _) =>
        {
            try
            {
                // Startup initialization is shared with App.OnStartup and must not inherit
                // this dialog's lifetime token: closing the window must not cancel host startup.
                await PluginManager.InitializeAsync();
                if (!IsLoaded || _windowToken.IsCancellationRequested) return;
                await ReloadListSafelyAsync();
            }
            catch (Exception ex) { LogService.Error("Plugin init from UI", ex); }
        };
        Closed += (_, _) =>
        {
            try { _windowLifetime.Cancel(); } catch { }
            try { _reloadCancellation?.Cancel(); } catch { }
            try { _reloadCancellation?.Dispose(); } catch { }
            _reloadCancellation = null;
            _windowLifetime.Dispose();
        };
    }

    private async Task ReloadListSafelyAsync()
    {
        CancellationTokenSource? current = null;
        var reloadToken = CancellationToken.None;
        var version = 0;
        try
        {
            _reloadCancellation?.Cancel();
            _reloadCancellation?.Dispose();
            current = CancellationTokenSource.CreateLinkedTokenSource(_windowLifetime.Token);
            _reloadCancellation = current;
            reloadToken = current.Token;
            version = Interlocked.Increment(ref _reloadVersion);

            _refreshButton.IsEnabled = false;
            _toggleButton.IsEnabled = false;
            _status.Text = "Проверка каталога плагинов…";
            var catalog = await PluginManager.GetCatalogAsync(reloadToken);
            if (reloadToken.IsCancellationRequested || !IsLoaded || version != Volatile.Read(ref _reloadVersion))
                return;

            RenderCatalog(catalog);
        }
        catch (OperationCanceledException) when (_windowToken.IsCancellationRequested
                                                   || reloadToken.IsCancellationRequested)
        {
            // A newer refresh superseded this one, or the window was closed.
        }
        catch (Exception ex)
        {
            LogService.Error("Plugin catalogue refresh failed", ex);
            if (IsLoaded) _status.Text = "Не удалось обновить каталог плагинов; подробности в журнале";
        }
        finally
        {
            if (ReferenceEquals(_reloadCancellation, current))
            {
                _reloadCancellation = null;
                current?.Dispose();
            }
            if (IsLoaded && !_windowToken.IsCancellationRequested
                && version == Volatile.Read(ref _reloadVersion))
            {
                _refreshButton.IsEnabled = true;
                _toggleButton.IsEnabled = !_isToggling;
            }
        }
    }

    private void RenderCatalog(IReadOnlyList<PluginInfo> catalog)
    {
        _list.Items.Clear();
        PluginManager.RefreshStatusFromDisk(catalog);
        _status.Text = PluginManager.StatusText;

        foreach (var plugin in catalog.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
        {
            var state = !plugin.CanToggle ? "отклонён" : plugin.Enabled ? "включён" : "отключён";
            var execution = string.Equals(plugin.ExecutionMode, "isolated", StringComparison.OrdinalIgnoreCase)
                ? "отдельный процесс" : "внутри Aether";
            var status = string.IsNullOrWhiteSpace(plugin.Status) ? string.Empty : Environment.NewLine + plugin.Status;
            _list.Items.Add(new ListBoxItem
            {
                Content = $"{plugin.Name}  [{plugin.Id}]  v{plugin.Version}  — {state} · {execution}{status}",
                Tag = plugin,
                Padding = new Thickness(8, 4, 8, 4),
                IsEnabled = true
            });
        }

        if (_list.Items.Count == 0)
            _list.Items.Add(new ListBoxItem { Content = "Плагины не найдены. Положите папку <id> с plugin.json и DLL.", IsEnabled = false });
    }

    private async void ToggleSelected(object sender, RoutedEventArgs e)
    {
        if (_isToggling) return;
        if (_list.SelectedItem is not ListBoxItem { Tag: PluginInfo info })
        {
            MessageBox.Show("Выберите плагин в списке.", "Aether", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!info.CanToggle)
        {
            MessageBox.Show(info.Status, "Плагин отклонён", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var token = _windowToken;
        var next = !info.Enabled;
        _isToggling = true;
        _toggleButton.IsEnabled = false;
        try
        {
            var updated = await PluginManager.SetEnabledAsync(info.Id, next, token);
            if (token.IsCancellationRequested || !IsLoaded) return;
            if (!updated)
            {
                MessageBox.Show("Не удалось изменить состояние плагина. Проверьте журнал Aether.",
                    "Aether", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await ReloadListSafelyAsync();
            if (token.IsCancellationRequested || !IsLoaded) return;
            MessageBox.Show(
                next
                    ? $"Плагин «{info.Name}» включён. Полная загрузка произойдёт при следующем запуске Aether."
                    : $"Плагин «{info.Name}» отключён в манифесте.",
                "Aether",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The dialog closed while the filesystem operation was pending.
        }
        catch (Exception ex)
        {
            LogService.Error("Plugin toggle from UI failed", ex);
            if (IsLoaded)
                MessageBox.Show("Не удалось изменить состояние плагина: " + ex.Message,
                    "Aether", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isToggling = false;
            if (IsLoaded && !token.IsCancellationRequested) _toggleButton.IsEnabled = true;
        }
    }
}
