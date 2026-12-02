using System;

namespace SoundTaskbar.Abstractions.Timeline;

/// <summary>One SMTC timeline snapshot (primary or parked chip).</summary>
public readonly record struct TimelineSample(
	string SessionKey,
	string AppId,
	string Title,
	string Artist,
	TimeSpan Position,
	TimeSpan Duration,
	TimeSpan End,
	TimeSpan MaxSeek,
	bool Playing,
	bool IsVideo,
	bool CanSeek);

/// <summary>What the chip shows right now.</summary>
public readonly record struct TimelineUiState(
	string TimeText,
	double Progress,
	TimeSpan Position,
	TimeSpan Duration,
	bool IsLive);

/// <summary>Optional features; primary enables seek guard + animation, parked chips don't.</summary>
public readonly record struct MediaTimelineOptions(bool EnableSeekGuard, bool EnableSeekAnimation)
{
	public static MediaTimelineOptions Primary => new(true, true);

	public static MediaTimelineOptions Side => new(false, false);
}

public interface IMediaTimelinePipeline
{
	TimelineUiState Current { get; }

	bool IsLiveActive { get; }

	TimeSpan Duration { get; }

	bool SeekAnimating { get; }

	/// <summary>
	/// Feed one SMTC snapshot. <paramref name="clockPlaying"/> overrides the playing flag used by
	/// the clock (primary freezes chrome across SMTC flicker); live classification uses <c>sample.Playing</c>.
	/// </summary>
	void OnSample(in TimelineSample sample, bool? clockPlaying = null);

	/// <summary>Local clock tick: re-publish the extrapolated position.</summary>
	void OnUiTick();

	TimeSpan EstimatePosition();

	/// <summary>Eased ±delta seek (no-op unless seek animation is enabled).</summary>
	void BeginSeekAnimation(double deltaSeconds);

	/// <summary>Hard-set the local clock (e.g. restart-current-track) and optionally guard against stale SMTC.</summary>
	void JumpTo(TimeSpan position, bool playing, double seekGuardSeconds = 0.0);

	/// <summary>True while the user is dragging the progress bar (UI frozen at scrub position).</summary>
	bool IsScrubbing { get; }

	/// <summary>Freeze the bar/time under the finger; SMTC samples and UI ticks cannot move it.</summary>
	void BeginScrub(TimeSpan position);

	/// <summary>Move the frozen scrub position (still ignoring SMTC).</summary>
	void UpdateScrub(TimeSpan position);

	/// <summary>Release the scrub freeze so the clock follows playback again.</summary>
	void EndScrub();

	/// <summary>Stop the local clock at its last anchor.</summary>
	void Freeze();

	/// <summary>Forget live classification (session gone).</summary>
	void ResetLive();
}
