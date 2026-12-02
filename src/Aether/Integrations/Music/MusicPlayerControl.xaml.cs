using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Aether.Services;

namespace Aether.Integrations.Music;

public partial class MusicPlayerControl : UserControl, IDisposable
{
    private readonly MediaSessionService _media = new();
    private readonly DispatcherTimer _uiTimer;
    private bool _ready;
    private TrackInfo? _current;

    public MusicPlayerControl()
    {
        InitializeComponent();
        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _uiTimer.Tick += async (_, _) => await RefreshAsync();
        Loaded += OnLoaded;
        Unloaded += (_, _) => Dispose();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_ready) return;
        try
        {
            await _media.InitializeAsync();
            _media.MediaChanged += async (_, _) => await Dispatcher.InvokeAsync(async () => await RefreshAsync());
            _media.StartPolling();
            _uiTimer.Start();
            _ready = true;
            StatusText.Text = _media.Status;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = "Медиа недоступно";
            LogService.Error("MusicPlayerControl init", ex);
        }
    }

    private async Task RefreshAsync()
    {
        try
        {
            var track = await _media.GetCurrentTrackAsync();
            _current = track;
            if (track is null)
            {
                TitleText.Text = "Нет воспроизведения";
                ArtistText.Text = "Откройте Яндекс Музыку";
                StatusText.Text = _media.Status;
                PlayBtn.Content = "▶";
                ProgressFill.Width = 0;
                TimeText.Text = "0:00 / --:--";
                CoverImage.Source = null;
                return;
            }

            TitleText.Text = string.IsNullOrWhiteSpace(track.Title) ? "Без названия" : track.Title;
            ArtistText.Text = string.IsNullOrWhiteSpace(track.Artist) ? "Неизвестный исполнитель" : track.Artist;
            StatusText.Text = track.IsPlaying ? "Играет" : "Пауза";
            PlayBtn.Content = track.IsPlaying ? "⏸" : "▶";

            var dur = track.Duration.TotalSeconds;
            var pos = track.Position.TotalSeconds;
            if (dur > 0)
            {
                var ratio = Math.Clamp(pos / dur, 0, 1);
                // approximate width from parent
                var trackWidth = Math.Max(40, ActualWidth - 200);
                ProgressFill.Width = trackWidth * ratio;
            }
            else ProgressFill.Width = 0;

            TimeText.Text = $"{Fmt(track.Position)} / {Fmt(track.Duration)}";

            if (track.Thumbnail is not null && !ReferenceEquals(CoverImage.Source, track.Thumbnail))
                CoverImage.Source = track.Thumbnail;
        }
        catch (Exception ex)
        {
            LogService.Warn("Music refresh: " + ex.Message);
        }
    }

    private static string Fmt(TimeSpan t)
    {
        if (t.TotalHours >= 1) return t.ToString(@"h\:mm\:ss");
        return t.ToString(@"m\:ss");
    }

    private async void Prev_Click(object sender, RoutedEventArgs e) => await _media.PreviousAsync();
    private async void Next_Click(object sender, RoutedEventArgs e) => await _media.NextAsync();
    private async void Play_Click(object sender, RoutedEventArgs e) => await _media.TogglePlayPauseAsync();

    public void Dispose()
    {
        _uiTimer.Stop();
        _media.Dispose();
    }
}
