using System;

namespace SoundTaskbar.Abstractions.Timeline;

public readonly record struct NormalizedTimeline(
	TimeSpan Position,
	TimeSpan Duration,
	TimeSpan End,
	TimeSpan MaxSeek);

/// <summary>Cleans raw SMTC timeline fields before classification / clock adoption.</summary>
public interface ISmtcTimelineNormalizer
{
	NormalizedTimeline Normalize(TimeSpan position, TimeSpan duration, TimeSpan end, TimeSpan maxSeek, bool playing);
}
