namespace SoundTaskbar.Motion;

/// <summary>VM / async side-effects injected into scenarios (no WPF types).</summary>
public sealed class LayoutHooks
{
	public Func<bool, Task>? SetLyricsModeAsync { get; init; }
	public Func<Task>? WaitForLyricsReadyAsync { get; init; }
	public Action? ShowVideoNoLyricsStatus { get; init; }
	public Action? CommitDeferredLyricsDisplay { get; init; }
	public Action? CommitLyricsSourceRestart { get; init; }
	public Action? CommitDemoteLayout { get; init; }
	public Func<Task>? AfterLyricsModeOff { get; init; }

	public bool HasSession { get; init; }
	public bool IsLyricsMode { get; init; }
	public bool IsVideo { get; init; }
	public bool IsPlayPlay { get; init; }
	public bool ShowParkedRail { get; init; }
	public bool FromPlayPlay { get; init; }
	public bool FromParked { get; init; }
	public string? LyricsNextLine { get; init; }

	/// <summary>Fresh VM snapshot after commits (e.g. lyrics off → pause+play).</summary>
	public Func<(bool HasSession, bool ShowParkedRail, bool IsPlayPlay, bool IsLyricsMode, bool IsVideo)>? Live { get; init; }

	public (bool HasSession, bool ShowParkedRail, bool IsPlayPlay, bool IsLyricsMode, bool IsVideo) Now() =>
		Live?.Invoke() ?? (HasSession, ShowParkedRail, IsPlayPlay, IsLyricsMode, IsVideo);
}
