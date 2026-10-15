using System;

namespace SoundTaskbar.ViewModels;

public sealed class PrimarySwapEventArgs(string fromKey, string toKey) : EventArgs
{
	public string FromKey { get; } = fromKey;

	public string ToKey { get; } = toKey;
}
