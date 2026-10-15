using System;

namespace SoundTaskbar.ViewModels;

public sealed class TrackSkipEventArgs(int direction, string? sessionKey = null) : EventArgs
{
	public int Direction { get; } = direction;

	public string? SessionKey { get; } = sessionKey;

	public bool IsPrimary => string.IsNullOrEmpty(SessionKey);
}
