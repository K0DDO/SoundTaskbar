using System;
using SoundTaskbar.Abstractions.Timeline;

namespace SoundTaskbar.Domain.Timeline;

public sealed class LiveHeadTracker : ILiveHeadTracker
{
	private static bool HasSample(in LiveDetectionState state) => state.HeadSampledAt.Year >= 2001;

	public TimeSpan GetExtrapolatedHead(in LiveDetectionState state, TimeSpan durationSpan)
	{
		TimeSpan head = state.Head;
		if (durationSpan > head)
		{
			head = durationSpan;
		}
		if (state.SeenMaxEnd > head)
		{
			head = state.SeenMaxEnd;
		}
		if (state.SeenMaxSeek > head)
		{
			head = state.SeenMaxSeek;
		}
		if (head <= TimeSpan.Zero)
		{
			return head;
		}
		if (HasSample(state))
		{
			TimeSpan advance = DateTimeOffset.UtcNow - state.HeadSampledAt;
			if (advance > TimeSpan.Zero && advance < TimeSpan.FromHours(6))
			{
				head += advance;
			}
		}
		return head;
	}

	public void NoteHead(ref LiveDetectionState state, TimeSpan candidate)
	{
		if (candidate <= TimeSpan.Zero)
		{
			return;
		}
		// Only raise the sticky head. A quieter SMTC sample must not rewind the wall-clock
		// extrapolation (that used to freeze lag at a constant offset).
		TimeSpan extrapolated = GetExtrapolatedHead(state, TimeSpan.Zero);
		DateTimeOffset now = DateTimeOffset.UtcNow;
		if (candidate > extrapolated)
		{
			state.Head = candidate;
			state.HeadSampledAt = now;
		}
		else if (!HasSample(state))
		{
			state.Head = candidate;
			state.HeadSampledAt = now;
		}
		else if (extrapolated > state.Head)
		{
			// Commit wall-clock into sticky head so sample time stays fresh.
			state.Head = extrapolated;
			state.HeadSampledAt = now;
		}
	}
}
