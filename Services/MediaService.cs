using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiquidDock.Models;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace LiquidDock.Services;

public sealed class MediaService : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private readonly DispatcherTimer _tickTimer;
    private string _lastTrackKey = string.Empty;
    private bool _disposed;

    public MediaSessionState State { get; private set; } = new();
    public event Action<MediaSessionState>? StateUpdated;
    public event Action<MediaSessionState>? TrackChanged;

    public MediaService()
    {
        _tickTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _tickTimer.Tick += OnTick;
        _tickTimer.Start();

        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_disposed) return;
            _manager.CurrentSessionChanged += Manager_CurrentSessionChanged;
            AttachSession(_manager.GetCurrentSession());
        }
        catch
        {
            // Media control unavailable on unsupported config
        }
    }

    private void Manager_CurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        AttachSession(sender.GetCurrentSession());
    }

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (_currentSession != null)
        {
            _currentSession.MediaPropertiesChanged -= Session_MediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged -= Session_PlaybackInfoChanged;
            _currentSession.TimelinePropertiesChanged -= Session_TimelinePropertiesChanged;
        }

        _currentSession = session;
        if (_currentSession != null)
        {
            _currentSession.MediaPropertiesChanged += Session_MediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged += Session_PlaybackInfoChanged;
            _currentSession.TimelinePropertiesChanged += Session_TimelinePropertiesChanged;
        }

        _ = RefreshSessionAsync();
    }

    private void Session_MediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
        => _ = RefreshSessionAsync();

    private void Session_PlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
        => _ = RefreshSessionAsync();

    private void Session_TimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
        => _ = RefreshSessionAsync();

    private async Task RefreshSessionAsync()
    {
        var session = _currentSession;
        if (session == null)
        {
            State = new MediaSessionState();
            _lastTrackKey = string.Empty;
            NotifyOnUi();
            return;
        }

        try
        {
            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            var props = await session.TryGetMediaPropertiesAsync();

            BitmapImage? albumImg = null;
            if (props?.Thumbnail != null)
            {
                albumImg = await LoadThumbnailAsync(props.Thumbnail);
            }

            string title = string.IsNullOrWhiteSpace(props?.Title) ? "Active Media" : props.Title;
            string artist = !string.IsNullOrWhiteSpace(props?.Artist)
                ? props.Artist
                : FormatSourceApp(session.SourceAppUserModelId);

            var nextState = new MediaSessionState
            {
                HasSession = true,
                IsPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                Title = title,
                Artist = artist,
                SourceApp = FormatSourceApp(session.SourceAppUserModelId),
                AlbumArt = albumImg,
                Position = timeline?.Position ?? TimeSpan.Zero,
                Duration = timeline?.EndTime ?? TimeSpan.Zero,
                LastPositionUpdateUtc = DateTime.UtcNow
            };

            bool trackChanged = !string.IsNullOrEmpty(title) &&
                                nextState.IsPlaying &&
                                !string.Equals(_lastTrackKey, nextState.TrackKey, StringComparison.Ordinal);

            if (trackChanged)
            {
                _lastTrackKey = nextState.TrackKey;
            }

            State = nextState;
            NotifyOnUi();

            if (trackChanged)
            {
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => TrackChanged?.Invoke(State));
            }
        }
        catch
        {
            // Ignore transient WinRT COM exceptions during session switches
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!State.HasSession) return;

        if (State.IsPlaying && State.Duration > TimeSpan.Zero)
        {
            var elapsed = DateTime.UtcNow - State.LastPositionUpdateUtc;
            var interpolated = State.Position + elapsed;
            if (interpolated > State.Duration) interpolated = State.Duration;

            var snapshot = new MediaSessionState
            {
                HasSession = State.HasSession,
                IsPlaying = State.IsPlaying,
                Title = State.Title,
                Artist = State.Artist,
                SourceApp = State.SourceApp,
                AlbumArt = State.AlbumArt,
                Position = interpolated,
                Duration = State.Duration,
                LastPositionUpdateUtc = State.LastPositionUpdateUtc
            };
            StateUpdated?.Invoke(snapshot);
        }
    }

    private void NotifyOnUi()
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => StateUpdated?.Invoke(State));
    }

    public async Task TogglePlayPauseAsync()
    {
        if (_currentSession == null) return;
        try { await _currentSession.TryTogglePlayPauseAsync(); } catch { }
    }

    public async Task NextAsync()
    {
        if (_currentSession == null) return;
        try { await _currentSession.TrySkipNextAsync(); } catch { }
    }

    public async Task PreviousAsync()
    {
        if (_currentSession == null) return;
        try { await _currentSession.TrySkipPreviousAsync(); } catch { }
    }

    public async Task SeekAsync(TimeSpan position)
    {
        if (_currentSession == null) return;
        try { await _currentSession.TryChangePlaybackPositionAsync(position.Ticks); } catch { }
    }

    private static async Task<BitmapImage?> LoadThumbnailAsync(IRandomAccessStreamReference thumbRef)
    {
        try
        {
            using IRandomAccessStreamWithContentType stream = await thumbRef.OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.AsStreamForRead().CopyToAsync(ms);
            ms.Position = 0;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.DecodePixelWidth = 180;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static string FormatSourceApp(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return "Media";
        string clean = aumid.Split('!')[0];
        if (clean.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) return "Google Chrome";
        if (clean.Contains("Edge", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge";
        if (clean.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) return "Spotify";
        if (clean.Contains("Firefox", StringComparison.OrdinalIgnoreCase)) return "Firefox";
        if (clean.Contains("vlc", StringComparison.OrdinalIgnoreCase)) return "VLC";
        return Path.GetFileNameWithoutExtension(clean);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tickTimer.Stop();
        if (_manager != null)
        {
            _manager.CurrentSessionChanged -= Manager_CurrentSessionChanged;
        }
        AttachSession(null);
    }
}
