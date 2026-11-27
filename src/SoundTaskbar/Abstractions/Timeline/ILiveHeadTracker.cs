using System;
using SoundTaskbar.Domain.Timeline;

namespace SoundTaskbar.Abstractions.Timeline;

public interface ILiveHeadTracker
{
	/// <summary>Raises the sticky head (never lowers it); keeps wall-clock extrapolation fresh.</summary>
	void NoteHead(ref LiveDetectionState state, TimeSpan candidate);

	/// <summary>Live edge advanced in real time even when SMTC is quiet.</summary>
	TimeSpan GetExtrapolatedHead(in LiveDetectionState state, TimeSpan durationSpan);
}
