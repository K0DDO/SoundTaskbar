using System;

namespace SoundTaskbar.ViewModels;

public sealed class PlayPlayDemoteEventArgs(string fromPrimaryKey, string toPrimaryKey, string? fromExpandedKey) : EventArgs
{
	public string FromPrimaryKey { get; } = fromPrimaryKey;

	public string ToPrimaryKey { get; } = toPrimaryKey;

	public string? FromExpandedKey { get; } = fromExpandedKey;

	public bool PrimaryChanged => !string.Equals(FromPrimaryKey, ToPrimaryKey, StringComparison.Ordinal);
}
