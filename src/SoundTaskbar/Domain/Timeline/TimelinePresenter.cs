using System;
using SoundTaskbar.Abstractions.Timeline;
using SoundTaskbar.Helpers;

namespace SoundTaskbar.Domain.Timeline;

/// <summary>Live → <see cref="LiveTimeline.Format"/> ("live" / "-lag"); VOD → "m:ss / m:ss".</summary>
public sealed class TimelinePresenter : ITimelinePresenter
{
	private readonly ILiveHeadTracker _head;

	public TimelinePresenter(ILiveHeadTracker head)
	{
		_head = head;
	}

	public (string TimeText, double Progress) Format(TimeSpan position, TimeSpan duration, in LiveDetectionState live)
	{
		if (live.Active)
		{
			TimeSpan head = _head.GetExtrapolatedHead(live, duration);
			return LiveTimeline.Format(position, duration, head);
		}
		string text = LiveTimeline.FormatClock(position) + " / " + LiveTimeline.FormatClock(duration);
		double progress = duration.TotalSeconds <= 0.0
			? 0.0
			: Math.Clamp(position.TotalSeconds / duration.TotalSeconds, 0.0, 1.0);
		return (text, progress);
	}
}
