using System.Collections.Generic;

namespace SoundTaskbar.Services;

public sealed class LyricsResult
{
	public required IReadOnlyList<LyricLine> Lines { get; init; }

	public bool Instrumental { get; init; }

	public bool Found { get; init; }
}
