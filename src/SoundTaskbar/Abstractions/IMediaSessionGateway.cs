using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SoundTaskbar.Services;

namespace SoundTaskbar.Abstractions;

public interface IMediaSessionGateway : IDisposable
{
	event EventHandler? Changed;

	event EventHandler? TimelineChanged;

	string? FocusedKey { get; }

	Task StartAsync();

	IReadOnlyList<MediaSessionSnapshot> CaptureAll();

	Task<IReadOnlyList<MediaSessionSnapshot>> CaptureAllFullAsync();

	MediaSessionSnapshot Capture(string? sessionKey = null);

	Task<MediaSessionSnapshot> CaptureFullAsync(string? sessionKey = null);

	void Focus(string sessionKey);

	bool PollSessions();

	Task<bool> PlayAsync(string? sessionKey = null);

	Task<bool> PauseAsync(string? sessionKey = null);

	Task<bool> SkipNextAsync(string? sessionKey = null);

	Task<bool> SkipPreviousAsync(string? sessionKey = null);

	Task<bool> SeekByAsync(TimeSpan delta, string? sessionKey = null);

	Task<bool> SeekToAsync(TimeSpan position, string? sessionKey = null);

	Task<bool> TogglePlayPauseAsync(string? sessionKey = null);

	Task<bool> PreviousOrSeekBackAsync(string? sessionKey = null);

	Task<bool> NextOrSeekForwardAsync(string? sessionKey = null);
}