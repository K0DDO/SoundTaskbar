using System;
using System.Windows.Media.Imaging;

namespace SoundTaskbar.Services;

public sealed class MediaSessionSnapshot
{
	public string SessionKey { get; init; } = string.Empty;

	public string Title { get; init; } = string.Empty;

	public string Artist { get; init; } = string.Empty;

	public string AppId { get; init; } = string.Empty;

	public bool IsPlaying { get; init; }

	public bool IsParkable { get; init; }

	public bool CanPlay { get; init; }

	public bool CanPause { get; init; }

	public bool CanSkipNext { get; init; }

	public bool CanSkipPrevious { get; init; }

	public bool CanSeek { get; init; }

	public bool IsVideo { get; init; }

	public TimeSpan Position { get; init; }

	public TimeSpan Duration { get; init; }

	/// <summary>Raw SMTC EndTime — grows on live even when seek-window length is stable.</summary>
	public TimeSpan TimelineEnd { get; init; }

	/// <summary>Raw SMTC MaxSeekTime — live head often advances here.</summary>
	public TimeSpan TimelineMaxSeek { get; init; }

	public BitmapImage? Artwork { get; init; }

	public bool HasSession { get; init; }
}
