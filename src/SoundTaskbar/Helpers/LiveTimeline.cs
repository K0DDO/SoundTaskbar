using System;

namespace SoundTaskbar.Helpers;

/// <summary>
/// YouTube-style live DVR UI: at the live head show "live" + full bar;
/// when behind, show "-m:ss" and fill position/duration of the stream so far.
/// </summary>
internal static class LiveTimeline
{
	/// <summary>Within this of the live head we treat the viewer as watching with the stream.</summary>
	public static readonly TimeSpan AtLiveEdge = TimeSpan.FromSeconds(2.75);

	/// <param name="liveHead">
	/// Sticky live edge (max of End/MaxSeek/duration seen). Must not shrink when the
	/// user rewinds — lag is liveHead - position.
	/// </param>
	public static (string TimeText, double Progress) Format(TimeSpan position, TimeSpan duration, TimeSpan liveHead)
	{
		TimeSpan head = liveHead > TimeSpan.Zero ? liveHead : duration;
		if (head <= TimeSpan.Zero)
		{
			return ("live", 1.0);
		}

		if (position < TimeSpan.Zero)
		{
			position = TimeSpan.Zero;
		}
		if (position > head)
		{
			position = head;
		}

		TimeSpan lag = head - position;
		if (lag <= AtLiveEdge)
		{
			return ("live", 1.0);
		}

		// Bar: how far through the known stream/DVR length (prefer duration window).
		TimeSpan barSpan = duration > TimeSpan.Zero ? duration : head;
		double progress = Math.Clamp(position.TotalSeconds / barSpan.TotalSeconds, 0.0, 1.0);
		return ("-" + FormatClock(lag), progress);
	}

	public static TimeSpan MaxHead(params TimeSpan[] values)
	{
		TimeSpan max = TimeSpan.Zero;
		foreach (TimeSpan value in values)
		{
			if (value > max)
			{
				max = value;
			}
		}
		return max;
	}

	public static string FormatClock(TimeSpan value)
	{
		if (value < TimeSpan.Zero)
		{
			value = TimeSpan.Zero;
		}
		if (value.TotalHours >= 1.0)
		{
			return value.ToString("h\\:mm\\:ss");
		}
		return value.ToString("m\\:ss");
	}
}
