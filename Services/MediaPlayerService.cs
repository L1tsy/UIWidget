using Windows.Media.Control;

namespace OneUIWidget.Services;

public sealed record MediaTrackInfo(string Title, string Artist, bool IsPlaying, bool HasMedia);

public sealed class MediaPlayerService
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;

    public async Task<MediaTrackInfo> GetCurrentTrackAsync()
    {
        try
        {
            _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = _manager?.GetCurrentSession();
            if (session is null)
                return new MediaTrackInfo("Нет активного трека", string.Empty, false, false);

            var props = await session.TryGetMediaPropertiesAsync();
            var playback = session.GetPlaybackInfo();
            bool isPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            string title = string.IsNullOrWhiteSpace(props?.Title) ? "Без названия" : props.Title.Trim();
            string artist = props?.Artist?.Trim() ?? string.Empty;

            return new MediaTrackInfo(title, artist, isPlaying, true);
        }
        catch
        {
            return new MediaTrackInfo("Нет активного трека", string.Empty, false, false);
        }
    }

    public async Task PreviousAsync()
    {
        try
        {
            _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = _manager?.GetCurrentSession();
            if (session is not null) await session.TrySkipPreviousAsync();
        }
        catch { }
    }

    public async Task PlayPauseAsync()
    {
        try
        {
            _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = _manager?.GetCurrentSession();
            if (session is not null) await session.TryTogglePlayPauseAsync();
        }
        catch { }
    }

    public async Task NextAsync()
    {
        try
        {
            _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = _manager?.GetCurrentSession();
            if (session is not null) await session.TrySkipNextAsync();
        }
        catch { }
    }
}
