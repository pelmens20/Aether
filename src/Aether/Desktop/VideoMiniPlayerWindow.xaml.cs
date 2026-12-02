using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Aether.Services;

namespace Aether.Desktop;

public partial class VideoMiniPlayerWindow : Window
{
    private const int MaximumAddressLength = 2048;
    private const string DefaultStartPage = "https://www.youtube.com/";
    private readonly ObservableCollection<VideoQueueEntry> _queue = new();
    private readonly ObservableCollection<VideoHistoryEntry> _recentHistory = new();
    private readonly VideoPlayerSnapshot _savedState;
    private int _currentQueueIndex = -1;
    private bool _browserReady;
    private bool _changingQueueSelection;
    private bool _isInitializing = true;
    private bool _suppressHistorySelection;
    private bool _isFullscreen;
    private WindowStyle _previousWindowStyle;
    private ResizeMode _previousResizeMode;
    private WindowState _previousWindowState;
    private Rect _previousBounds;

    public ObservableCollection<VideoQueueEntry> Queue => _queue;
    public ObservableCollection<VideoHistoryEntry> RecentHistory => _recentHistory;

    public VideoMiniPlayerWindow()
    {
        _savedState = VideoPlayerStateService.Load();
        InitializeComponent();
        DataContext = this;
        foreach (var item in _savedState.Queue)
            _queue.Add(new VideoQueueEntry(item.Title, item.Url));
        foreach (var item in _savedState.History)
            _recentHistory.Add(new VideoHistoryEntry(item.Title, item.Url, item.VisitedUtc));
        _currentQueueIndex = _savedState.CurrentQueueIndex;
        if (_currentQueueIndex >= _queue.Count) _currentQueueIndex = -1;

        AddressBox.Text = string.IsNullOrWhiteSpace(_savedState.LastUrl) ? DefaultStartPage : _savedState.LastUrl;
        VolumeSlider.Value = _savedState.Volume * 100.0;
        VideoBrightnessSlider.Value = _savedState.Brightness * 100.0;
        _isInitializing = false;
        Loaded += InitializeBrowserAsync;
        Closed += (_, _) =>
        {
            SaveState();
            try { Browser.Dispose(); } catch { /* WebView2 may not have completed initialization. */ }
        };
    }

    private async void InitializeBrowserAsync(object sender, RoutedEventArgs e)
    {
        try
        {
            StatusText.Text = "Подготовка защищённого WebView2…";
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
                throw new InvalidOperationException("Windows не вернула путь LocalAppData для профиля видеоплеера.");

            var userDataFolder = Path.Combine(localAppData, "Aether", "WebView2");
            Directory.CreateDirectory(userDataFolder);
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder);
            await Browser.EnsureCoreWebView2Async(environment);

            var core = Browser.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsZoomControlEnabled = true;
            core.Settings.IsBuiltInErrorPageEnabled = true;
            core.NavigationStarting += Browser_NavigationStarting;
            core.NavigationCompleted += Browser_NavigationCompleted;
            core.DocumentTitleChanged += Browser_DocumentTitleChanged;
            core.NewWindowRequested += Browser_NewWindowRequested;
            core.LaunchingExternalUriScheme += Browser_LaunchingExternalUriScheme;
            core.PermissionRequested += Browser_PermissionRequested;
            core.DownloadStarting += Browser_DownloadStarting;
            _browserReady = true;
            StatusText.Text = "WebView2 готов · восстановление последней страницы";

            var restoreUrl = string.IsNullOrWhiteSpace(_savedState.LastUrl) ? DefaultStartPage : _savedState.LastUrl;
            if (TryCreateWebUri(restoreUrl, out var restoreUri, out _) && restoreUri is not null)
                NavigateTo(restoreUri, updateHistory: false);
            SelectQueueIndex(_currentQueueIndex);
        }
        catch (Exception ex)
        {
            _browserReady = false;
            StatusText.Text = "WebView2 не запустился. Установите Microsoft Edge WebView2 Runtime и перезапустите Aether.";
            LogService.Error("Aether WebView2 mini-player initialization failed", ex);
        }
    }

    private void Navigate_Click(object sender, RoutedEventArgs e) => NavigateFromAddressBox();

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        NavigateFromAddressBox();
    }

    private void NavigateFromAddressBox()
    {
        if (!TryCreateAddressTarget(AddressBox.Text, out var uri, out var error))
        {
            StatusText.Text = error;
            return;
        }

        _currentQueueIndex = -1;
        QueueListBox.SelectedIndex = -1;
        NavigateTo(uri!);
    }

    private void NavigateTo(Uri uri, bool updateHistory = true)
    {
        if (!_browserReady)
        {
            StatusText.Text = "Встроенный браузер ещё готовится. Повторите переход через несколько секунд.";
            return;
        }

        if (!IsAllowedWebUri(uri))
        {
            StatusText.Text = "Разрешены только HTTP- и HTTPS-адреса.";
            return;
        }

        AddressBox.Text = uri.AbsoluteUri;
        _savedState.LastUrl = uri.AbsoluteUri;
        if (updateHistory) _savedState.LastTitle = uri.Host;
        SaveState();
        Browser.CoreWebView2.Navigate(uri.AbsoluteUri);
        StatusText.Text = "Загрузка: " + uri.Host;
    }

    private static bool TryCreateAddressTarget(string? value, out Uri? uri, out string error)
    {
        var candidate = value?.Trim() ?? string.Empty;
        if (candidate.Length == 0 || candidate.Length > MaximumAddressLength)
        {
            uri = null;
            error = "Введите адрес или поисковый запрос (до 2048 символов).";
            return false;
        }

        // A plain phrase becomes a YouTube video search. A dotted host or explicit scheme
        // remains a direct navigation target; all resulting URLs pass the HTTP/HTTPS gate.
        if (!candidate.Contains("://", StringComparison.Ordinal)
            && (candidate.Any(char.IsWhiteSpace) || !candidate.Contains('.', StringComparison.Ordinal)))
        {
            var searchUrl = "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(candidate);
            return TryCreateWebUri(searchUrl, out uri, out error);
        }

        return TryCreateWebUri(candidate, out uri, out error);
    }

    private static bool TryCreateWebUri(string? value, out Uri? uri, out string error)
    {
        uri = null;
        error = "Введите корректный HTTP- или HTTPS-адрес.";
        var candidate = value?.Trim();
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Length > MaximumAddressLength)
        {
            error = "Адрес пустой или превышает 2048 символов.";
            return false;
        }

        if (!candidate.Contains("://", StringComparison.Ordinal))
            candidate = "https://" + candidate;

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var parsed) || !IsAllowedWebUri(parsed))
        {
            error = "Разрешены только корректные адреса HTTP и HTTPS.";
            return false;
        }

        uri = parsed;
        error = string.Empty;
        return true;
    }

    private static bool IsAllowedWebUri(Uri uri)
        => uri.IsAbsoluteUri
            && !string.IsNullOrWhiteSpace(uri.Host)
            && string.IsNullOrEmpty(uri.UserInfo)
            && (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                || uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));

    private void Browser_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || !IsAllowedWebUri(uri))
        {
            e.Cancel = true;
            StatusText.Text = "Переход заблокирован: разрешены только HTTP и HTTPS.";
            return;
        }

        AddressBox.Text = uri.AbsoluteUri;
        _savedState.LastUrl = uri.AbsoluteUri;
        SaveState();
        StatusText.Text = "Загрузка: " + uri.Host;
    }

    private async void Browser_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess)
        {
            StatusText.Text = "Не удалось загрузить страницу: " + e.WebErrorStatus;
            SaveState();
            return;
        }

        var url = Browser.CoreWebView2.Source;
        if (TryCreateWebUri(url, out var uri, out _) && uri is not null)
        {
            var title = string.IsNullOrWhiteSpace(Browser.CoreWebView2.DocumentTitle)
                ? uri.Host
                : Browser.CoreWebView2.DocumentTitle.Trim();
            RecordHistory(title, uri.AbsoluteUri);
            _savedState.LastUrl = uri.AbsoluteUri;
            _savedState.LastTitle = title;
            SaveState();
        }
        StatusText.Text = "Страница загружена · история и последняя страница сохранены";
        await ApplyVideoVisualSettingsAsync();
    }

    private void RecordHistory(string title, string url)
    {
        var existing = RecentHistory.FirstOrDefault(item => string.Equals(item.Url, url, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) RecentHistory.Remove(existing);
        RecentHistory.Insert(0, new VideoHistoryEntry(CleanTitle(title), url, DateTime.UtcNow));
        while (RecentHistory.Count > 40) RecentHistory.RemoveAt(RecentHistory.Count - 1);
    }

    private static string CleanTitle(string? title)
    {
        var clean = string.IsNullOrWhiteSpace(title) ? "Без названия" : title.Trim();
        return clean.Length > 160 ? clean[..160] : clean;
    }

    private void Browser_DocumentTitleChanged(object? sender, object e)
    {
        if (!_browserReady) return;
        var title = Browser.CoreWebView2.DocumentTitle;
        var url = Browser.CoreWebView2.Source;
        if (string.IsNullOrWhiteSpace(title) || !TryCreateWebUri(url, out var uri, out _) || uri is null) return;
        var cleanTitle = CleanTitle(title);
        if (_currentQueueIndex >= 0 && _currentQueueIndex < _queue.Count)
        {
            var old = _queue[_currentQueueIndex];
            _queue[_currentQueueIndex] = old with { Title = cleanTitle };
        }
        var historyIndex = RecentHistory.ToList().FindIndex(item => string.Equals(item.Url, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase));
        if (historyIndex >= 0)
        {
            var old = RecentHistory[historyIndex];
            RecentHistory[historyIndex] = old with { Title = cleanTitle };
        }
        _savedState.LastTitle = cleanTitle;
        SaveState();
    }

    private void Browser_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (TryCreateWebUri(e.Uri, out var uri, out _) && uri is not null)
            NavigateTo(uri);
    }

    private static void Browser_LaunchingExternalUriScheme(object? sender, CoreWebView2LaunchingExternalUriSchemeEventArgs e)
        => e.Cancel = true;

    private static void Browser_PermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
        => e.State = CoreWebView2PermissionState.Deny;

    private static void Browser_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
        => e.Cancel = true;

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_browserReady && Browser.CoreWebView2.CanGoBack) Browser.CoreWebView2.GoBack();
    }

    private void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (_browserReady && Browser.CoreWebView2.CanGoForward) Browser.CoreWebView2.GoForward();
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (_browserReady) Browser.CoreWebView2.Reload();
    }

    private void History_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressHistorySelection || HistoryComboBox.SelectedItem is not VideoHistoryEntry item) return;
        _suppressHistorySelection = true;
        try { HistoryComboBox.SelectedIndex = -1; }
        finally { _suppressHistorySelection = false; }
        if (TryCreateWebUri(item.Url, out var uri, out _) && uri is not null)
            NavigateTo(uri);
    }

    private void AddCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (!_browserReady || !Uri.TryCreate(Browser.CoreWebView2.Source, UriKind.Absolute, out var uri) || !IsAllowedWebUri(uri))
        {
            StatusText.Text = "Сначала откройте HTTP- или HTTPS-страницу.";
            return;
        }

        var existing = _queue.ToList().FindIndex(item => string.Equals(item.Url, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            _currentQueueIndex = existing;
            SelectQueueIndex(existing);
            StatusText.Text = "Страница уже находится в очереди.";
            SaveState();
            return;
        }

        var title = string.IsNullOrWhiteSpace(Browser.CoreWebView2.DocumentTitle) ? uri.Host : Browser.CoreWebView2.DocumentTitle.Trim();
        _queue.Add(new VideoQueueEntry(CleanTitle(title), uri.AbsoluteUri));
        _currentQueueIndex = _queue.Count - 1;
        SelectQueueIndex(_currentQueueIndex);
        StatusText.Text = "Добавлено в очередь: " + title;
        SaveState();
    }

    private void RemoveQueueItem_Click(object sender, RoutedEventArgs e)
    {
        var selected = QueueListBox.SelectedIndex;
        if (selected < 0 || selected >= _queue.Count) return;
        _queue.RemoveAt(selected);
        if (selected == _currentQueueIndex) _currentQueueIndex = -1;
        else if (selected < _currentQueueIndex) _currentQueueIndex--;
        if (_currentQueueIndex >= _queue.Count) _currentQueueIndex = _queue.Count - 1;
        StatusText.Text = "Элемент удалён из очереди.";
        SaveState();
    }

    private void Queue_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_changingQueueSelection) return;
        // Selection alone does not navigate. Double-click or Previous/Next is explicit.
    }

    private void Queue_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (QueueListBox.SelectedIndex >= 0)
            PlayQueueIndex(QueueListBox.SelectedIndex);
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => MoveQueue(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => MoveQueue(1);

    private void MoveQueue(int delta)
    {
        if (_queue.Count == 0)
        {
            StatusText.Text = "Очередь пока пуста.";
            return;
        }

        var next = _currentQueueIndex < 0 ? (delta > 0 ? 0 : _queue.Count - 1) : _currentQueueIndex + delta;
        next = (next % _queue.Count + _queue.Count) % _queue.Count;
        PlayQueueIndex(next);
    }

    private void PlayQueueIndex(int index)
    {
        if (index < 0 || index >= _queue.Count) return;
        if (!TryCreateWebUri(_queue[index].Url, out var uri, out var error) || uri is null)
        {
            StatusText.Text = error;
            return;
        }
        _currentQueueIndex = index;
        SelectQueueIndex(index);
        SaveState();
        NavigateTo(uri);
    }

    private void SelectQueueIndex(int index)
    {
        if (index < 0 || index >= _queue.Count) return;
        _changingQueueSelection = true;
        try { QueueListBox.SelectedIndex = index; }
        finally { _changingQueueSelection = false; }
    }

    private async void PlayPause_Click(object sender, RoutedEventArgs e)
        => await ExecuteVideoScriptAsync("(()=>{const v=document.querySelector('video');if(!v)return false;if(v.paused){v.play().catch(()=>{});return true;}v.pause();return true;})()", "Не найден доступный HTML5 video на этой странице.");

    private async void SeekBack_Click(object sender, RoutedEventArgs e)
        => await ExecuteVideoScriptAsync("(()=>{const v=document.querySelector('video');if(!v)return false;v.currentTime=Math.max(0,v.currentTime-10);return true;})()", "Перемотка недоступна на этой странице.");

    private async void SeekForward_Click(object sender, RoutedEventArgs e)
        => await ExecuteVideoScriptAsync("(()=>{const v=document.querySelector('video');if(!v)return false;v.currentTime=Math.min(v.duration||Infinity,v.currentTime+10);return true;})()", "Перемотка недоступна на этой странице.");

    private async void Volume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing) return;
        _savedState.Volume = Math.Clamp(e.NewValue / 100d, 0d, 1d);
        if (!_browserReady) return;
        await ApplyVideoVisualSettingsAsync();
    }

    private async void VideoBrightness_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing) return;
        _savedState.Brightness = Math.Clamp(e.NewValue / 100d, 0.5d, 1.5d);
        if (!_browserReady) return;
        await ApplyVideoVisualSettingsAsync();
    }

    private void PlaybackPanel_CommitMouse(object sender, MouseButtonEventArgs e)
        => CommitPlaybackSettings();

    private void PlaybackPanel_CommitKey(object sender, KeyEventArgs e)
        => CommitPlaybackSettings();

    private void CommitPlaybackSettings()
    {
        if (!_isInitializing) SaveState();
    }

    private async Task ApplyVideoVisualSettingsAsync()
    {
        if (!_browserReady) return;
        var volume = _savedState.Volume.ToString("0.00", CultureInfo.InvariantCulture);
        var brightness = _savedState.Brightness.ToString("0.00", CultureInfo.InvariantCulture);
        var script = $"(()=>{{const v=document.querySelector('video');if(!v)return false;v.volume={volume};v.style.filter='brightness({brightness})';return true;}})()";
        try { await Browser.CoreWebView2.ExecuteScriptAsync(script); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Video visual settings failed: " + ex.Message); }
    }

    private async Task ExecuteVideoScriptAsync(string script, string unavailableMessage)
    {
        if (!_browserReady)
        {
            StatusText.Text = "Видеоплеер ещё инициализируется.";
            return;
        }

        try
        {
            var result = await Browser.CoreWebView2.ExecuteScriptAsync(script);
            if (result.Equals("false", StringComparison.OrdinalIgnoreCase))
                StatusText.Text = unavailableMessage;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Команда видео недоступна: " + ex.Message;
        }
    }

    private void SaveState()
    {
        _savedState.Queue = _queue.Select(item => new SavedVideoPage(item.Title, item.Url, DateTime.UtcNow)).ToList();
        _savedState.History = _recentHistory.Select(item => new SavedVideoPage(item.Title, item.Url, item.VisitedUtc)).ToList();
        _savedState.CurrentQueueIndex = _currentQueueIndex;
        VideoPlayerStateService.Save(_savedState);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || _isFullscreen) return;
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            e.Handled = true;
            return;
        }
        try { DragMove(); } catch (InvalidOperationException) { }
    }

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void ToggleMaximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        if (_isFullscreen) return;
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e)
    {
        if (!_isFullscreen)
        {
            _previousWindowStyle = WindowStyle;
            _previousResizeMode = ResizeMode;
            _previousWindowState = WindowState;
            _previousBounds = new Rect(Left, Top, Width, Height);
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            WindowHeader.Visibility = Visibility.Collapsed;
            NavigationBar.Visibility = Visibility.Collapsed;
            QueuePanel.Visibility = Visibility.Collapsed;
            PlaybackPanel.Visibility = Visibility.Collapsed;
            StatusPanel.Visibility = Visibility.Collapsed;
            BrowserGrid.Margin = new Thickness(0);
            BrowserFrame.CornerRadius = new CornerRadius(0);
            BrowserFrame.BorderThickness = new Thickness(0);
            QueueColumn.Width = new GridLength(0);
            _isFullscreen = true;
            FullscreenButton.Content = "↙ WINDOWED";
            StatusText.Text = "Полноэкранный режим · нажмите Esc для возврата";
        }
        else
        {
            ExitFullscreen();
        }
    }

    private void ExitFullscreen()
    {
        if (!_isFullscreen) return;
        WindowState = WindowState.Normal;
        WindowHeader.Visibility = Visibility.Visible;
        NavigationBar.Visibility = Visibility.Visible;
        QueuePanel.Visibility = Visibility.Visible;
        PlaybackPanel.Visibility = Visibility.Visible;
        StatusPanel.Visibility = Visibility.Visible;
        BrowserGrid.Margin = new Thickness(12, 12, 12, 0);
        BrowserFrame.CornerRadius = (CornerRadius)FindResource("PanelCornerRadius");
        BrowserFrame.BorderThickness = new Thickness(1);
        QueueColumn.Width = new GridLength(250);
        WindowStyle = _previousWindowStyle;
        ResizeMode = _previousResizeMode;
        if (_previousWindowState == WindowState.Normal)
        {
            Left = _previousBounds.Left;
            Top = _previousBounds.Top;
            Width = Math.Max(MinWidth, _previousBounds.Width);
            Height = Math.Max(MinHeight, _previousBounds.Height);
        }
        WindowState = _previousWindowState;
        _isFullscreen = false;
        FullscreenButton.Content = "⛶ FULLSCREEN";
        StatusText.Text = "Оконный режим восстановлен";
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            Fullscreen_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _isFullscreen)
        {
            ExitFullscreen();
            e.Handled = true;
        }
    }

    public sealed record VideoQueueEntry(string Title, string Url);
    public sealed record VideoHistoryEntry(string Title, string Url, DateTime VisitedUtc)
    {
        public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Url : Title;
    }
}
