using System;
using System.ComponentModel;
using System.Threading.Tasks;

namespace SoundTaskbar.Abstractions;

/// <summary>Live read-only view of the primary playback that lyrics need (supplied by the host view model).</summary>
public interface ILyricsPlaybackContext
{
	bool HasSession { get; }

	bool IsVideo { get; }

	bool IsPlaying { get; }

	string Title { get; }

	string Artist { get; }

	string AppId { get; }

	TimeSpan Duration { get; }

	/// <summary>Armed primary track-skip still waiting for fresh SMTC metadata.</summary>
	bool IsPrimaryTrackSkipPending { get; }

	TimeSpan EstimatePosition();

	bool IsAppRunning(string appId);
}

/// <summary>
/// Lyrics subsystem: mode/preference, fetch + cache + prefetch, line sync and display strings.
/// Raises <see cref="INotifyPropertyChanged.PropertyChanged"/> with:
/// <c>LyricsMode</c>, <c>LyricsCurrentLine</c>, <c>LyricsNextLine</c>, <c>LyricsStatus</c>,
/// <c>LyricsDisplayCurrent</c>, <c>IsLyricsStatus</c>, <c>IsLyricsInstrumentalBlock</c>.
/// </summary>
public interface ILyricsCoordinator : INotifyPropertyChanged, IDisposable
{
	// ── State ────────────────────────────────────────────────────────────
	/// <summary>Runtime mode (may yield temporarily while the preference stays on).</summary>
	bool LyricsMode { get; }

	/// <summary>User preference persisted on disk.</summary>
	bool LyricsModePreferred { get; }

	bool RestorePending { get; }

	bool ShellLocked { get; set; }

	bool SourceRestartPending { get; }

	string LyricsCurrentLine { get; }

	string LyricsNextLine { get; }

	string LyricsStatus { get; }

	string LyricsDisplayCurrent { get; }

	bool IsLyricsStatus { get; }

	bool IsLyricsInstrumentalBlock { get; }

	bool HasTimedLines { get; }

	bool IsDisplayDeferred { get; }

	/// <summary>True while the on-rail "no text for video" notice is shown in lyrics mode.</summary>
	bool IsVideoNoticeActive { get; }

	// ── Events ───────────────────────────────────────────────────────────
	event EventHandler<LyricsLineChangingEventArgs>? LyricsLineChanging;

	event EventHandler? LyricsTrackRefreshing;

	event EventHandler? LyricsSourceRestarting;

	/// <summary>Preference still on after yield; UI should wipe→enter lyrics (do not snap).</summary>
	event EventHandler? LyricsRestoreRequested;

	// ── Wiring ───────────────────────────────────────────────────────────
	void Attach(ILyricsPlaybackContext context);

	// ── Mode ─────────────────────────────────────────────────────────────
	/// <returns>True when the runtime mode actually changed.</returns>
	bool SetLyricsMode(bool enabled, bool persist = true);

	void CancelRestorePending();

	/// <summary>Cancels a stale restore request and (re)raises <see cref="LyricsRestoreRequested"/> when due.</summary>
	void EvaluateRestore(bool playingMusic);

	void BeginSourceRestart();

	void ClearSourceRestart();

	// ── Track / fetch ────────────────────────────────────────────────────
	/// <summary>Start/refresh lyrics for the current primary track when needed.</summary>
	void EnsureForTrack();

	/// <summary>After a primary was (re)applied: refetch only when the lyrics no longer match it.</summary>
	void OnPrimaryApplied(bool samePrimary);

	/// <summary>New title reported after a skip: warm cache / prefetch before the primary is applied.</summary>
	void OnTrackChanged(string title, string artist, TimeSpan duration, bool isVideo, string appId, int direction);

	/// <summary>Primary skip armed: stash current lyrics, prefetch known neighbour, blank the display.</summary>
	void PrepareForPrimarySkip(int direction);

	void CommitDeferredDisplay();

	Task WaitForReadyAsync();

	// ── Sync ─────────────────────────────────────────────────────────────
	/// <summary>Animated tick update from the UI clock.</summary>
	void SyncToPosition(TimeSpan position);

	/// <summary>Non-animated jump (seek back / restart).</summary>
	void SnapToPosition(TimeSpan position);

	/// <summary>
	/// Progress-bar scrub preview: update lyric lines without morph, keep SyncToPosition frozen.
	/// </summary>
	void PreviewScrubToPosition(TimeSpan position);

	/// <summary>Block SyncToPosition (progress scrub / seek drag) so lyric lines do not morph.</summary>
	void FreezeScrub();

	void UnfreezeScrub();

	// ── Reset / clear ────────────────────────────────────────────────────
	void ResetSession(bool clearDisplay);

	void SuppressForVideo();

	void ShowVideoNoLyricsStatus();

	/// <summary>Primary visuals went stale (e.g. sessions vanished and returned).</summary>
	void OnStaleVisuals();

	/// <summary>All sessions gone.</summary>
	void Clear();

	void PrefetchNeighbours();
}
