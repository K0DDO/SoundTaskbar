using System;
using SoundTaskbar.Abstractions.Timeline;

namespace SoundTaskbar.Domain.Timeline;

/// <summary>Clamps negative / garbage SMTC values. Position is clamped to duration later, once live is known.</summary>
public sealed class SmtcTimelineNormalizer : ISmtcTimelineNormalizer
{
	public NormalizedTimeline Normalize(TimeSpan position, TimeSpan duration, TimeSpan end, TimeSpan maxSeek, bool playing)
	{
		return new NormalizedTimeline(
			NonNegative(position),
			NonNegative(duration),
			NonNegative(end),
			NonNegative(maxSeek));
	}

	private static TimeSpan NonNegative(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero : value;
}
