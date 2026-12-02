using System;

namespace SoundTaskbar.Helpers;

internal static class MediaSourceFormatter
{
	public static string Format(string? appId)
	{
		if (string.IsNullOrWhiteSpace(appId))
		{
			return string.Empty;
		}
		string text = appId.Trim();
		string value = text.ToLowerInvariant();
		if (ContainsAny(value, "spotify"))
		{
			return "Spotify";
		}
		if (ContainsAny(value, "youtubemusic", "music.youtube"))
		{
			return "YouTube Music";
		}
		if (ContainsAny(value, "youtube"))
		{
			return "YouTube";
		}
		if (ContainsAny(value, "yandex", "yandexmusic", "яндекс"))
		{
			return "Яндекс Музыка";
		}
		if (ContainsAny(value, "applemusic", "itunes", "mediaplayer"))
		{
			return "Apple Music";
		}
		if (ContainsAny(value, "amazonmusic", "amazon.music"))
		{
			return "Amazon Music";
		}
		if (ContainsAny(value, "deezer"))
		{
			return "Deezer";
		}
		if (ContainsAny(value, "tidal"))
		{
			return "Tidal";
		}
		if (ContainsAny(value, "soundcloud"))
		{
			return "SoundCloud";
		}
		if (ContainsAny(value, "vkontakte", "vk_music", "vk.com", "vkclient"))
		{
			return "VK";
		}
		if (ContainsAny(value, "netflix"))
		{
			return "Netflix";
		}
		if (ContainsAny(value, "discord"))
		{
			return "Discord";
		}
		if (ContainsAny(value, "telegram"))
		{
			return "Telegram";
		}
		if (ContainsAny(value, "vlc"))
		{
			return "VLC";
		}
		if (ContainsAny(value, "foobar"))
		{
			return "foobar2000";
		}
		if (ContainsAny(value, "aimp"))
		{
			return "AIMP";
		}
		if (ContainsAny(value, "wmplayer", "microsoft.zune", "zunevideo", "moviesandtv"))
		{
			return "Movies & TV";
		}
		if (ContainsAny(value, "chrome"))
		{
			return "Chrome";
		}
		if (ContainsAny(value, "msedge", "microsoftedge"))
		{
			return "Edge";
		}
		if (MediaKindHelper.IsFirefoxAppId(value) || ContainsAny(value, "firefox", "mozilla", "308046b0af4a39cb"))
		{
			return "Firefox";
		}
		if (ContainsAny(value, "opera"))
		{
			return "Opera";
		}
		if (ContainsAny(value, "brave"))
		{
			return "Brave";
		}
		return HumanizeRaw(text);
	}

	private static bool ContainsAny(string value, params string[] needles)
	{
		foreach (string value2 in needles)
		{
			if (value.Contains(value2, StringComparison.Ordinal))
			{
				return true;
			}
		}
		return false;
	}

	private static string HumanizeRaw(string appId)
	{
		string text = appId;
		int num = text.LastIndexOf('!');
		if (num >= 0 && num < text.Length - 1)
		{
			text = text.Substring(num + 1);
		}
		int num2 = text.IndexOf('_');
		if (num2 > 0)
		{
			text = text.Substring(0, num2);
		}
		if (text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
		{
			string text2 = text;
			text = text2.Substring(0, text2.Length - 4);
		}
		int num3 = text.LastIndexOf('.');
		if (num3 >= 0 && num3 < text.Length - 1)
		{
			text = text.Substring(num3 + 1);
		}
		if (text.Length == 0)
		{
			return string.Empty;
		}
		return char.ToUpperInvariant(text[0]) + text.Substring(1);
	}
}
