using System.IO;
using System.Windows;
using Aether.Core;
using Aether.Desktop;
using Aether.Plugins;
using Aether.Services;

namespace Aether;

public partial class App : System.Windows.Application
{
    private bool _isPluginWorker;
    private System.Threading.Mutex? _singleInstanceMutex;
    private bool _hostLifecycleStarted;
    private DateTime _lastUiErrorDialogUtc = DateTime.MinValue;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Capture very early failures before the dispatcher is fully ready.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                TryBootLog("FATAL domain: " + ex);
                LogService.Error("Unhandled domain exception", ex);
                TryShowFatal("Критическая ошибка Aether", ex);
            }
        };

        base.OnStartup(e);

        var commandLine = Environment.GetCommandLineArgs();

        if (commandLine.Length == 3 && string.Equals(commandLine[1], "--plugin-worker", StringComparison.Ordinal))
        {
            _isPluginWorker = true;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunPluginWorkerAsync(commandLine[2]);
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            LogService.Error("Unhandled UI exception", args.Exception);
            TryBootLog("UI exception: " + args.Exception);
            // Surface at most one dialog every 15 seconds so a broken binding loop cannot spam the user.
            try
            {
                var now = DateTime.UtcNow;
                if ((now - _lastUiErrorDialogUtc).TotalSeconds >= 15)
                {
                    _lastUiErrorDialogUtc = now;
                    MessageBox.Show(
                        "Ошибка интерфейса Aether:\n\n" + args.Exception.Message +
                        "\n\nПодробности: " + LogService.CurrentLogFile,
                        "Aether",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }
            catch { /* ignore UI failures */ }
            args.Handled = true;
        };

        const string mutexName = "AetherShell_SingleInstance_v1";
        try
        {
            _singleInstanceMutex = new System.Threading.Mutex(true, mutexName, out var createdNew);
            if (!createdNew)
            {
                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
                MessageBox.Show("Aether уже запущен.", "Aether",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }
        }
        catch (Exception ex)
        {
            LogService.Error("Could not acquire the single-instance mutex; startup is aborted.", ex);
            MessageBox.Show(
                "Aether не удалось проверить, что другая копия приложения не запущена.\n" +
                "Для защиты настроек и игровых процессов запуск отменён.\n\n" + ex.Message,
                "Aether — запуск отменён",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown();
            return;
        }
        _hostLifecycleStarted = true;

        try
        {
            TryBootLog("Aether host startup begin");
            LogService.Info("Aether starting…");
            ConsoleWrite("Aether starting…");

            var forceSafeMode = commandLine.Skip(1).Any(argument =>
                string.Equals(argument, "--safe-mode", StringComparison.OrdinalIgnoreCase));
            var forceNormalMode = commandLine.Skip(1).Any(argument =>
                string.Equals(argument, "--normal-mode", StringComparison.OrdinalIgnoreCase));
            // Default recovery: if the user did not ask for safe mode, clear a stale marker
            // when --normal-mode is passed OR when AETHER_FORCE_NORMAL=1 is set.
            if (string.Equals(Environment.GetEnvironmentVariable("AETHER_FORCE_NORMAL"), "1", StringComparison.Ordinal))
                forceNormalMode = true;

            var interruptedStartup = false;
            try
            {
                interruptedStartup = StartupRecoveryService.BeginStartup();
            }
            catch (Exception markerException)
            {
                LogService.Error("Could not create the startup recovery marker; falling back to Safe Mode.", markerException);
                interruptedStartup = true;
            }

            var safeMode = forceSafeMode || (interruptedStartup && !forceNormalMode);
            if (forceNormalMode && interruptedStartup && !forceSafeMode)
            {
                LogService.Warn("The user explicitly requested --normal-mode after an interrupted startup.");
                // Clear the stale marker so the next ordinary launch is also normal.
                try { StartupRecoveryService.MarkCleanShutdown(); } catch { /* best effort */ }
                try { interruptedStartup = StartupRecoveryService.BeginStartup(); } catch { /* keep going */ }
                safeMode = forceSafeMode;
            }

            ConsoleWrite(safeMode ? "Mode: SAFE" : "Mode: NORMAL");

            SettingsService.Load();
            ApplyMinimalShellMigration();
            if (!safeMode)
            {
                try { ThemeService.ApplyTheme(SettingsService.Current.ThemeId); }
                catch (Exception themeEx)
                {
                    LogService.Error("Theme apply failed; continuing with default resources", themeEx);
                }
            }

            ShellWindow shell;
            try
            {
                shell = new ShellWindow(safeMode: safeMode);
            }
            catch (Exception shellEx)
            {
                LogService.Error("ShellWindow constructor failed", shellEx);
                throw;
            }

            MainWindow = shell;
            shell.Show();
            shell.Activate();
            TryBootLog("ShellWindow shown; safeMode=" + safeMode);
            ConsoleWrite("Shell window shown.");
            LogService.Info("Main window shown (safeMode=" + safeMode + ").");
        }
        catch (Exception ex)
        {
            LogService.Error("Startup failed before shell", ex);
            TryBootLog("Startup failed: " + ex);
            ConsoleWrite("STARTUP FAILED: " + ex.Message);

            try
            {
                var recovery = new StartupRecoveryWindow(ex);
                void LaunchShell(bool safeMode)
                {
                    try
                    {
                        if (!safeMode)
                        {
                            try { StartupRecoveryService.MarkCleanShutdown(); } catch { /* best effort */ }
                            try { StartupRecoveryService.BeginStartup(); } catch { /* keep going */ }
                        }
                        SettingsService.Load();
                        ApplyMinimalShellMigration();
                        if (!safeMode)
                        {
                            try { ThemeService.ApplyTheme(SettingsService.Current.ThemeId); }
                            catch (Exception themeEx) { LogService.Error("Theme apply failed in recovery path", themeEx); }
                        }
                        var shell = new ShellWindow(safeMode: safeMode);
                        MainWindow = shell;
                        shell.Show();
                        shell.Activate();
                        recovery.Close();
                    }
                    catch (Exception launchEx)
                    {
                        LogService.Error(safeMode ? "Safe mode failed" : "Normal mode recovery failed", launchEx);
                        recovery.AppendFailure(launchEx);
                        MessageBox.Show(
                            (safeMode ? "Безопасный режим" : "Обычный режим") + " не запустился:\n\n" + launchEx.Message +
                            "\n\nЖурнал: " + LogService.CurrentLogFile,
                            "Aether",
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                    }
                }
                recovery.SafeModeRequested += (_, _) => LaunchShell(safeMode: true);
                recovery.NormalModeRequested += (_, _) => LaunchShell(safeMode: false);
                MainWindow = recovery;
                recovery.Show();
                recovery.Activate();
            }
            catch (Exception recoveryEx)
            {
                LogService.Error("Recovery UI failed", recoveryEx);
                TryShowFatal("Aether не смог запуститься", ex);
                Shutdown(1);
            }
        }
    }

    // Aether is a Windows GUI application. Startup diagnostics are written to boot.log
    // and the structured application log; the process never creates or attaches a console.
    private static void ConsoleWrite(string message)
    {
        try { LogService.Info(message); }
        catch { /* startup logging must never prevent the shell from opening */ }
    }

    private static void TryBootLog(string message)
    {
        try
        {
            var dir = SettingsService.AppDir;
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "boot.log");
            File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine);
        }
        catch { /* ignore */ }
    }

    private static void TryShowFatal(string title, Exception ex)
    {
        try
        {
            MessageBox.Show(
                title + "\n\n" + ex.Message +
                "\n\nЖурнал: " + LogService.CurrentLogFile +
                "\nBoot log: " + Path.Combine(SettingsService.AppDir, "boot.log"),
                "Aether",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch { /* ignore */ }
    }

    private static void ApplyMinimalShellMigration()
    {
        var settings = SettingsService.Current;
        var changed = false;

        if (settings.ResourceGovernorEnabled)
        {
            settings.ResourceGovernorEnabled = false;
            changed = true;
        }

        if (settings.OnlyGameModeEnabled)
        {
            settings.OnlyGameModeEnabled = false;
            changed = true;
        }

        if (changed && !SettingsService.TrySave())
            LogService.Warn("Minimal-shell migration could not be persisted; legacy performance toggles remain disabled in this process.");
    }

    private async System.Threading.Tasks.Task RunPluginWorkerAsync(string pipeName)
    {
        var exitCode = 1;
        try
        {
            exitCode = await PluginWorkerRuntime.RunClientAsync(pipeName).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogService.Warn("Isolated plugin worker failed: " + ex.GetType().Name);
            exitCode = 31;
        }
        await Dispatcher.InvokeAsync(() => Shutdown(exitCode));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_isPluginWorker)
        {
            base.OnExit(e);
            return;
        }

        if (!_hostLifecycleStarted)
        {
            try { _singleInstanceMutex?.Dispose(); } catch { }
            _singleInstanceMutex = null;
            base.OnExit(e);
            return;
        }

        try
        {
            LogService.Info("Aether exiting.");
            TryBootLog("Aether exiting; code=" + e.ApplicationExitCode);
            SettingsService.Save();
        }
        catch (Exception ex) { LogService.Warn("Could not save settings during application exit: " + ex.Message); }

        if (MainWindow is ShellWindow shell && shell.IsStartupHealthy)
            StartupRecoveryService.MarkCleanShutdown();
        else
            LogService.Warn("Aether exited without a healthy shell startup; recovery marker was retained.");

        try
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        catch { /* the mutex may not have been acquired on this thread */ }
        finally
        {
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }
        base.OnExit(e);
    }
}
