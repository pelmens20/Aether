using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Aether.Core;
using Aether.Services;
using Aether.SystemLayer;

namespace Aether.Desktop;

public partial class BackgroundAppRulesWindow : Window
{
    private readonly List<RunningProcessOption> _availableProcesses = new();
    private readonly List<BackgroundProcessRuleRow> _rules = new();

    public BackgroundAppRulesWindow()
    {
        InitializeComponent();
        RefreshProcessList();
        RefreshRulesList();
    }

    private void RefreshProcesses_Click(object sender, RoutedEventArgs e) => RefreshProcessList();

    private void RefreshProcessList()
    {
        _availableProcesses.Clear();
        int currentProcessId;
        int currentSessionId;
        try
        {
            using var current = Process.GetCurrentProcess();
            currentProcessId = current.Id;
            currentSessionId = current.SessionId;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Не удалось определить текущий сеанс Windows: " + ex.Message;
            AvailableProcessesList.ItemsSource = null;
            return;
        }

        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch (Exception ex)
        {
            StatusText.Text = "Не удалось получить список процессов: " + ex.Message;
            AvailableProcessesList.ItemsSource = null;
            return;
        }

        foreach (var process in processes)
        {
            try
            {
                _ = process.Handle;
                if (process.HasExited || process.Id <= 4 || process.Id == currentProcessId)
                    continue;
                if (process.SessionId != currentSessionId)
                    continue;

                var processName = process.ProcessName;
                var path = process.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(path)) continue;
                path = Path.GetFullPath(path);
                var protectedProcess = ResourceGovernorService.IsHardProtectedProcessName(processName);
                _availableProcesses.Add(new RunningProcessOption(
                    processName,
                    path,
                    protectedProcess));
            }
            catch
            {
                // Access-denied and exiting processes are intentionally omitted.
            }
            finally
            {
                process.Dispose();
            }
        }

        var ordered = _availableProcesses
            .OrderBy(item => item.ProcessName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.ExecutablePath, StringComparer.OrdinalIgnoreCase)
            .Take(512)
            .ToList();
        AvailableProcessesList.ItemsSource = ordered;
        StatusText.Text = $"Найдено приложений: {ordered.Count}. Discord и системные компоненты защищены.";
    }

    private void RefreshRulesList()
    {
        _rules.Clear();
        foreach (var rule in SettingsService.Current.BackgroundProcessRules)
        {
            _rules.Add(new BackgroundProcessRuleRow(
                rule.ProcessName,
                rule.ExecutablePath,
                string.Equals(rule.Action, "belownormal", StringComparison.OrdinalIgnoreCase)
                    ? "Снижать приоритет"
                    : "Не трогать"));
        }
        RulesList.ItemsSource = null;
        RulesList.ItemsSource = _rules.ToList();
    }

    private void AddRule_Click(object sender, RoutedEventArgs e)
    {
        if (AvailableProcessesList.SelectedItem is not RunningProcessOption selected)
        {
            StatusText.Text = "Сначала выберите приложение слева.";
            return;
        }

        var action = (ActionComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "belownormal";
        if (string.Equals(action, "belownormal", StringComparison.OrdinalIgnoreCase)
            && selected.IsHardProtected)
        {
            StatusText.Text = "Это приложение защищено: его приоритет нельзя снижать.";
            return;
        }

        var settings = SettingsService.Current;
        var previousRules = settings.BackgroundProcessRules
            .Select(rule => new BackgroundProcessRuleDto
            {
                ProcessName = rule.ProcessName,
                ExecutablePath = rule.ExecutablePath,
                Action = rule.Action
            })
            .ToList();
        var updatedRules = previousRules
            .Where(rule => !string.Equals(rule.ExecutablePath, selected.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            .ToList();
        updatedRules.Add(new BackgroundProcessRuleDto
        {
            ProcessName = selected.ProcessName,
            ExecutablePath = selected.ExecutablePath,
            Action = action
        });
        settings.BackgroundProcessRules = updatedRules;

        if (!SettingsService.TrySave())
        {
            settings.BackgroundProcessRules = previousRules;
            StatusText.Text = "Не удалось сохранить правило. Настройки не изменены.";
            return;
        }

        ReconcileGovernorAfterRuleChange();
        RefreshRulesList();
        StatusText.Text = "Правило сохранено для точного EXE: " + selected.ProcessName;
    }

    private void RemoveRule_Click(object sender, RoutedEventArgs e)
    {
        if (RulesList.SelectedItem is not BackgroundProcessRuleRow selected)
        {
            StatusText.Text = "Выберите правило справа.";
            return;
        }

        var settings = SettingsService.Current;
        var previousRules = settings.BackgroundProcessRules.ToList();
        settings.BackgroundProcessRules = settings.BackgroundProcessRules
            .Where(rule => !string.Equals(rule.ExecutablePath, selected.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (!SettingsService.TrySave())
        {
            settings.BackgroundProcessRules = previousRules;
            StatusText.Text = "Не удалось сохранить удаление правила.";
            return;
        }

        ReconcileGovernorAfterRuleChange();
        RefreshRulesList();
        StatusText.Text = "Правило удалено. Если игра активна, приоритет будет восстановлен.";
    }

    private static void ReconcileGovernorAfterRuleChange()
    {
        if (ResourceGovernorService.Enabled
            && !SettingsService.Current.BackgroundProcessRules.Any(rule =>
                string.Equals(rule.Action, "belownormal", StringComparison.OrdinalIgnoreCase)))
        {
            try { ResourceGovernorService.Enabled = false; }
            catch (Exception ex)
            {
                LogService.Error("Could not disable the governor after the last BelowNormal rule was removed.", ex);
                ResourceGovernorService.RefreshImmediately();
            }
        }
        else
        {
            // Process enumeration can be expensive on machines with many background apps.
            // Keep the WPF dispatcher responsive while the governor re-checks exact-path rules.
            _ = Task.Run(() =>
            {
                try { ResourceGovernorService.RefreshImmediately(); }
                catch (Exception ex) { LogService.Error("Background governor refresh after rule change failed", ex); }
            });
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    public sealed record RunningProcessOption(string ProcessName, string ExecutablePath, bool IsHardProtected)
    {
        public string DisplayText => IsHardProtected
            ? $"{ProcessName}.exe · защищено\n{ExecutablePath}"
            : $"{ProcessName}.exe\n{ExecutablePath}";
    }

    public sealed record BackgroundProcessRuleRow(string ProcessName, string ExecutablePath, string Action)
    {
        public string DisplayText => $"{ProcessName}.exe · {Action}\n{ExecutablePath}";
    }
}
