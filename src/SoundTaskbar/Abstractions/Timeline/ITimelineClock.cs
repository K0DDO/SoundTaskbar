using System;

namespace SoundTaskbar.Abstractions.Timeline;

/// <summary>Everything the clock needs to decide whether to adopt an SMTC position report.</summary>
public readonly record struct TimelineReport(
	TimeSpan Reported,
	TimeSpan Duration,
	bool Playing,
	bool LiveActive,
	bool SmtcRewound,
	bool SparseSource);

/// <summary>Local playback clock: extrapolates between sparse / stale SMTC reports.</summary>
public interface ITimelineClock
{
	/// <summary>Last known duration used for non-live clamping.</summary>
	TimeSpan Duration { get; set; }

	/// <summary>When true the clock does not clamp to <see cref="Duration"/> (the pipeline clamps to the live head).</summary>
	bool LiveMode { get; set; }

	bool SeekAnimating { get; set; }

	/// <summary>Stopwatch seconds (see <see cref="NowSeconds"/>) until which SMTC reports are held back after a local seek.</summary>
	double SeekGuardUntil { get; set; }

	double NowSeconds { get; }

	TimeSpan AnchorPosition { get; }

	/// <summary>Returns true when the report was adopted as the new anchor.</summary>
	bool ApplyReport(in TimelineReport report);

	TimeSpan EstimateNow();

	void SetAnchor(TimeSpan position, bool playing);

	void BeginSeek(TimeSpan from, TimeSpan to, double guardSeconds);
}
