using System.Threading.Tasks;
using System.Threading;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using System.Windows.Threading;
using Aether.Core;
using Aether.Integrations;
using Aether.Launcher;
using Aether.Models;
using Aether.Plugins;
using Aether.Services;
using Aether.SystemLayer;

namespace Aether.Desktop;

public partial class ShellWindow : Window
{
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _monitorTimer;
    private readonly DispatcherTimer _autoScanTimer;
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly CancellationTokenSource _lifetimeCts = new();
    private CancellationTokenSource _onlyGameModeScanCts = new();
    private readonly GameSessionTracker _gameSessionTracker;
    private readonly GamePerformanceReportService _performanceReports = new();
    private VideoMiniPlayerWindow? _videoPlayerWindow;
    private bool _isClosing;
    private bool _onlyGameModeActive;
    private bool _startupHadErrors;
    private readonly bool _safeMode;
    public bool IsStartupHealthy { get; private set; }
    private string _currentCategory = "Games";
    private bool _showHiddenItems;
    private bool _updatingFilterOptions;
    private bool _isUiReady;
    private string _filterOptionsSignature = "";
    private List<LibraryItemViewModel> _allItems = new();
    private PerformanceService.Snapshot? _lastMonitorSnapshot;
    private PerformanceService.Snapshot? _gameStartBaselineSnapshot;
    private DateTime? _lastMonitorSampleUtc;
    private bool _monitoringGameSession;
    private DateTime _lastRowLaunchClickUtc = DateTime.MinValue;
    private LibraryItemViewModel? _lastRowLaunchClickItem;

    // Resolve selected XAML elements by name instead of relying on generated fields.
    // This is resilient to WPF temporary-project builds that omit some x:Name fields.
    private T FindRequiredControl<T>(string name) where T : class
        => FindName(name) as T
            ?? throw new InvalidOperationException($"Required XAML element '{name}' was not found in {nameof(ShellWindow)}.");

    private StackPanel CustomCategoryHost => FindRequiredControl<StackPanel>("CustomCategoryPanel");
    private ComboBox StoreFilterControl => FindRequiredControl<ComboBox>("StoreFilterBox");
    private ComboBox GenreFilterControl => FindRequiredControl<ComboBox>("GenreFilterBox");
    private TextBlock PluginsStatusControl => FindRequiredControl<TextBlock>("PluginsStatusText");
    private TextBlock GpuUsageControl => FindRequiredControl<TextBlock>("GpuText");
    private TextBlock VramUsageControl => FindRequiredControl<TextBlock>("VramText");
    private Button ScanIntervalControl => FindRequiredControl<Button>("ScanIntervalButton");
    private Button AutoScanControl => FindRequiredControl<Button>("AutoScanButton");
    private Button OnlyGameModeControl => FindRequiredControl<Button>("OnlyGameModeButton");
    private Button ResourceGovernorControl => FindRequiredControl<Button>("ResourceGovernorButton");
    private TextBlock ResourceGovernorStatusControl => FindRequiredControl<TextBlock>("ResourceGovernorStatusText");
    private TextBlock PerformanceDeltaControl => FindRequiredControl<TextBlock>("PerformanceDeltaText");
    private Button ExportPerformanceReportControl => FindRequiredControl<Button>("ExportPerformanceReportButton");
    private TextBlock PerformanceReportStatusControl => FindRequiredControl<TextBlock>("PerformanceReportStatusText");
    private TextBlock ScanStatusControl => FindRequiredControl<TextBlock>("ScanStatusText");
    private Button RefreshMetadataControl => FindRequiredControl<Button>("RefreshMetadataButton");

    public ShellWindow(bool safeMode = false)
    {
        _safeMode = safeMode;
        LogService.Info("Constructing ShellWindow; safe mode=" + safeMode);
        try
        {
            InitializeComponent();
        }
        catch (Exception xamlEx)
        {
            LogService.Error("ShellWindow InitializeComponent failed", xamlEx);
            throw;
        }
        // Do not initialize the media-session component in Safe Mode.
        if (_safeMode && FindName("MusicPlayerWidget") is UIElement mediaWidget)
            mediaWidget.Visibility = Visibility.Collapsed;
        if (_safeMode && FindName("VideoPlayerButton") is Button videoButton)
            videoButton.IsEnabled = false;
        LogService.Info("ShellWindow XAML initialization completed.");
        _isUiReady = true;
        WindowState = WindowState.Maximized;
        Visibility = Visibility.Visible;
        ShowInTaskbar = true;

        try
        {
            _gameSessionTracker = new GameSessionTracker(() =>
            {
                if (_isClosing) return;
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    EvaluateOnlyGameMode();
                    // Avoid refreshing the hidden library UI on every 30-second checkpoint.
                    // Refresh once the last tracked session ends and the shell is restored.
                    if (!_onlyGameModeActive) ReloadLibrary();
                }));
            });
        }
        catch (Exception trackerEx)
        {
            LogService.Error("GameSessionTracker init failed; continuing without session tracking", trackerEx);
            _gameSessionTracker = new GameSessionTracker(() => { });
        }

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) =>
        {
            try { ClockText.Text = DateTime.Now.ToString("HH:mm  ·  dd.MM.yyyy"); }
            catch { /* ignore */ }
        };
        _clockTimer.Start();
        try { ClockText.Text = DateTime.Now.ToString("HH:mm  ·  dd.MM.yyyy"); } catch { /* ignore */ }

        _monitorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _monitorTimer.Tick += (_, _) =>
        {
            try { RefreshMonitor(); }
            catch (Exception monEx) { LogService.Warn("Monitor tick failed: " + monEx.Message); }
        };
        if (!_safeMode) _monitorTimer.Start();

        _autoScanTimer = new DispatcherTimer();
        _autoScanTimer.Tick += AutoScanTimer_Tick;

        if (!_safeMode)
        {
            ThemeService.ThemeChanged += (_, _) =>
            {
                try
                {
                    UpdateThemeLabel();
                    ApplyThemeChrome();
                    PlayThemeTransition();
                }
                catch { /* ignore */ }
            };
        }

        Loaded += OnLoaded;
        Closing += OnClosing;
        PreviewKeyDown += OnShellPreviewKeyDown;
        LogService.Info("ShellWindow constructor finished.");
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        LogService.Info($"Shell window loaded. Safe mode: {_safeMode}.");

        // Startup is intentionally split into isolated steps. Optional telemetry, categories,
        // plugin status or discovery must not take down the whole desktop shell.
        RunStartupStep("UI brightness", () =>
        {
            if (FindName("UiBrightnessSlider") is Slider slider)
                slider.Value = SettingsService.Current.UiBrightness;
            ApplyUiBrightness(SettingsService.Current.UiBrightness);
        });
        RunStartupStep("category segments", UpdateCategorySegmentState);
        RunStartupStep("theme label", () =>
        {
            if (_safeMode) ThemeLabel.Text = "· SAFE MODE";
            else
            {
                UpdateThemeLabel();
                ApplyThemeChrome();
            }
        });
        RunStartupStep("optional modules status", () => PluginsStatusControl.Text = _safeMode
            ? "Дополнительные модули отключены в безопасном режиме"
            : "Дополнительные модули отключены в минимальном режиме");
        // Recovery only rolls back stale priority changes from an interrupted previous
        // run; it never enables the governor and is safe to execute in Safe Mode.
        RunStartupStep("recover interrupted background priorities", ResourceGovernorService.RecoverInterruptedLeases);

        if (!_safeMode)
        {
            RunStartupStep("performance initialization", PerformanceService.Initialize);
            RunStartupStep("performance profile", PerformanceService.ApplyProfileFromSettings);
        }
        else
        {
            RunStartupStep("safe mode feature restrictions", () =>
            {
                CpuText.Text = "CPU — (safe mode)";
                RamText.Text = "RAM — (safe mode)";
                GpuUsageControl.Text = "GPU 3D —";
                VramUsageControl.Text = "VRAM —";
                if (FindName("ThemeButton") is Button themeButton) themeButton.IsEnabled = false;
                if (FindName("ProfileButton") is Button profileButton) profileButton.IsEnabled = false;
                if (FindName("MusicButton") is Button musicButton) musicButton.IsEnabled = false;
                if (FindName("MusicPlayerWidget") is UIElement mediaWidget) mediaWidget.Visibility = Visibility.Collapsed;
                if (FindName("VideoPlayerButton") is Button videoButton) videoButton.IsEnabled = false;
                ScanGamesButton.IsEnabled = false;
                AutoScanControl.IsEnabled = false;
                OnlyGameModeControl.IsEnabled = false;
                ResourceGovernorControl.IsEnabled = false;
                ExportPerformanceReportControl.IsEnabled = false;
                PerformanceReportStatusControl.Text = "Экспорт замеров отключён в безопасном режиме";
                ScanIntervalControl.IsEnabled = false;
            });
        }

        RunStartupStep("library load", ReloadLibrary);
        if (!_safeMode)
        {
            RunStartupStep("performance snapshot", RefreshMonitor);
            RunStartupStep("resource governor controls", UpdateResourceGovernorControls);
            RunStartupStep("performance report controls", UpdatePerformanceReportControls);
            RunStartupStep("legacy only-game mode state", () =>
            {
                // The old auto-minimize mode is retired in the desktop-shell experience.
                // The upgrade migration clears the saved flag; keep the shell visible for media.
                _onlyGameModeActive = false;
                UpdateOnlyGameModeButton();
            });
            RunStartupStep("manual library scan mode", () =>
            {
                _autoScanTimer.Stop();
                ScanStatusControl.Text = "Сканирование библиотеки запускается вручную";
            });
        }
        else
        {
            RunStartupStep("safe mode status", () => ScanStatusControl.Text = "Автосканирование отключено в безопасном режиме");
        }

        RunStartupStep("health snapshot", () =>
        {
            try
            {
                var health = HealthCheckService.RunQuick();
                var failed = health.Split('\n').Count(line => line.StartsWith("[!!]", StringComparison.Ordinal));
                if (failed > 0)
                    LogService.Warn("Health check reported " + failed + " issue(s). See healthcheck-latest.txt");
                else
                    LogService.Info("Health check: all checks passed.");
            }
            catch (Exception healthEx)
            {
                LogService.Warn("Health check failed: " + healthEx.Message);
            }
        });
        RunStartupStep("ready status", () => StatusText.Text = _safeMode
            ? "Aether · Safe Mode · F5 сканирование · Esc выход · F1 диагностика"
            : _onlyGameModeActive
                ? "Режим «Только игра» · игровые сессии отслеживаются"
                : "Aether готов · " + ThemeService.GetDisplayName(ThemeService.CurrentThemeId ?? "warface")
                  + " · F5 сканирование · Esc выход · F1 диагностика");
        IsStartupHealthy = !_startupHadErrors;
        LogService.Info(IsStartupHealthy ? "Shell startup completed successfully." : "Shell startup completed with degraded components.");
    }


    private void OnShellPreviewKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            if (e.Key == Key.F5)
            {
                e.Handled = true;
                ScanGames_Click(sender, new RoutedEventArgs());
                return;
            }
            if (e.Key == Key.F1)
            {
                e.Handled = true;
                try
                {
                    var report = HealthCheckService.RunFull() + Environment.NewLine + DiagnosticReportService.BuildReport();
                    var path = Path.Combine(SettingsService.AppDir, "diagnostic-latest.txt");
                    File.WriteAllText(path, report);
                    StatusText.Text = "Диагностика сохранена: " + path;
                    LogService.Info("Diagnostic report written to " + path);
                }
                catch (Exception diagEx)
                {
                    LogService.Error("Diagnostic export failed", diagEx);
                    StatusText.Text = "Не удалось сохранить диагностику";
                }
                return;
            }
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                ExitToWindows_Click(sender, new RoutedEventArgs());
            }
        }
        catch (Exception ex)
        {
            LogService.Warn("Shell hotkey handler failed: " + ex.Message);
        }
    }

    private void RunStartupStep(string name, Action action)
    {
        try
        {
            action();
            LogService.Info("Startup step completed: " + name);
        }
        catch (Exception ex)
        {
            _startupHadErrors = true;
            IsStartupHealthy = false;
            LogService.Error("Startup step failed: " + name, ex);
            try
            {
                StatusText.Text = "Запуск неполный: " + name + ". Подробности в журнале.";
            }
            catch { /* the recovery window in App handles failures outside the shell */ }
        }
    }

    public void ShowRuntimeWarning(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(new Action(() => ShowRuntimeWarning(message)));
            return;
        }
        if (!_isClosing) StatusText.Text = message;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_isClosing) return;
        LogService.Info("ShellWindow closing requested.");
        _isClosing = true;
        try { _autoScanTimer.Stop(); } catch { }
        try { _lifetimeCts.Cancel(); } catch (Exception ex) { LogService.Warn("Could not cancel shell background work: " + ex.Message); }
        try { _onlyGameModeScanCts.Cancel(); _onlyGameModeScanCts.Dispose(); } catch (Exception ex) { LogService.Warn("Could not cancel only-game scan work: " + ex.Message); }
        try { _gameSessionTracker.Dispose(); } catch (Exception ex) { LogService.Error("Game session tracker shutdown failed", ex); }
        try { _videoPlayerWindow?.Close(); } catch (Exception ex) { LogService.Warn("Could not close the video mini-player: " + ex.Message); }
        _videoPlayerWindow = null;
        try { if (_monitoringGameSession) _performanceReports.EndSession(); } catch (Exception ex) { LogService.Warn("Could not finalize the in-memory performance report: " + ex.Message); }
        try { ResourceGovernorService.Release("Aether shutdown"); } catch (Exception ex) { LogService.Error("Resource governor shutdown rollback failed", ex); }
        try { SettingsService.Save(); } catch (Exception ex) { LogService.Error("Shell settings save failed", ex); }
        try { _clockTimer.Stop(); } catch { }
        try { _monitorTimer.Stop(); } catch { }
    }

    private void UpdateThemeLabel()
    {
        var s = ThemeService.CurrentStrings;
        ThemeLabel.Text = s.BrandSubtitle;
        if (FindName("BrandTitleText") is TextBlock brand)
            brand.Text = s.BrandTitle;
        if (FindName("BrandMottoText") is TextBlock motto)
            motto.Text = s.BrandMotto;
    }

    private void ApplyThemeChrome()
    {
        var s = ThemeService.CurrentStrings;
        try
        {
            ThemeButton.Content = s.ThemeButton;
            UpdateCategorySegmentState();
            if (FindName("BrandSigilText") is TextBlock sigil)
                sigil.Text = s.Sigil;
            ThemeButton.ToolTip = "Текущий стиль: " + ThemeService.GetDisplayName(ThemeService.CurrentThemeId ?? "warface") + " · нажмите для смены";
            ProfileButton.Content = s.ProfileButton;
            if (FindName("ExitButton") is Button exitBtn)
            {
                exitBtn.Content = s.ExitButton;
                exitBtn.ToolTip = s.ExitButton + " (Esc)";
            }
            if (FindName("MinimizeButton") is Button minBtn)
                minBtn.Content = s.MinimizeButton;
            ScanGamesButton.Content = s.ScanButton;
            if (FindName("SidebarAddButton") is Button sidebarAddButton)
                sidebarAddButton.Content = s.AddButton;
            if (FindName("AddItemButton") is Button addBtn)
                addBtn.Content = s.AddButton;
            if (FindName("LibraryHeaderText") is TextBlock libHdr)
                libHdr.Text = s.LibraryHeader;
            if (FindName("SearchPlaceholderText") is TextBlock searchPh)
                searchPh.Text = s.SearchPlaceholder;
            if (FindName("VideoPlayerButton") is Button videoBtn)
                videoBtn.Content = s.VideoButton;
            if (FindName("EmptyStateTitle") is TextBlock emptyTitle)
                emptyTitle.Text = s.EmptyLibrary.Split('.')[0].Trim();
            if (FindName("EmptyStateSubtitle") is TextBlock emptySub)
                emptySub.Text = s.EmptyLibrary;
            if (FindName("ActionsHeaderText") is TextBlock actHdr)
                actHdr.Text = s.ActionsHeader;
            if (FindName("ActionsHintText") is TextBlock actHint)
                actHint.Text = s.ActionsHint;
            if (FindName("FiltersHeaderText") is TextBlock filHdr)
                filHdr.Text = s.FiltersHeader;
            if (FindName("MonitorHeaderText") is TextBlock monitorHdr)
                monitorHdr.Text = s.MonitorHeader;
            if (FindName("MediaHeaderText") is TextBlock mediaHdr)
                mediaHdr.Text = s.MediaHeader;
            UpdateResourceGovernorControls();
            if (!_safeMode)
                StatusText.Text = s.ReadyStatus;
            else
                StatusText.Text = s.SafeStatus;
        }
        catch (Exception ex)
        {
            LogService.Warn("ApplyThemeChrome failed: " + ex.Message);
        }
    }

    private void PlayThemeTransition()
    {
        if (_safeMode) return;
        try
        {
            var ms = Math.Clamp(ThemeService.CurrentMotion.ThemeTransitionMs, 50, 600);
            var style = ThemeService.CurrentMotion.Style;
            var easing = style switch
            {
                "crimson" => (IEasingFunction)new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.22 },
                "imperial" => new CubicEase { EasingMode = EasingMode.EaseOut },
                "tactical" => new QuadraticEase { EasingMode = EasingMode.EaseOut },
                _ => new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };

            if (FindName("LibraryList") is UIElement list)
            {
                list.BeginAnimation(UIElement.OpacityProperty, null);
                list.BeginAnimation(UIElement.RenderTransformProperty, null);
                var opacity = new DoubleAnimation(0.12, 1.0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = easing };
                list.BeginAnimation(UIElement.OpacityProperty, opacity);

                // Each pack has its own motion signature: ceremonial rise, redline surge, or tactical snap.
                if (style == "crimson")
                {
                    var scale = new ScaleTransform(0.955, 0.955);
                    list.RenderTransformOrigin = new Point(0.5, 0.5);
                    list.RenderTransform = scale;
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.955, 1.0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = easing });
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.955, 1.0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = easing });
                }
                else
                {
                    var startY = style == "imperial" ? 18d : 8d;
                    var slide = new TranslateTransform(0, startY);
                    list.RenderTransform = slide;
                    slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(startY, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = easing });
                }
            }

            if (FindName("BrandSigilText") is TextBlock brandSigil)
            {
                brandSigil.BeginAnimation(UIElement.OpacityProperty, null);
                brandSigil.RenderTransformOrigin = new Point(0.5, 0.5);
                if (style == "imperial")
                {
                    var rotate = new RotateTransform(-22);
                    brandSigil.RenderTransform = rotate;
                    rotate.BeginAnimation(RotateTransform.AngleProperty,
                        new DoubleAnimation(-22, 0, TimeSpan.FromMilliseconds(ms + 70)) { EasingFunction = easing });
                }
                else if (style == "crimson")
                {
                    var scale = new ScaleTransform(0.58, 0.58);
                    brandSigil.RenderTransform = scale;
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty,
                        new DoubleAnimation(0.58, 1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = easing });
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty,
                        new DoubleAnimation(0.58, 1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = easing });
                }
                else
                {
                    var snap = new TranslateTransform(9, 0);
                    brandSigil.RenderTransform = snap;
                    snap.BeginAnimation(TranslateTransform.XProperty,
                        new DoubleAnimation(9, 0, TimeSpan.FromMilliseconds(Math.Max(70, ms - 35))) { EasingFunction = easing });
                }
                brandSigil.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(Math.Max(70, ms - 20))) { EasingFunction = easing });
            }

            if (FindName("ThemeBackdropEmblem") is TextBlock watermark)
            {
                watermark.BeginAnimation(UIElement.OpacityProperty, null);
                watermark.RenderTransformOrigin = new Point(0.5, 0.5);
                Transform watermarkTransform = style switch
                {
                    "imperial" => new RotateTransform(-7),
                    "crimson" => new ScaleTransform(0.88, 0.88),
                    _ => new TranslateTransform(20, 0)
                };
                watermark.RenderTransform = watermarkTransform;
                if (watermarkTransform is RotateTransform rotation)
                    rotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(-7, 0, TimeSpan.FromMilliseconds(ms + 100)) { EasingFunction = easing });
                else if (watermarkTransform is ScaleTransform watermarkScale)
                {
                    watermarkScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.88, 1, TimeSpan.FromMilliseconds(ms + 80)) { EasingFunction = easing });
                    watermarkScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.88, 1, TimeSpan.FromMilliseconds(ms + 80)) { EasingFunction = easing });
                }
                else if (watermarkTransform is TranslateTransform watermarkSlide)
                    watermarkSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(20, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = easing });
                watermark.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(0.08, 0.92, TimeSpan.FromMilliseconds(ms + 60)) { EasingFunction = easing });
            }
        }
        catch (Exception ex)
        {
            LogService.Warn("Theme transition animation failed: " + ex.Message);
        }
    }

    private void PlayContentFade()
    {
        if (_safeMode) return;
        try
        {
            var ms = Math.Clamp(ThemeService.CurrentMotion.ContentFadeMs, 50, 600);
            if (FindName("LibraryList") is ListBox list)
            {
                list.BeginAnimation(UIElement.OpacityProperty, null);
                var easing = new QuadraticEase { EasingMode = EasingMode.EaseOut };
                var anim = new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(ms))
                {
                    EasingFunction = easing
                };
                list.BeginAnimation(UIElement.OpacityProperty, anim);

                // A short, bounded stagger gives each theme its own rhythm without delaying large libraries.
                var stagger = Math.Clamp(ThemeService.CurrentMotion.StaggerMs, 0, 80);
                var count = Math.Min(list.Items.Count, 16);
                for (var index = 0; index < count; index++)
                {
                    if (list.ItemContainerGenerator.ContainerFromIndex(index) is not UIElement item) continue;
                    item.BeginAnimation(UIElement.OpacityProperty, null);
                    item.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(ms))
                    {
                        BeginTime = TimeSpan.FromMilliseconds(index * stagger),
                        EasingFunction = easing
                    });
                }
            }
        }
        catch { /* best effort */ }
    }

    private void PlayLaunchPulse()
    {
        try
        {
            var duration = Math.Clamp(ThemeService.CurrentMotion.LaunchPulseMs, 50, 600);
            var style = ThemeService.CurrentMotion.Style;
            StatusText.BeginAnimation(UIElement.OpacityProperty, null);
            StatusText.RenderTransformOrigin = new Point(0.5, 0.5);
            var scalePeak = style == "crimson" ? 1.055 : style == "imperial" ? 1.025 : 1.012;
            var statusScale = new ScaleTransform(1, 1);
            StatusText.RenderTransform = statusScale;
            var scalePulse = new DoubleAnimation(1, scalePeak, TimeSpan.FromMilliseconds(duration))
            {
                AutoReverse = true,
                EasingFunction = style == "crimson"
                    ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.16 }
                    : new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            statusScale.BeginAnimation(ScaleTransform.ScaleXProperty, scalePulse);
            statusScale.BeginAnimation(ScaleTransform.ScaleYProperty, scalePulse);
            StatusText.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, style == "crimson" ? 0.48 : 0.72,
                TimeSpan.FromMilliseconds(duration)) { AutoReverse = true, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        }
        catch (Exception ex)
        {
            LogService.Warn("Launch feedback animation failed: " + ex.Message);
        }
    }

    private void RefreshMonitor()
    {
        try
        {
            var s = PerformanceService.GetSnapshot();
            var sampleUtc = DateTime.UtcNow;
            CpuText.Text = $"CPU {s.CpuPercent:0.#}%";
            RamText.Text = s.RamTotalMb > 0
                ? $"RAM {s.RamUsedMb:0}/{s.RamTotalMb:0} МБ"
                : "RAM —";
            GpuUsageControl.Text = s.Gpu3dPercent is double gpu
                ? $"GPU 3D {gpu:0.#}%"
                : "GPU 3D —";
            VramUsageControl.Text = s.GpuDedicatedMb is double vram
                ? $"VRAM {vram:0} МБ"
                : "VRAM —";
            ProfileText.Text = "Профиль: " + s.ProfileName;
            var gameActive = _gameSessionTracker.HasActiveSessions;
            if (gameActive && !_monitoringGameSession)
            {
                // The latest pre-session sample and its timestamp form an approximate baseline
                // (the monitor normally samples every 2 seconds).
                _gameStartBaselineSnapshot = _lastMonitorSnapshot;
                _performanceReports.BeginSession(_gameStartBaselineSnapshot, _lastMonitorSampleUtc, s, sampleUtc);
                _monitoringGameSession = true;
                UpdatePerformanceReportControls();
            }
            else if (gameActive)
            {
                _performanceReports.Record(s, sampleUtc);
            }
            else if (!gameActive && _monitoringGameSession)
            {
                _performanceReports.EndSession(sampleUtc);
                _monitoringGameSession = false;
                _gameStartBaselineSnapshot = null;
                UpdatePerformanceReportControls();
            }

            PerformanceDeltaControl.Text = gameActive && _gameStartBaselineSnapshot is not null
                ? FormatPerformanceDelta(_gameStartBaselineSnapshot, s)
                : gameActive
                    ? "Игра запущена · собирается исходный замер"
                    : "До игры: ожидание игрового запуска";
            if (!gameActive)
            {
                _lastMonitorSnapshot = s;
                _lastMonitorSampleUtc = sampleUtc;
            }
            // While a game is confirmed, refresh background leases more aggressively via the service.
            if (gameActive && ResourceGovernorService.Enabled)
            {
                try { ResourceGovernorService.Refresh(); }
                catch (Exception govEx) { LogService.Warn("Governor refresh during game failed: " + govEx.Message); }
            }

            ResourceGovernorStatusControl.Text = ResourceGovernorService.Status;
            if (gameActive && !_safeMode)
            {
                try
                {
                    var summary = PerformanceService.GetOptimizationSummary();
                    if (!string.IsNullOrWhiteSpace(summary) && StatusText.Text is not null
                        && !StatusText.Text.StartsWith("Сканирование", StringComparison.Ordinal)
                        && !StatusText.Text.StartsWith("Экспорт", StringComparison.Ordinal))
                    {
                        // Keep library actions readable; only annotate when status is idle-ish.
                        if (StatusText.Text.StartsWith("Aether", StringComparison.Ordinal)
                            || StatusText.Text.Contains("игр", StringComparison.OrdinalIgnoreCase)
                            || StatusText.Text.Contains("Готов", StringComparison.OrdinalIgnoreCase)
                            || StatusText.Text.Contains("оптимиз", StringComparison.OrdinalIgnoreCase)
                            || StatusText.Text.Contains("сессия", StringComparison.OrdinalIgnoreCase))
                            StatusText.Text = "Игровая сессия · " + summary;
                    }
                }
                catch { /* status is best-effort */ }
            }
        }
        catch (Exception ex)
        {
            LogService.Warn("Performance monitor refresh failed: " + ex.Message);
        }
    }

    private void ReloadLibrary()
    {
        _allItems = SettingsService.Current.Library
            .OrderBy(item => item.SortOrder)
            .ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(LibraryItemViewModel.FromDto)
            .ToList();
        RefreshCustomCategories();
        RefreshFilterOptions();
        ApplyFilter();
    }

    private void RefreshFilterOptions()
    {

        var storeOptions = SettingsService.Current.Library
            .SelectMany(item => new[] { item.Source }.Concat(item.AlternateLaunches?.Select(option => option.Source) ?? Enumerable.Empty<string>()))
            .Where(source => !string.IsNullOrWhiteSpace(source))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(source => GetStoreDisplayName(source), StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        var genreOptions = SettingsService.Current.Library
            .SelectMany(item => SplitGenres(item.Genres))
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(genre => genre, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        var signature = string.Join("\u001f", storeOptions.Select(value => value.ToUpperInvariant()))
            + "\u001e" + string.Join("\u001f", genreOptions.Select(value => value.ToUpperInvariant()));
        // Session checkpoints reload the visible cards periodically. Do not rebuild open filter controls
        // unless the actual available stores/genres have changed.
        if (string.Equals(signature, _filterOptionsSignature, StringComparison.Ordinal)) return;

        var selectedStore = (StoreFilterControl.SelectedItem as ComboBoxItem)?.Tag as string ?? "All";
        var selectedGenre = (GenreFilterControl.SelectedItem as ComboBoxItem)?.Tag as string ?? "All";
        _updatingFilterOptions = true;
        try
        {
            StoreFilterControl.Items.Clear();
            StoreFilterControl.Items.Add(new ComboBoxItem { Content = "Все магазины", Tag = "All" });
            foreach (var store in storeOptions)
                StoreFilterControl.Items.Add(new ComboBoxItem { Content = GetStoreDisplayName(store), Tag = store });
            StoreFilterControl.SelectedItem = StoreFilterControl.Items.Cast<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag as string, selectedStore, StringComparison.OrdinalIgnoreCase))
                ?? StoreFilterControl.Items[0];

            GenreFilterControl.Items.Clear();
            GenreFilterControl.Items.Add(new ComboBoxItem { Content = "Все жанры", Tag = "All" });
            foreach (var genre in genreOptions)
                GenreFilterControl.Items.Add(new ComboBoxItem { Content = genre, Tag = genre });
            GenreFilterControl.SelectedItem = GenreFilterControl.Items.Cast<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag as string, selectedGenre, StringComparison.OrdinalIgnoreCase))
                ?? GenreFilterControl.Items[0];
            _filterOptionsSignature = signature;
        }
        finally
        {
            _updatingFilterOptions = false;
        }
    }

    private static IEnumerable<string> SplitGenres(string? value) => (value ?? "")
        .Split(new[] { ',', ';', '|', '/', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(genre => genre.Length > 0);

    private void RefreshCustomCategories()
    {
        CustomCategoryHost.Children.Clear();
        var categories = SettingsService.Current.Library
            .Select(item => item.Category?.Trim() ?? "")
            .Where(category => !string.IsNullOrWhiteSpace(category)
                && !string.Equals(category, "Games", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(category, "Apps", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(category => category, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (categories.Count > 0)
        {
            CustomCategoryHost.Children.Add(new TextBlock
            {
                Text = "МОИ КАТЕГОРИИ",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = (System.Windows.Media.Brush)FindResource("TextDim"),
                Margin = new Thickness(8, 8, 0, 6)
            });
        }

        foreach (var category in categories)
        {
            var button = new Button
            {
                Content = category,
                Tag = "CustomCategory:" + category,
                Style = (Style)FindResource("GhostButton"),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 2, 0, 2),
                ToolTip = "Показать категорию: " + category
            };
            button.Click += Category_Click;
            CustomCategoryHost.Children.Add(button);
        }
    }

    private void ApplyFilter()
    {
        IEnumerable<LibraryItemViewModel> query = _allItems;
        if (!_showHiddenItems)
            query = query.Where(x => !x.IsHidden);
        if (_currentCategory == "Favorites")
            query = query.Where(x => x.IsFavorite);
        else if (string.Equals(_currentCategory, "Games", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => string.Equals(x.ItemType, "game", StringComparison.OrdinalIgnoreCase));
        else if (string.Equals(_currentCategory, "Apps", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => string.Equals(x.ItemType, "app", StringComparison.OrdinalIgnoreCase));
        else if (_currentCategory.StartsWith("CustomCategory:", StringComparison.Ordinal))
        {
            var customCategory = _currentCategory["CustomCategory:".Length..];
            query = query.Where(x => string.Equals(x.Category, customCategory, StringComparison.OrdinalIgnoreCase));
        }

        var selectedStore = (StoreFilterControl?.SelectedItem as ComboBoxItem)?.Tag as string ?? "All";
        if (!string.Equals(selectedStore, "All", StringComparison.OrdinalIgnoreCase))
            query = query.Where(item => item.AvailableSources.Any(source =>
                string.Equals(source, selectedStore, StringComparison.OrdinalIgnoreCase)));

        var selectedGenre = (GenreFilterControl?.SelectedItem as ComboBoxItem)?.Tag as string ?? "All";
        if (!string.Equals(selectedGenre, "All", StringComparison.OrdinalIgnoreCase))
            query = query.Where(item => SplitGenres(item.Genres).Any(genre =>
                string.Equals(genre, selectedGenre, StringComparison.CurrentCultureIgnoreCase)));

        var search = SearchBox.Text?.Trim() ?? "";
        if (!string.IsNullOrEmpty(search))
            query = query.Where(x => x.Title.Contains(search, StringComparison.OrdinalIgnoreCase)
                || x.MetadataDisplay.Contains(search, StringComparison.OrdinalIgnoreCase)
                || x.MetadataToolTip.Contains(search, StringComparison.OrdinalIgnoreCase)
                || (x.Genres ?? string.Empty).Contains(search, StringComparison.OrdinalIgnoreCase)
                || x.AvailableSources.Any(source => source.Contains(search, StringComparison.OrdinalIgnoreCase))
                || x.Source.Contains(search, StringComparison.OrdinalIgnoreCase)
                || x.AlternateStoreDisplay.Contains(search, StringComparison.OrdinalIgnoreCase));

        var list = query.ToList();
        LibraryList.ItemsSource = list;
        EmptyState.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PlayContentFade();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void LibraryFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUiReady && !_updatingFilterOptions) ApplyFilter();
    }

    private void ResetLibraryFilters_Click(object sender, RoutedEventArgs e)
    {
        if (StoreFilterControl.Items.Count > 0) StoreFilterControl.SelectedIndex = 0;
        if (GenreFilterControl.Items.Count > 0) GenreFilterControl.SelectedIndex = 0;
        SearchBox.Clear();
        ApplyFilter();
    }

    private void UpdateCategorySegmentState()
    {
        var selectedBackground = TryFindResource("ThemeSegmentSelectedBrush") as Brush;
        var idleBackground = TryFindResource("ThemeSegmentSurfaceBrush") as Brush;
        var selectedForeground = TryFindResource("ThemeSegmentSelectedTextBrush") as Brush;
        var idleForeground = TryFindResource("ThemeSegmentTextBrush") as Brush;
        var selectedBorder = TryFindResource("Accent") as Brush;
        var idleBorder = TryFindResource("ThemePanelBorderBrush") as Brush;

        foreach (var item in new[]
        {
            (Name: "AllCategoryButton", Tag: "All"),
            (Name: "GamesCategoryButton", Tag: "Games"),
            (Name: "FavoritesCategoryButton", Tag: "Favorites")
        })
        {
            if (FindName(item.Name) is not Button button) continue;
            var selected = string.Equals(_currentCategory, item.Tag, StringComparison.OrdinalIgnoreCase);
            button.Background = selected ? selectedBackground : idleBackground;
            button.Foreground = selected ? selectedForeground : idleForeground;
            button.BorderBrush = selected ? selectedBorder : idleBorder;
            button.BorderThickness = selected ? new Thickness(1.5) : new Thickness(1);
            button.FontWeight = selected ? FontWeights.Bold : FontWeights.SemiBold;
            button.Effect = selected ? TryFindResource("ThemePanelShadow") as System.Windows.Media.Effect : null;
        }
    }

    private void CategorySegment_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not Button button) return;
        if (button.Tag is string tag && string.Equals(_currentCategory, tag, StringComparison.OrdinalIgnoreCase)) return;
        button.Background = TryFindResource("ThemeSegmentHoverBrush") as Brush;
        button.Foreground = TryFindResource("ThemeSegmentSelectedTextBrush") as Brush;
    }

    private void CategorySegment_MouseLeave(object sender, MouseEventArgs e)
        => UpdateCategorySegmentState();

    private void UiBrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || !double.IsFinite(e.NewValue)) return;
        ApplyUiBrightness(e.NewValue);
    }

    private void ApplyUiBrightness(double value)
    {
        var brightness = Math.Clamp(double.IsFinite(value) ? value : 100.0, 45.0, 100.0);
        SettingsService.Current.UiBrightness = brightness;
        if (FindName("UiBrightnessValueText") is TextBlock valueText)
            valueText.Text = Math.Round(brightness).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%";
        if (FindName("UiBrightnessOverlay") is Border overlay)
            overlay.Opacity = Math.Clamp((100.0 - brightness) / 100.0 * 0.62, 0.0, 0.35);
    }

    private void UiBrightnessSlider_CommitMouse(object sender, MouseButtonEventArgs e)
        => SaveUiBrightness();

    private void UiBrightnessSlider_CommitKey(object sender, KeyEventArgs e)
        => SaveUiBrightness();

    private void SaveUiBrightness()
    {
        if (IsLoaded) SettingsService.Save();
    }

    private void Category_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            _currentCategory = tag;
            UpdateCategorySegmentState();
            ApplyFilter();
        }
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_safeMode)
        {
            StatusText.Text = "Смена темы временно отключена в безопасном режиме";
            return;
        }

        var order = new[] { "warface", "warhammer", "crimson" };
        var current = ThemeService.CurrentThemeId ?? "warface";
        var idx = Array.IndexOf(order, current);
        var next = order[(idx + 1) % order.Length];
        ThemeService.ApplyTheme(next);
        StatusText.Text = ThemeService.CurrentStrings.ReadyStatus + " · " + ThemeService.GetDisplayName(next);
    }

    private void ProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (_safeMode)
        {
            StatusText.Text = "Профили производительности отключены в безопасном режиме";
            return;
        }

        var order = new[] { "normal", "max", "quiet" };
        var current = SettingsService.Current.PerformanceProfile ?? "normal";
        var idx = Array.IndexOf(order, current);
        var next = order[(idx + 1) % order.Length];
        var profile = next switch
        {
            "max" => PerformanceService.Profile.MaxPerformance,
            "quiet" => PerformanceService.Profile.Quiet,
            _ => PerformanceService.Profile.Normal
        };
        PerformanceService.ApplyProfile(profile);
        RefreshMonitor();
        StatusText.Text = "Профиль: " + next;
    }


    private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        try
        {
            if (e.ClickCount == 2)
            {
                WindowState = WindowState == WindowState.Maximized
                    ? WindowState.Normal
                    : WindowState.Maximized;
                e.Handled = true;
                return;
            }
            if (WindowState == WindowState.Maximized)
                return;
            DragMove();
        }
        catch (Exception ex)
        {
            LogService.Warn("Title bar drag failed: " + ex.Message);
        }
    }

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e)
    {
        try { WindowState = WindowState.Minimized; }
        catch (Exception ex) { LogService.Warn("Minimize failed: " + ex.Message); }
    }

    private void ExitToWindows_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "Выйти из Aether и вернуться в обычный Windows?",
            "Aether", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result == MessageBoxResult.Yes)
        {
            LogService.Info("User requested exit to Windows");
            System.Windows.Application.Current.Shutdown();
        }
    }

    private void AddItem_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AddLibraryItemWindow { Owner = this };
        if (dialog.ShowDialog() != true) return;

        var path = dialog.SelectedPath;
        var duplicate = SettingsService.Current.Library.FirstOrDefault(item =>
            !string.IsNullOrWhiteSpace(item.Path)
            && string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        if (duplicate is not null)
        {
            StatusText.Text = "Уже в библиотеке: " + duplicate.Title;
            return;
        }

        SettingsService.Current.Library.Add(new LibraryItemDto
        {
            Title = dialog.ItemTitle,
            Path = path,
            IconPath = dialog.SelectedIconPath,
            Category = dialog.Category,
            ItemType = dialog.ItemType,
            Source = "manual",
            SortOrder = SettingsService.Current.Library.Count == 0 ? 0 : SettingsService.Current.Library.Max(item => item.SortOrder) + 1
        });
        SettingsService.Save();
        ReloadLibrary();
        StatusText.Text = "Добавлено: " + dialog.ItemTitle;
    }

    private async void ScanGames_Click(object sender, RoutedEventArgs e)
    {
        if (_safeMode)
        {
            StatusText.Text = "Сканирование отключено в безопасном режиме";
            return;
        }
        await RunLibraryScanAsync(isAutomatic: false, _lifetimeCts.Token);
    }

    private void UpdatePerformanceReportControls()
    {
        if (_safeMode)
        {
            ExportPerformanceReportControl.IsEnabled = false;
            PerformanceReportStatusControl.Text = "Экспорт замеров отключён в безопасном режиме";
            return;
        }

        var count = _performanceReports.CompletedSessionCount;
        ExportPerformanceReportControl.IsEnabled = count > 0;
        ExportPerformanceReportControl.Content = count > 0
            ? $"Экспорт замеров ({count})"
            : "Экспорт замеров игры";
        PerformanceReportStatusControl.Text = count > 0
            ? _performanceReports.IsRecording
                ? $"Готово отчётов: {count} · записывается новая сессия"
                : $"Готово отчётов: {count} · хранится до 5 последних сессий в памяти"
            : _performanceReports.IsRecording
                ? "Идёт запись метрик · экспорт станет доступен после завершения игры"
                : "Отчёт появится после завершения игровой сессии";
    }

    private void ExportPerformanceReport_Click(object sender, RoutedEventArgs e)
    {
        if (_safeMode)
        {
            StatusText.Text = "Экспорт замеров отключён в безопасном режиме";
            return;
        }

        try
        {
            if (_performanceReports.CompletedSessionCount == 0)
            {
                StatusText.Text = "Нет завершённых игровых сессий для экспорта";
                return;
            }

            var dialog = new SaveFileDialog
            {
                Title = "Сохранить замеры производительности Aether",
                Filter = "CSV (*.csv)|*.csv",
                FileName = $"Aether-performance-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
                AddExtension = true,
                DefaultExt = ".csv",
                OverwritePrompt = true
            };
            if (dialog.ShowDialog(this) != true) return;

            var exported = _performanceReports.ExportCompletedReports(dialog.FileName);
            StatusText.Text = $"Экспортировано отчётов: {exported}";
            LogService.Info($"Privacy-safe game performance reports exported: {exported} session(s).");
        }
        catch (Exception ex)
        {
            LogService.Error("Game performance report export failed", ex);
            MessageBox.Show(this, "Не удалось сохранить замеры: " + ex.Message, "Aether", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string FormatPerformanceDelta(PerformanceService.Snapshot baseline, PerformanceService.Snapshot current)
    {
        static string Delta(double before, double now, string unit) =>
            $"{now - before:+0.#;-0.#;0}{unit}";
        static string Value(double? value, string unit) => value.HasValue ? $"{value.Value:0.#}{unit}" : "—";
        static string OptionalDelta(double? before, double? now, string unit) =>
            before.HasValue && now.HasValue ? Delta(before.Value, now.Value, unit) : "—";

        return "До игры: CPU " + baseline.CpuPercent.ToString("0.#") + "% · RAM " + baseline.RamUsedMb.ToString("0") + " МБ · GPU "
            + Value(baseline.Gpu3dPercent, "%") + " · VRAM " + Value(baseline.GpuDedicatedMb, " МБ")
            + "\nСейчас: CPU " + current.CpuPercent.ToString("0.#") + "% · RAM " + current.RamUsedMb.ToString("0") + " МБ · GPU "
            + Value(current.Gpu3dPercent, "%") + " · VRAM " + Value(current.GpuDedicatedMb, " МБ")
            + "\nΔ: CPU " + Delta(baseline.CpuPercent, current.CpuPercent, " п.п.")
            + " · RAM " + Delta(baseline.RamUsedMb, current.RamUsedMb, " МБ")
            + " · GPU " + OptionalDelta(baseline.Gpu3dPercent, current.Gpu3dPercent, " п.п.")
            + " · VRAM " + OptionalDelta(baseline.GpuDedicatedMb, current.GpuDedicatedMb, " МБ");
    }

    private void ToggleResourceGovernor_Click(object sender, RoutedEventArgs e)
    {
        if (_safeMode)
        {
            StatusText.Text = "Снижение фоновой нагрузки отключено в безопасном режиме";
            return;
        }

        try
        {
            if (!ResourceGovernorService.Enabled
                && !SettingsService.Current.BackgroundProcessRules.Any(rule =>
                    string.Equals(rule.Action, "belownormal", StringComparison.OrdinalIgnoreCase)))
            {
                OpenBackgroundAppRules_Click(sender, e);
                return;
            }

            ResourceGovernorService.Enabled = !ResourceGovernorService.Enabled;
            UpdateResourceGovernorControls();
            StatusText.Text = ResourceGovernorService.Enabled
                ? "Снижение фоновой нагрузки будет применяться после обнаружения игры"
                : "Исходные приоритеты фоновых процессов восстановлены";
        }
        catch (Exception ex)
        {
            LogService.Error("Resource governor setting update failed", ex);
            StatusText.Text = "Не удалось изменить настройку снижения фоновой нагрузки";
        }
    }

    private void UpdateResourceGovernorControls()
    {
        var enabled = ResourceGovernorService.Enabled;
        ResourceGovernorControl.Content = enabled
            ? ThemeService.CurrentStrings.GovernorOn
            : ThemeService.CurrentStrings.GovernorOff;
        ResourceGovernorControl.ToolTip = enabled
            ? "Включено: во время подтверждённой игры Aether временно снижает CPU priority фоновых приложений. Никакие процессы не приостанавливаются и не завершаются."
            : "Выключено. При включении приоритеты фоновых приложений будут временно снижаться только во время подтверждённой игровой сессии.";
        ResourceGovernorStatusControl.Text = ResourceGovernorService.Status;
        ResourceGovernorControl.IsEnabled = !_safeMode;
        ResourceGovernorControl.Visibility = Visibility.Visible;
        ResourceGovernorStatusControl.Visibility = Visibility.Visible;
    }

    private void OpenBackgroundAppRules_Click(object sender, RoutedEventArgs e)
    {
        if (_safeMode)
        {
            StatusText.Text = "Настройка фоновых приложений недоступна в безопасном режиме";
            return;
        }

        var window = new BackgroundAppRulesWindow { Owner = this };
        window.ShowDialog();
        UpdateResourceGovernorControls();
    }

    private void ToggleOnlyGameMode_Click(object sender, RoutedEventArgs e)
    {
        if (_safeMode)
        {
            StatusText.Text = "Режим «Только игра» отключён в безопасном режиме";
            return;
        }

        var settings = SettingsService.Current;
        settings.OnlyGameModeEnabled = !settings.OnlyGameModeEnabled;
        SettingsService.Save();
        UpdateOnlyGameModeButton();
        EvaluateOnlyGameMode();

        if (!_onlyGameModeActive)
            StatusText.Text = settings.OnlyGameModeEnabled
                ? "Режим «Только игра» включён; активируется при обнаружении игровой сессии"
                : "Режим «Только игра» выключен";
    }

    private void UpdateOnlyGameModeButton()
    {
        if (_safeMode) return;
        OnlyGameModeControl.Content = SettingsService.Current.OnlyGameModeEnabled
            ? "Только игра: вкл."
            : "Только игра: выкл.";
        OnlyGameModeControl.ToolTip = SettingsService.Current.OnlyGameModeEnabled
            ? "Включено: при активной игровой сессии приостанавливаются необязательные таймеры. Окно Aether не сворачивается"
            : "Выключено: Aether работает в обычном режиме";
    }

    private void EvaluateOnlyGameMode()
    {
        if (_safeMode || _isClosing) return;

        var shouldBeActive = SettingsService.Current.OnlyGameModeEnabled
            && _gameSessionTracker.HasActiveSessions;
        if (shouldBeActive == _onlyGameModeActive) return;

        if (shouldBeActive) EnterOnlyGameMode();
        else ExitOnlyGameMode();
    }

    private void EnterOnlyGameMode()
    {
        if (_onlyGameModeActive || _isClosing || _safeMode) return;
        _onlyGameModeActive = true;

        // Keep process monitoring in GameSessionTracker alive; only optional UI work is paused.
        _clockTimer.Stop();
        _monitorTimer.Stop();
        _autoScanTimer.Stop();
        try { _onlyGameModeScanCts.Cancel(); } catch (ObjectDisposedException) { }

        StatusText.Text = "Режим «Только игра»: фоновые обновления приостановлены; окно Aether остаётся открытым";
        LogService.Info("Only Game mode entered; optional shell timers paused without changing window visibility or state.");
    }

    private void ExitOnlyGameMode()
    {
        if (!_onlyGameModeActive) return;
        _onlyGameModeActive = false;

        if (!_isClosing && !_safeMode)
        {
            _clockTimer.Start();
            _monitorTimer.Start();
            RefreshMonitor();
            try { _onlyGameModeScanCts.Dispose(); } catch { }
            _onlyGameModeScanCts = new CancellationTokenSource();
            ConfigureAutoScan(scanIfDue: false);
        }

        if (!_isClosing) StatusText.Text = "Игровая сессия завершена · обычный режим Aether восстановлен";
        LogService.Info("Only Game mode exited; shell timers restored.");
    }

    private async void AutoScanTimer_Tick(object? sender, EventArgs e)
    {
        await RunAutomaticLibraryScanAsync();
    }

    private async Task RunAutomaticLibraryScanAsync()
    {
        if (!SettingsService.Current.AutoScanEnabled || _isClosing || _onlyGameModeActive) return;
        using var scanCts = CancellationTokenSource.CreateLinkedTokenSource(
            _lifetimeCts.Token, _onlyGameModeScanCts.Token);
        await RunLibraryScanAsync(isAutomatic: true, scanCts.Token);
    }

    private void ConfigureAutoScan(bool scanIfDue)
    {
        // Minimal-shell policy: game libraries are refreshed only on explicit user action.
        // A legacy AutoScanEnabled value is retained in settings for migration compatibility,
        // but no background timer or automatic disk scan is started.
        _autoScanTimer.Stop();
        AutoScanControl.Content = "Автосканирование отключено";
        AutoScanControl.IsEnabled = false;
        ScanIntervalControl.IsEnabled = false;
        ScanStatusControl.Text = "Сканирование библиотеки запускается вручную";
    }

    private void ToggleAutoScan_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = "Фоновое автосканирование отключено в минимальном режиме Aether";
        ConfigureAutoScan(scanIfDue: false);
    }

    private void CycleScanInterval_Click(object sender, RoutedEventArgs e)
    {
        if (_safeMode) return;
        var settings = SettingsService.Current;
        var intervals = new[] { 15, 30, 60, 120 };
        var currentIndex = Array.IndexOf(intervals, settings.AutoScanIntervalMinutes);
        settings.AutoScanIntervalMinutes = intervals[(currentIndex + 1 + intervals.Length) % intervals.Length];
        SettingsService.Save();
        ConfigureAutoScan(scanIfDue: false);
        StatusText.Text = $"Интервал сканирования: {settings.AutoScanIntervalMinutes} мин";
    }

    private async Task RunLibraryScanAsync(bool isAutomatic, CancellationToken cancellationToken)
    {
        var entered = false;
        try
        {
            if (_isClosing) return;
            entered = await _scanGate.WaitAsync(0, cancellationToken);
            if (!entered)
            {
                if (!isAutomatic) StatusText.Text = "Сканирование уже выполняется";
                return;
            }

            if (_isClosing) return;
            ScanGamesButton.IsEnabled = false;
            if (!isAutomatic) StatusText.Text = ThemeService.CurrentStrings.ScanningStatus;
            ScanStatusControl.Text = isAutomatic ? "Автоматическое обновление…" : "Сканирование…";

            var vkPlayRoot = SettingsService.Current.VkPlayGamesDirectory;
            var scan = await Task.Run(
                () => GameLibraryScanner.ScanAllAsync(vkPlayRoot, cancellationToken),
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            var imported = GameLibraryScanner.ImportInto(SettingsService.Current.Library, scan.Items);
            var remappedIds = GameLibraryScanner.MergeExistingCrossStoreDuplicates(SettingsService.Current);
            _gameSessionTracker.RemapLibraryItemIds(remappedIds);
            var mergedDuplicates = remappedIds.Count;
            var now = DateTime.UtcNow;
            SettingsService.Current.LastLibraryScanUtc = now;
            SettingsService.Save();
            ReloadLibrary();
            if (SettingsService.Current.AutoScanEnabled && !_isClosing && !_onlyGameModeActive)
            {
                _autoScanTimer.Stop();
                _autoScanTimer.Interval = TimeSpan.FromMinutes(SettingsService.Current.AutoScanIntervalMinutes);
                _autoScanTimer.Start();
            }

            var steam = scan.DetectedBySource.GetValueOrDefault("steam");
            var epic = scan.DetectedBySource.GetValueOrDefault("epic");
            var battleNet = scan.DetectedBySource.GetValueOrDefault("battlenet");
            var ubisoft = scan.DetectedBySource.GetValueOrDefault("ubisoft");
            var eaApp = scan.DetectedBySource.GetValueOrDefault("eaapp");
            var rockstar = scan.DetectedBySource.GetValueOrDefault("rockstar");
            var vkPlayGames = scan.Items.Count(x =>
                string.Equals(x.Source, "vkplay", StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.ItemType, "game", StringComparison.OrdinalIgnoreCase));
            var summary = $"Найдено игр: Steam {steam}, Epic {epic}, VK Play {vkPlayGames}, " +
                          $"Battle.net {battleNet}, Ubisoft {ubisoft}, EA {eaApp}, Rockstar {rockstar}. " +
                          $"Добавлено {imported.Added}, обновлено {imported.Updated}, объединено дублей {mergedDuplicates}";
            if (vkPlayGames == 0)
                summary += " · при необходимости укажите папку игр VK Play";
            if (scan.Warnings.Count > 0)
                summary += $" · предупреждений: {scan.Warnings.Count}";

            var changes = imported.Added + imported.Updated + mergedDuplicates;
            ScanStatusControl.Text = changes > 0
                ? $"{now.ToLocalTime():dd.MM HH:mm} · +{imported.Added}, обновлено {imported.Updated}, объединено {mergedDuplicates}"
                : $"{now.ToLocalTime():dd.MM HH:mm} · изменений нет";
            StatusText.Text = isAutomatic && changes > 0
                ? $"Библиотека автоматически обновлена: +{imported.Added}, обновлено {imported.Updated}"
                : isAutomatic ? "Автоматическая проверка завершена · изменений нет" : summary;
            LogService.Info((isAutomatic ? "Automatic library scan: " : "Manual library scan: ") + summary);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            LogService.Info("Library scan cancelled");
        }
        catch (Exception ex)
        {
            LogService.Error("Combined game scan failed", ex);
            if (!_isClosing)
            {
                ScanStatusControl.Text = "Ошибка сканирования · подробности в журнале";
                if (!isAutomatic) StatusText.Text = "Не удалось завершить сканирование библиотек";
            }
        }
        finally
        {
            if (entered)
            {
                _scanGate.Release();
                if (!_isClosing) ScanGamesButton.IsEnabled = true;
            }
        }
    }

    private async void RefreshMetadata_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosing) return;
        if (_safeMode)
        {
            StatusText.Text = "Обновление метаданных отключено в безопасном режиме";
            return;
        }
        RefreshMetadataControl.IsEnabled = false;
        StatusText.Text = "Получение обложек и метаданных…";
        try
        {
            var librarySnapshot = SettingsService.Current.Library.ToList();
            var summary = await LibraryMetadataService.RefreshAsync(librarySnapshot, _lifetimeCts.Token);
            SettingsService.Save();
            ReloadLibrary();
            StatusText.Text = $"Метаданные: проверено {summary.Checked}, обновлено {summary.Updated}, " +
                              $"баннеров {summary.ArtworkDownloaded}, постеров {summary.PostersDownloaded}, " +
                              $"пропущено {summary.Skipped}, ошибок {summary.Failed}";
            LogService.Info(StatusText.Text);
        }
        catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested)
        {
            StatusText.Text = "Обновление метаданных отменено";
        }
        catch (Exception ex)
        {
            LogService.Error("Metadata refresh failed", ex);
            StatusText.Text = "Не удалось обновить метаданные; подробности в журнале";
        }
        finally
        {
            if (!_isClosing) RefreshMetadataControl.IsEnabled = true;
        }
    }

    private void PluginManager_StatusChanged(string status)
    {
        if (_isClosing) return;
        try
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_isClosing) PluginsStatusControl.Text = status;
            }));
        }
        catch (Exception ex) { LogService.Warn("Could not dispatch plugin status update: " + ex.Message); }
    }

    private void OpenPluginManager_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            new PluginManagerWindow { Owner = this }.ShowDialog();
            PluginsStatusControl.Text = PluginManager.StatusText;
        }
        catch (Exception ex)
        {
            LogService.Error("Could not open plugin manager", ex);
            StatusText.Text = "Не удалось открыть менеджер плагинов";
        }
    }

    private void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "Сохранить диагностический отчёт Aether",
                Filter = "Текстовый отчёт (*.txt)|*.txt",
                FileName = $"Aether-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
                AddExtension = true,
                DefaultExt = ".txt",
                OverwritePrompt = true
            };
            if (dialog.ShowDialog(this) != true) return;

            File.WriteAllText(dialog.FileName, DiagnosticReportService.BuildReport(), new System.Text.UTF8Encoding(false));
            StatusText.Text = "Диагностический отчёт сохранён";
            LogService.Info("Privacy-safe diagnostic report exported.");
        }
        catch (Exception ex)
        {
            LogService.Error("Diagnostic report export failed", ex);
            MessageBox.Show(this, "Не удалось сохранить отчёт: " + ex.Message, "Aether", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenPluginsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(PluginManager.PluginDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = PluginManager.PluginDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            LogService.Error("Could not open plugin directory", ex);
            StatusText.Text = "Не удалось открыть папку плагинов";
        }
    }

    private List<LibraryItemDto> GetSelectedLibraryItems()
    {
        var selectedIds = LibraryList.SelectedItems.Cast<LibraryItemViewModel>()
            .Select(item => item.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selectedIds.Count == 0 && LibraryList.SelectedItem is LibraryItemViewModel single)
            selectedIds.Add(single.Id);
        return SettingsService.Current.Library.Where(item => selectedIds.Contains(item.Id)).ToList();
    }

    private void BulkCategory_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedLibraryItems();
        if (selected.Count == 0)
        {
            StatusText.Text = "Выберите один или несколько элементов библиотеки";
            return;
        }

        var currentCategories = selected.Select(item => item.Category).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var initialCategory = currentCategories.Count == 1 ? currentCategories[0] : "";
        var dialog = new BulkCategoryWindow(initialCategory) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        foreach (var item in selected) item.Category = dialog.SelectedCategory;
        SettingsService.Save();
        ReloadLibrary();
        StatusText.Text = $"Категория «{dialog.SelectedCategory}» назначена: {selected.Count}";
    }

    private void BulkFavorite_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedLibraryItems();
        if (selected.Count == 0)
        {
            StatusText.Text = "Выберите один или несколько элементов библиотеки";
            return;
        }

        var setFavorite = selected.Any(item => !item.IsFavorite);
        foreach (var item in selected) item.IsFavorite = setFavorite;
        SettingsService.Save();
        ReloadLibrary();
        StatusText.Text = setFavorite
            ? $"Добавлено в избранное: {selected.Count}"
            : $"Убрано из избранного: {selected.Count}";
    }

    private void BulkHidden_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedLibraryItems();
        if (selected.Count == 0)
        {
            StatusText.Text = "Выберите один или несколько элементов библиотеки";
            return;
        }

        var hide = selected.Any(item => !item.IsHidden);
        foreach (var item in selected) item.IsHidden = hide;
        SettingsService.Save();
        ReloadLibrary();
        StatusText.Text = hide ? $"Скрыто элементов: {selected.Count}" : $"Восстановлено элементов: {selected.Count}";
    }

    private void BulkRemove_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedLibraryItems();
        if (selected.Count == 0)
        {
            StatusText.Text = "Выберите один или несколько элементов библиотеки";
            return;
        }

        if (MessageBox.Show($"Удалить из библиотеки выбранные элементы ({selected.Count})?", "Aether",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        var selectedIds = selected.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        SettingsService.Current.Library.RemoveAll(item => selectedIds.Contains(item.Id));
        SettingsService.Save();
        ReloadLibrary();
        StatusText.Text = $"Удалено элементов: {selected.Count}";
    }

    private void MoveSelectedItemUp_Click(object sender, RoutedEventArgs e) => MoveSelectedItem(-1);
    private void MoveSelectedItemDown_Click(object sender, RoutedEventArgs e) => MoveSelectedItem(1);

    private void MoveSelectedItem(int direction)
    {
        if (LibraryList.SelectedItem is not LibraryItemViewModel vm) return;
        var ordered = SettingsService.Current.Library
            .OrderBy(item => item.SortOrder)
            .ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var index = ordered.FindIndex(item => string.Equals(item.Id, vm.Id, StringComparison.OrdinalIgnoreCase));
        var target = index + direction;
        if (index < 0 || target < 0 || target >= ordered.Count) return;

        (ordered[index].SortOrder, ordered[target].SortOrder) = (ordered[target].SortOrder, ordered[index].SortOrder);
        for (var order = 0; order < ordered.Count; order++) ordered[order].SortOrder = order;
        SettingsService.Current.HasInitializedLibraryOrder = true;
        SettingsService.Save();
        ReloadLibrary();
        LibraryList.SelectedItem = _allItems.FirstOrDefault(item => item.Id == vm.Id);
        StatusText.Text = direction < 0 ? "Элемент перемещён выше" : "Элемент перемещён ниже";
    }

    private void LibraryList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        if (ItemsControl.ContainerFromElement(LibraryList, source) is ListBoxItem container)
        {
            if (!container.IsSelected) container.IsSelected = true;
            container.Focus();
        }
    }

    private void LibraryContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        menu.Items.Clear();
        if (LibraryList.SelectedItem is not LibraryItemViewModel vm) return;
        var dto = SettingsService.Current.Library.FirstOrDefault(item => item.Id == vm.Id);
        if (dto is null) return;

        var primary = new MenuItem { Header = $"Запустить через {GetStoreDisplayName(dto.Source)}" };
        primary.Tag = "primary";
        primary.Click += LaunchFromContextMenu_Click;
        menu.Items.Add(primary);

        foreach (var option in dto.AlternateLaunches ?? new List<StoreLaunchOptionDto>())
        {
            var entry = new MenuItem { Header = $"Запустить через {option.DisplayName}", Tag = option };
            entry.Click += LaunchFromContextMenu_Click;
            menu.Items.Add(entry);
        }

        if (dto.AlternateLaunches is null || dto.AlternateLaunches.Count == 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Другие магазины не обнаружены", IsEnabled = false });
        }
    }

    private void LaunchFromContextMenu_Click(object sender, RoutedEventArgs e)
    {
        if (LibraryList.SelectedItem is not LibraryItemViewModel vm || sender is not MenuItem menuItem) return;
        LaunchItem(vm, menuItem.Tag as StoreLaunchOptionDto);
    }

    private static string NormalizeLibraryPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var trimmed = Environment.ExpandEnvironmentVariables(path.Trim());
        try
        {
            var fullPath = Path.GetFullPath(trimmed);
            var root = Path.GetPathRoot(fullPath);
            if (!string.IsNullOrEmpty(root)
                && string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase))
                return fullPath;

            return fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            LogService.Warn($"Could not normalize library path '{path}': {ex.Message}");
            return trimmed;
        }
    }

    private static string GetStoreDisplayName(string source) => source.ToLowerInvariant() switch
    {
        "steam" => "Steam", "epic" => "Epic Games", "vkplay" => "VK Play",
        "battlenet" => "Battle.net", "ubisoft" => "Ubisoft Connect", "eaapp" => "EA app",
        "rockstar" => "Rockstar Games", "manual" => "Ручное добавление",
        "shortcut" => "Ярлык Windows", _ => source
    };

    private void ChooseVkPlayFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Выберите папку, в которую VK Play устанавливает игры",
            Multiselect = false
        };

        var current = SettingsService.Current.VkPlayGamesDirectory;
        if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
            dialog.FolderName = current;

        if (dialog.ShowDialog(this) != true) return;

        SettingsService.Current.VkPlayGamesDirectory = dialog.FolderName;
        SettingsService.Save();
        StatusText.Text = "Папка VK Play сохранена: " + dialog.FolderName;
    }

    private void ToggleFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (LibraryList.SelectedItem is not LibraryItemViewModel vm) return;
        var dto = SettingsService.Current.Library.FirstOrDefault(x => x.Id == vm.Id);
        if (dto is null) return;
        dto.IsFavorite = !dto.IsFavorite;
        SettingsService.Save();
        ReloadLibrary();
        StatusText.Text = dto.IsFavorite ? "★ " + dto.Title : "Убрано из избранного: " + dto.Title;
    }

    private void EditItem_Click(object sender, RoutedEventArgs e)
    {
        if (LibraryList.SelectedItem is not LibraryItemViewModel vm)
        {
            StatusText.Text = "Сначала выберите элемент библиотеки";
            return;
        }

        var dto = SettingsService.Current.Library.FirstOrDefault(x => x.Id == vm.Id);
        if (dto is null) return;

        var dialog = new EditLibraryItemWindow(dto) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        var editedFullPath = NormalizeLibraryPath(dialog.EditedPath);
        var duplicate = SettingsService.Current.Library.FirstOrDefault(item =>
            item.Id != dto.Id
            && !string.IsNullOrWhiteSpace(editedFullPath)
            && !string.IsNullOrWhiteSpace(item.Path)
            && string.Equals(NormalizeLibraryPath(item.Path), editedFullPath, StringComparison.OrdinalIgnoreCase));
        if (duplicate is not null)
        {
            MessageBox.Show($"Этот файл уже добавлен как «{duplicate.Title}».", "Aether",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        dto.Title = dialog.EditedTitle;
        dto.Path = dialog.EditedPath;
        dto.IconPath = dialog.EditedIconPath;
        dto.Category = dialog.EditedCategory;
        dto.ItemType = dialog.EditedItemType;
        dto.LaunchArguments = dialog.EditedLaunchArguments;
        if (dialog.PathWasCustomized) dto.IsPathCustomized = true;
        dto.LaunchViaUri = dialog.UseLauncher;
        dto.IsLaunchCustomized = dto.IsLaunchCustomized || dialog.LaunchModeWasCustomized;
        SettingsService.Save();
        ReloadLibrary();
        StatusText.Text = "Обновлено: " + dto.Title;
    }

    private void ToggleHidden_Click(object sender, RoutedEventArgs e)
    {
        if (LibraryList.SelectedItem is not LibraryItemViewModel vm)
        {
            StatusText.Text = "Сначала выберите элемент библиотеки";
            return;
        }

        var dto = SettingsService.Current.Library.FirstOrDefault(x => x.Id == vm.Id);
        if (dto is null) return;
        dto.IsHidden = !dto.IsHidden;
        SettingsService.Save();
        ReloadLibrary();
        StatusText.Text = dto.IsHidden ? "Скрыто: " + dto.Title : "Восстановлено: " + dto.Title;
    }

    private void ToggleShowHidden_Click(object sender, RoutedEventArgs e)
    {
        _showHiddenItems = !_showHiddenItems;
        ShowHiddenButton.Content = _showHiddenItems ? "Скрыть скрытые" : "Показать скрытые";
        ApplyFilter();
        StatusText.Text = _showHiddenItems ? "Отображаются скрытые элементы" : "Скрытые элементы не отображаются";
    }

    private void RemoveItem_Click(object sender, RoutedEventArgs e)
    {
        if (LibraryList.SelectedItem is not LibraryItemViewModel vm) return;
        var dto = SettingsService.Current.Library.FirstOrDefault(x => x.Id == vm.Id);
        if (dto is null) return;
        if (MessageBox.Show($"Удалить «{dto.Title}» из библиотеки?", "Aether",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        SettingsService.Current.Library.Remove(dto);
        SettingsService.Save();
        ReloadLibrary();
        StatusText.Text = "Удалено: " + dto.Title;
    }

    private void LaunchSteam_Click(object sender, RoutedEventArgs e)
    {
        AppLauncher.TryLaunchSteam(out var msg);
        StatusText.Text = msg;
    }

    private void LaunchVkPlay_Click(object sender, RoutedEventArgs e)
    {
        AppLauncher.TryLaunchVkPlay(out var msg);
        StatusText.Text = msg;
    }

    private void LaunchDiscord_Click(object sender, RoutedEventArgs e)
    {
        AppLauncher.TryLaunchDiscord(out var msg);
        StatusText.Text = msg;
    }

    private void LaunchBrowser_Click(object sender, RoutedEventArgs e)
    {
        AppLauncher.TryLaunchCentBrowser(null, out var msg);
        StatusText.Text = msg;
    }

    private void OpenVideoMiniPlayer_Click(object sender, RoutedEventArgs e)
    {
        if (_safeMode)
        {
            StatusText.Text = "Видеоплеер отключён в безопасном режиме";
            return;
        }

        try
        {
            if (_videoPlayerWindow is null)
            {
                _videoPlayerWindow = new VideoMiniPlayerWindow { Owner = this };
                _videoPlayerWindow.Closed += (_, _) => _videoPlayerWindow = null;
            }

            if (!_videoPlayerWindow.IsVisible) _videoPlayerWindow.Show();
            if (_videoPlayerWindow.WindowState == WindowState.Minimized)
                _videoPlayerWindow.WindowState = WindowState.Normal;
            // Opening the child media deck never minimizes, hides, or toggles the main shell.
            _videoPlayerWindow.Activate();
            StatusText.Text = "Видеоплеер открыт внутри Aether";
        }
        catch (Exception ex)
        {
            LogService.Error("Could not open the embedded video mini-player", ex);
            StatusText.Text = "Не удалось открыть видеоплеер. Подробности в журнале.";
        }
    }

    private void LaunchMusic_Click(object sender, RoutedEventArgs e)
    {
        if (_safeMode)
        {
            StatusText.Text = "Музыкальная интеграция отключена в безопасном режиме";
            return;
        }

        // The mini shell owns its GSMTC controller. Do not start a second, external
        // YandexMusicController.exe instance from this legacy command handler.
        if (FindName("MusicPlayerWidget") is FrameworkElement widget)
        {
            widget.Visibility = Visibility.Visible;
            widget.BringIntoView();
            StatusText.Text = "Управляйте текущим медиасеансом в мини-плеере справа";
        }
    }

    private void ShowGameHistory_Click(object sender, RoutedEventArgs e)
    {
        var window = new GameHistoryWindow { Owner = this };
        window.ShowDialog();
    }

    private void ShowStatistics_Click(object sender, RoutedEventArgs e)
    {
        var window = new GameStatisticsWindow { Owner = this };
        window.ShowDialog();
    }

    private void QuickLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string url)
        {
            AppLauncher.TryLaunchCentBrowser(url, out var msg);
            StatusText.Text = msg;
        }
    }

    private void LibraryList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => LaunchSelected();

    private void LibraryItemLaunchButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.DataContext is LibraryItemViewModel item)
        {
            var now = DateTime.UtcNow;
            if (ReferenceEquals(_lastRowLaunchClickItem, item)
                && now - _lastRowLaunchClickUtc < TimeSpan.FromMilliseconds(700))
            {
                e.Handled = true;
                return;
            }

            _lastRowLaunchClickItem = item;
            _lastRowLaunchClickUtc = now;
            LaunchItem(item);
            e.Handled = true;
        }
    }

    private void LibraryItemLaunchButton_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Do not bubble a button double-click into the ListBox's own launch handler.
        e.Handled = true;
    }

    private void LibraryList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) LaunchSelected();
    }

    private void LaunchSelected()
    {
        if (LibraryList.SelectedItem is not LibraryItemViewModel vm) return;
        LaunchItem(vm);
    }

    private void LaunchItem(LibraryItemViewModel vm, StoreLaunchOptionDto? storeOption = null)
    {
        var isGame = string.Equals(vm.ItemType, "game", StringComparison.OrdinalIgnoreCase);
        var launchRequestedUtc = DateTime.UtcNow;
        var launchPath = storeOption is null ? vm.Path : storeOption.Path;
        var launchUri = storeOption is null ? vm.LaunchUri : storeOption.LaunchUri;
        var launchViaUri = storeOption is null ? vm.LaunchViaUri : storeOption.LaunchViaUri;
        var launchArguments = storeOption is null ? vm.LaunchArguments : storeOption.LaunchArguments;
        var launchSource = storeOption is null ? vm.Source : storeOption.Source;
        var launchDescription = launchViaUri ? launchUri ?? "" : launchPath;

        try
        {
            if (launchViaUri && !string.IsNullOrWhiteSpace(launchUri))
            {
                if (!IsValidLauncherUri(launchUri))
                {
                    MessageBox.Show("Ссылка запуска лаунчера имеет недопустимый формат.", "Aether",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                launchDescription = launchUri;
                using var handlerProcess = Process.Start(new ProcessStartInfo
                {
                    FileName = launchUri,
                    UseShellExecute = true
                });
            }
            else
            {
                if (string.IsNullOrWhiteSpace(launchPath))
                {
                    MessageBox.Show("Путь запуска не задан.", "Aether", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (Path.GetExtension(launchPath).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    if (!ProcessLaunchService.TryStartGuardedExecutable(
                            launchPath, launchArguments, out var guardedProcess, out var launchFailure,
                            useShellExecute: true))
                    {
                        MessageBox.Show("Безопасный запуск отклонён:\n" + launchFailure,
                            "Aether", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    using var gameProcess = guardedProcess;
                }
                else
                {
                    // Preserve shell associations for shortcuts and non-EXE targets. The
                    // guarded executable pipeline above is intentionally used for every
                    // direct EXE, irrespective of the store that supplied the path.
                    if (!File.Exists(launchPath))
                    {
                        MessageBox.Show("Файл не найден:\n" + launchPath,
                            "Aether", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    using var gameProcess = Process.Start(new ProcessStartInfo
                    {
                        FileName = launchPath,
                        WorkingDirectory = Path.GetDirectoryName(launchPath) ?? AppContext.BaseDirectory,
                        Arguments = launchArguments ?? "",
                        UseShellExecute = true
                    });
                }
            }

            if (isGame && !_safeMode)
                _gameSessionTracker.Track(vm.Id, vm.Title, launchSource, launchPath, launchRequestedUtc);

            LogService.Info($"Launching: {vm.Title} [{launchSource}] → {launchDescription}");
            var dto = SettingsService.Current.Library.FirstOrDefault(x => x.Id == vm.Id);
            if (dto is not null)
            {
                dto.LastLaunchedUtc = DateTime.UtcNow;
                SettingsService.Save();
            }

            StatusText.Text = ThemeService.CurrentStrings.LaunchVerb + " · " + vm.Title + (storeOption is null ? "" : " · " + storeOption.DisplayName);
            PlayLaunchPulse();
            // Deliberately keep the Aether shell open. The launched game receives focus,
            // while Aether remains available through Alt+Tab and is never minimized here.
        }
        catch (Exception ex)
        {
            LogService.Error("Launch failed", ex);
            MessageBox.Show("Не удалось запустить:\n" + ex.Message, "Aether", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static bool IsValidLauncherUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return false;

        if (string.Equals(uri.Scheme, "steam", StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(uri.Host, "rungameid", StringComparison.OrdinalIgnoreCase)
                && uint.TryParse(uri.AbsolutePath.Trim('/'), out _);
        }

        if (string.Equals(uri.Scheme, "com.epicgames.launcher", StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(uri.Host, "apps", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(uri.AbsolutePath.Trim('/'))
                && uri.Query.Contains("action=launch", StringComparison.OrdinalIgnoreCase);
        }

        if (string.Equals(uri.Scheme, "battlenet", StringComparison.OrdinalIgnoreCase))
            return Regex.IsMatch(uri.Host, @"^[A-Za-z0-9_-]{1,48}$", RegexOptions.CultureInvariant)
                && string.IsNullOrWhiteSpace(uri.AbsolutePath.Trim('/'));

        if (string.Equals(uri.Scheme, "uplay", StringComparison.OrdinalIgnoreCase))
            return string.Equals(uri.Host, "launch", StringComparison.OrdinalIgnoreCase)
                && Regex.IsMatch(uri.AbsolutePath.Trim('/'), @"^\d{1,12}/[01]$", RegexOptions.CultureInvariant);

        if (string.Equals(uri.Scheme, "origin2", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(uri.Host, "game", StringComparison.OrdinalIgnoreCase)
                || !uri.AbsolutePath.Trim('/').Equals("launch", StringComparison.OrdinalIgnoreCase))
                return false;
            var offerIds = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Split('=', 2))
                .Where(parts => parts.Length == 2
                    && Uri.UnescapeDataString(parts[0]).Equals("offerIds", StringComparison.OrdinalIgnoreCase))
                .Select(parts => Uri.UnescapeDataString(parts[1]))
                .FirstOrDefault();
            return !string.IsNullOrWhiteSpace(offerIds)
                && Regex.IsMatch(offerIds, @"^[A-Za-z0-9._,-]{2,512}$", RegexOptions.CultureInvariant);
        }

        return false;
    }
}
