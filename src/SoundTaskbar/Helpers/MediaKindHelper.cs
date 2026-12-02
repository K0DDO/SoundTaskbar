using Windows.Media;

namespace SoundTaskbar.Helpers;

internal static class MediaKindHelper
{
	public static bool IsVideo(
		MediaPlaybackType? playbackType,
		string? appId,
		bool canSkipPrevious,
		bool canSkipNext,
		bool canSeek,
		string? title = null,
		string? artist = null)
	{
		// Dedicated music apps / music web sessions win over browser heuristics.
		if (IsKnownMusicAppId(appId) || LooksLikeMusicWebSession(appId, title, artist))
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

		if (IsBrowserAppId(appId))
		{
			// Spotify / Яндекс Музыка / etc. in Chrome usually report Music.
			// YouTube often does too — prefer skip controls: music sites expose
			// prev/next; plain video pages are more often seek-only.
			if (playbackType == MediaPlaybackType.Music)
			{
				return false;
			}
			if (canSkipPrevious || canSkipNext)
			{
				return false;
			}
			return canSeek;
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
			"open.spotify",
			"youtubemusic",
			"music.youtube",
			"yandexmusic",
			"yandex.music",
			"music.yandex",
			"yandexmusic.desktop",
			"applemusic",
			"music.apple",
			"itunes",
			"amazonmusic",
			"music.amazon",
			"deezer",
			"tidal",
			"soundcloud",
			"bandcamp",
			"foobar",
			"aimp",
			"vk_music",
			"musicbee",
			"elisa",
			"groove");

	/// <summary>
	/// Browser SMTC AppId is usually chrome.exe — detect music sites via AUMID/PWA
	/// crumbs or title/artist hints when present.
	/// </summary>
	public static bool LooksLikeMusicWebSession(string? appId, string? title, string? artist)
	{
		string blob = $"{appId}\n{title}\n{artist}".ToLowerInvariant();
		return ContainsAny(
			blob,
			"open.spotify.com",
			"spotify.com",
			"music.yandex",
			"yandex.ru/music",
			"yandex.music",
			"music.youtube.com",
			"youtubemusic",
			"music.apple.com",
			"music.amazon",
			"deezer.com",
			"tidal.com",
			"soundcloud.com",
			"bandcamp.com",
			"vk.com/music",
			"music.vk");
	}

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

	/// <summary>
	/// Firefox SMTC often reports the installer AppUserModelID <c>308046B0AF4A39CB</c>
	/// instead of <c>firefox.exe</c> — treat that hash (and mozilla.* ids) as Firefox.
	/// </summary>
	public static bool IsFirefoxAppId(string? appId)
	{
		string id = (appId ?? string.Empty).Trim().ToLowerInvariant();
		if (id.Length == 0)
		{
			return false;
		}
		return ContainsAny(id, "firefox", "mozilla", "308046b0af4a39cb", "org.mozilla");
	}

	/// <summary>Extra WASAPI/process needles when SMTC AppId is not the exe name.</summary>
	public static void AddProcessMatchAliases(string? appId, System.Collections.Generic.ISet<string> tokens)
	{
		if (tokens == null || string.IsNullOrWhiteSpace(appId))
		{
			return;
		}
		if (IsFirefoxAppId(appId))
		{
			tokens.Add("firefox");
		}
		string id = appId.Trim().ToLowerInvariant();
		// SMTC sometimes reports "Chrome" / "MSEdge" without .exe
		if (id is "chrome" or "google chrome")
		{
			tokens.Add("chrome");
		}
		if (ContainsAny(id, "msedge", "microsoftedge") || id is "edge" or "msedge")
		{
			tokens.Add("msedge");
		}
	}

	public static bool IsStreamingAppId(string? appId) =>
		ContainsAny(
			(appId ?? string.Empty).ToLowerInvariant(),
			"twitch",
			"kick",
			"trovo",
			"goodgame",
			"vkplay",
			"wasd",
			"caffeine",
			"streamlabs",
			"obs64",
			"obs32",
			"restream");

	/// <summary>Browser or dedicated stream client — candidates for live timeline UI.</summary>
	public static bool IsLiveCapableSource(string? appId) =>
		IsBrowserAppId(appId) || IsStreamingAppId(appId);

	public static bool LooksLikeLiveBroadcast(string? appId, string? title, string? artist)
	{
		if (!IsLiveCapableSource(appId) || LooksLikeMusicWebSession(appId, title, artist))
		{
			return false;
		}
		string blob = $"{title}\n{artist}\n{appId}".ToLowerInvariant();
		return ContainsAny(
			blob,
			"● live",
			"🔴",
			"(live)",
			"[live]",
			" live ",
			"- live",
			"| live",
			"live:",
			"live -",
			"livestream",
			"live stream",
			"watching live",
			"трансляция",
			"стрим",
			"в эфире",
			"premiere",
			"премьера");
	}

	public static bool IsTransientMediaAppId(string? appId) =>
		IsBrowserAppId(appId) || IsKnownVideoAppId(appId) || IsStreamingAppId(appId);

	public static bool IsTelegramAppId(string? appId) =>
		ContainsAny((appId ?? string.Empty).ToLowerInvariant(), "telegram");

	/// <summary>
	/// Apps that only push SMTC Position on track change / seek / pause (not every tick).
	/// Consumers must extrapolate from LastUpdatedTime while Playing.
	/// </summary>
	public static bool UsesSparseSmtcTimeline(string? appId) =>
		IsTelegramAppId(appId);

	private static bool IsBrowser(string id) =>
		ContainsAny(id, "chrome", "msedge", "microsoftedge", "firefox", "mozilla", "308046b0af4a39cb", "org.mozilla", "opera", "brave", "vivaldi")
		|| id is "chrome" or "edge" or "msedge";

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
