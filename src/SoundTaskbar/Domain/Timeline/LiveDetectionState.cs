using System;

namespace SoundTaskbar.Domain.Timeline;

/// <summary>
/// Sticky live-stream detection fields for one playback session. Mutated only through
/// <c>ILiveStreamClassifier</c> and <c>ILiveHeadTracker</c>.
/// Public fields so it can be passed by <c>ref</c>/<c>in</c> without defensive copies.
/// </summary>
public struct LiveDetectionState
{
	public string? SessionKey;

	public TimeSpan SeenMinDuration;

	public TimeSpan SeenMaxDuration;

	public TimeSpan SeenMaxEnd;

	public TimeSpan SeenMaxSeek;

	/// <summary>Sticky live edge — never shrinks on DVR rewind.</summary>
	public TimeSpan Head;

	/// <summary>When <see cref="Head"/> was last anchored from SMTC / wall extrapolation.</summary>
	public DateTimeOffset HeadSampledAt;

	/// <summary>Previous raw SMTC position (detects real SMTC rewinds).</summary>
	public TimeSpan LastSmtcPosition;

	public int NearHeadHits;

	public bool Active;

	public static void Reset(ref LiveDetectionState state)
	{
		state = default;
	}
}
