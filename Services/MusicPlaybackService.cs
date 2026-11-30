using Windows.Media.Control;

namespace CoTab.Services;

/// <summary>
/// Reads Windows' system media transport sessions and reports whether one of
/// the mainstream music players is currently playing. Polling is deliberately
/// coarse and quiet: no COM hooks, no background threads, and nothing is read
/// while the optional pet-music switch is off.
/// </summary>
public sealed class MusicPlaybackService
{
    private static readonly string[] KnownApps =
    {
        "cloudmusic", "netease", "qqmusic", "kugou", "kuwo", "spotify",
        "applemusic", "foobar2000", "aimp", "musicbee", "tidal", "deezer",
        "music.ui", "mediaplayer"
    };

    private GlobalSystemMediaTransportControlsSessionManager? _manager;

    public async Task<bool> IsMusicPlayingAsync()
    {
        try
        {
            _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            foreach (var session in _manager.GetSessions())
            {
                try
                {
                    var playback = session.GetPlaybackInfo();
                    if (playback.PlaybackStatus !=
                        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        continue;
                    if (IsKnownMusicApp(session.SourceAppUserModelId))
                        return true;
                }
                catch
                {
                    // A misbehaving player must not stop the rest from being checked.
                }
            }
        }
        catch
        {
            // GSMTC can be unavailable while a session is being torn down.
            _manager = null;
        }

        return false;
    }

    public static bool IsKnownMusicApp(string? appUserModelId)
    {
        if (string.IsNullOrWhiteSpace(appUserModelId)) return false;
        foreach (var marker in KnownApps)
        {
            if (appUserModelId.Contains(marker, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
