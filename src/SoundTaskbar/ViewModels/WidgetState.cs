namespace SoundTaskbar.ViewModels;

public enum WidgetMode
{
	Hidden,
	Single,
	PausedPaused,
	PausedPlay,
	PlayPlay,
	LyricsPlay,
}

public enum ChipSlot
{
	Left,
	Right,
}

public enum ChipPlayback
{
	Paused,
	Playing,
}

public enum ChipContentKind
{
	Media,
	Lyrics,
	VideoNotice,
}

public readonly record struct ChipState(
	string SessionKey,
	ChipSlot Slot,
	ChipPlayback Playback,
	ChipContentKind ContentKind = ChipContentKind.Media)
{
	public bool IsPlaying => Playback == ChipPlayback.Playing;
}

public sealed record WidgetState(WidgetMode Mode, ChipState? Left, ChipState? Right)
{
	public static WidgetState Hidden { get; } = new(WidgetMode.Hidden, null, null);

	public int VisibleChipCount => (Left.HasValue ? 1 : 0) + (Right.HasValue ? 1 : 0);

	public bool HasPair => Left.HasValue && Right.HasValue;

	public bool Contains(string sessionKey) =>
		(Left?.SessionKey == sessionKey) || (Right?.SessionKey == sessionKey);
}
