using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using SoundTaskbar.ViewModels;

namespace SoundTaskbar.Abstractions;

/// <summary>
/// Orchestration seam between the media pipeline (SMTC refresh → ApplyAll → demote/swap/track-skip/lyrics)
/// and the window. Everything MainWindow calls on the media view model goes through this contract.
/// Phase 5: implemented as a façade by <see cref="MediaViewModel"/>; ApplyAll/SyncCollection stay inside it.
/// </summary>
public interface IMediaOrchestrator : IWidgetStateSource, IDisposable
{
	// ── lifecycle / refresh ────────────────────────────────────────────────

	Task InitializeAsync();

	/// <summary>Re-reads SMTC sessions and re-applies them (<paramref name="full"/> = props + artwork, otherwise playback/timeline only).</summary>
	Task RefreshAsync(bool full = false);

	// ── sources of chips ───────────────────────────────────────────────────

	/// <summary>Parked (side) chips; the second visible block when a pair/play-play is shown.</summary>
	ObservableCollection<SideSessionViewModel> SideSessions { get; }

	DiscordViewModel Discord { get; }

	// ── primary state read by the window ──────────────────────────────────

	bool HasSession { get; }

	bool IsVideo { get; }

	bool IsPlayPlay { get; }

	bool ShowParkedRail { get; }

	bool ShowPairAppIcon { get; }

	bool IsVolumeEditorOpen { get; }

	string TimeText { get; }

	double Progress { get; }

	// ── layout widths ──────────────────────────────────────────────────────

	double DesiredWidgetWidth { get; }

	double LyricsPrimaryShellWidth { get; }

	double LyricsFullShellWidth { get; }

	double ComputeParkedCompositeWidth(double? parkedMeasuredWidth);

	double ComputePlayPlayCompositeWidth(double parkedMeasuredWidth);

	void ApplyParkedCompositeWidth(double? parkedMeasuredWidth);

	void ApplyPlayPlayCompositeWidth(double parkedMeasuredWidth);

	void PublishWidgetWidth(double width);

	void CompleteParkedDismiss();

	// ── lyrics ─────────────────────────────────────────────────────────────

	bool IsLyricsMode { get; }

	bool IsLyricsStatus { get; }

	bool IsLyricsInstrumentalBlock { get; }

	string LyricsNextLine { get; }

	Task SetLyricsModeAsync(bool enabled);

	Task WaitForLyricsReadyAsync();

	void LockLyricsShell(bool locked, bool applyWidth = true);

	void ShowVideoNoLyricsStatus();

	void CommitDeferredLyricsDisplay();

	/// <summary>Target layout held back until the lyrics source restart animation finishes.</summary>
	WidgetState? PendingLyricsSourceState { get; }

	void CommitLyricsSourceRestart();

	// ── demote / swap commit helpers ───────────────────────────────────────

	/// <summary>Target layout held back while a play+play → pause+play demote animates.</summary>
	WidgetState? PendingDemoteState { get; }

	void CommitDemoteLayout();

	void EndDemoteCommitNotify();

	void SwapPrimaryAndSide();

	// ── events ─────────────────────────────────────────────────────────────

	event EventHandler? ParkedLayoutChanged;

	event EventHandler<PrimarySwapEventArgs>? PrimarySwapping;

	event EventHandler<PlayPlayDemoteEventArgs>? PlayPlayDemoting;

	event EventHandler<TrackSkipEventArgs>? TrackSkipPreparing;

	event EventHandler<TrackSkipEventArgs>? TrackSkipping;

	event EventHandler? TrackSkipCancelled;

	event EventHandler<LyricsLineChangingEventArgs>? LyricsLineChanging;

	event EventHandler? LyricsTrackRefreshing;

	event EventHandler? LyricsSourceRestarting;

	event EventHandler? LyricsRestoreRequested;
}
