using System;
using SoundTaskbar.Domain.Timeline;

namespace SoundTaskbar.Abstractions.Timeline;

public interface ITimelinePresenter
{
	(string TimeText, double Progress) Format(TimeSpan position, TimeSpan duration, in LiveDetectionState live);
}
