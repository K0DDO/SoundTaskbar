using Windows.Media;

namespace SoundTaskbar.Helpers;

internal static class MediaKindHelper
{
    public static bool IsVideo(
        MediaPlaybackType? playbackType,
        string? appId,
        bool canSkipPrevious,
        bool canSkipNext,
        bool canSeek)
    {
        // Dedicated music apps win even when hosted in a browser-like id.
        if (IsKnownMusicAppId(appId))
        {
            return false;
        }

        if (playbackType == MediaPlaybackType.Video)
        {
            return true;
        }

        if (IsKnownVideoAppId(appId))
        {
            return true;
        }

        // Browsers often report Music for YouTube/etc. — still treat as video for lyrics/seek.
        if (IsBrowserAppId(appId))
        {
            return true;
        }

        if (playbackType == MediaPlaybackType.Music)
        {
            return false;
        }

        if (canSeek && !canSkipPrevious && !canSkipNext)
        {
            return true;
        }

        return false;
    }

    public static bool IsKnownMusicAppId(string? appId) =>
        ContainsAny(
            (appId ?? string.Empty).ToLowerInvariant(),
            "spotify",
            "youtubemusic",
            "music.youtube",
            "yandexmusic",
            "yandex.music",
            "yandexmusic.desktop",
            "applemusic",
            "itunes",
            "amazonmusic",
            "deezer",
            "tidal",
            "soundcloud",
            "foobar",
            "aimp",
            "vk_music",
            "musicbee",
            "elisa",
            "groove");

    public static bool IsKnownVideoAppId(string? appId) =>
        ContainsAny(
            (appId ?? string.Empty).ToLowerInvariant(),
            "netflix",
            "moviesandtv",
            "zunevideo",
            "vlc",
            "plex",
            "mpv",
            "potplayer",
            "wmplayer");

    public static bool IsBrowserAppId(string? appId) =>
        IsBrowser((appId ?? string.Empty).ToLowerInvariant());

    public static bool IsTransientMediaAppId(string? appId) =>
        IsBrowserAppId(appId) || IsKnownVideoAppId(appId);

    private static bool IsBrowser(string id) =>
        ContainsAny(id, "chrome", "msedge", "microsoftedge", "firefox", "mozilla", "opera", "brave", "vivaldi");

    private static bool ContainsAny(string value, params string[] needles)
    {
        foreach (var needle in needles)
        {
            if (value.Contains(needle, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
