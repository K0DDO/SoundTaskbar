using System;
using SoundTaskbar.Abstractions;
using SoundTaskbar.Services;

namespace SoundTaskbar.Composition;

/// <summary>
/// Manual composition root: constructs gateways once and owns their lifetime.
/// Window-bound host/appearance are created by <see cref="MainWindow"/> after Loaded.
/// </summary>
public sealed class AppComposition : IDisposable
{
	private bool _disposed;

	public AppComposition()
	{
		MediaSessions = new MediaSessionService();
		AppVolume = new AppVolumeService();
		Lyrics = new LyricsService();
		DiscordVoice = new DiscordRpcService();
	}

	public static AppComposition? Current { get; private set; }

	public IMediaSessionGateway MediaSessions { get; }

	public IAppVolumeGateway AppVolume { get; }

	public ILyricsGateway Lyrics { get; }

	public IDiscordVoiceGateway DiscordVoice { get; }

	public static AppComposition Bootstrap()
	{
		if (Current is not null)
		{
			return Current;
		}

		Current = new AppComposition();
		return Current;
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}

		_disposed = true;
		DiscordVoice.Dispose();
		Lyrics.Dispose();
		AppVolume.Dispose();
		MediaSessions.Dispose();
		if (ReferenceEquals(Current, this))
		{
			Current = null;
		}
	}
}
