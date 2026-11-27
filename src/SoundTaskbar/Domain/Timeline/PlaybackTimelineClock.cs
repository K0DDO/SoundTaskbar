using System;
using System.Diagnostics;
using SoundTaskbar.Abstractions.Timeline;

namespace SoundTaskbar.Domain.Timeline;

/// <summary>
/// Stopwatch-based local playback clock. Adopt rules (same for primary and parked chips):
/// seek guard (primary only) holds stale reports; live adopts forward ≥1.25s / real SMTC rewind;
/// sparse sources ignore reports behind the local clock; non-live adopts when off by ≥1.5s.
/// </summary>
public sealed class PlaybackTimelineClock : ITimelineClock
{
	public const double LiveForwardAdoptSeconds = 1.25;

	public const double NonLiveAdoptSeconds = 1.5;

	private const double SeekAnimSeconds = 0.3;

	private readonly Stopwatch _watch = Stopwatch.StartNew();

	private readonly bool _seekGuardEnabled;

	private TimeSpan _anchorPosition;

	private double _anchorSeconds;

	private double _rate;

	private TimeSpan _seekFrom;

	private TimeSpan _seekTo;

	private double _seekAnimStart;

	public PlaybackTimelineClock(bool seekGuardEnabled)
	{
		_seekGuardEnabled = seekGuardEnabled;
	}

	public TimeSpan Duration { get; set; }

	public bool LiveMode { get; set; }

	public bool SeekAnimating { get; set; }

	public double SeekGuardUntil { get; set; }

	public double NowSeconds => _watch.Elapsed.TotalSeconds;

	public TimeSpan AnchorPosition => _anchorPosition;

	public void SetAnchor(TimeSpan position, bool playing)
	{
		_anchorPosition = position;
		_anchorSeconds = NowSeconds;
		_rate = playing ? 1.0 : 0.0;
	}

	public void BeginSeek(TimeSpan from, TimeSpan to, double guardSeconds)
	{
		_seekFrom = from;
		_seekTo = to;
		_seekAnimStart = NowSeconds;
		SeekAnimating = true;
		if (_seekGuardEnabled)
		{
			SeekGuardUntil = _seekAnimStart + guardSeconds;
		}
	}

	public TimeSpan EstimateNow()
	{
		if (SeekAnimating)
		{
			double t = (NowSeconds - _seekAnimStart) / SeekAnimSeconds;
			if (t >= 1.0)
			{
				SeekAnimating = false;
				SetAnchor(_seekTo, _rate > 0.0);
				return _seekTo;
			}
			double eased = 1.0 - Math.Pow(1.0 - Math.Clamp(t, 0.0, 1.0), 3.0);
			return ClampToDuration(_seekFrom + TimeSpan.FromSeconds((_seekTo - _seekFrom).TotalSeconds * eased));
		}
		if (_rate <= 0.0)
		{
			return _anchorPosition;
		}
		double elapsed = NowSeconds - _anchorSeconds;
		return ClampToDuration(_anchorPosition + TimeSpan.FromSeconds(elapsed * _rate));
	}

	public bool ApplyReport(in TimelineReport report)
	{
		// Keep last known duration when a sparse SMTC briefly reports 0 (Telegram flicker).
		if (report.Duration > TimeSpan.Zero || !report.SparseSource)
		{
			Duration = report.Duration;
		}
		LiveMode = report.LiveActive;

		TimeSpan reported = report.Reported;
		bool playing = report.Playing;
		double now = NowSeconds;

		if (_seekGuardEnabled && now < SeekGuardUntil)
		{
			TimeSpan guardEstimate = EstimateNow();
			if (Math.Abs((reported - guardEstimate).TotalSeconds) <= 2.0)
			{
				SeekAnimating = false;
				SetAnchor(reported, playing);
				return true;
			}
			return false;
		}

		if (!playing)
		{
			SeekAnimating = false;
			TimeSpan pausedAt = reported;
			// Sparse sources sometimes push Position=0 on pause/toggle — keep the clock.
			if (report.SparseSource
			    && reported <= TimeSpan.FromMilliseconds(250)
			    && EstimateNow() > TimeSpan.FromSeconds(1.5))
			{
				pausedAt = EstimateNow();
			}
			SetAnchor(pausedAt, playing: false);
			return true;
		}

		TimeSpan estimated = EstimateNow();
		double lag = (reported - estimated).TotalSeconds;

		// Live DVR: keep a local clock while behind. Chrome often re-sends the same old
		// Position every refresh — adopting that snaps the estimate back and freezes -lag.
		// Only adopt forward catch-up or a real SMTC rewind (Position moved backward vs the previous report).
		if (report.LiveActive)
		{
			if (lag >= LiveForwardAdoptSeconds || report.SmtcRewound)
			{
				SeekAnimating = false;
				SetAnchor(reported, playing: true);
				return true;
			}
			return false;
		}

		// Telegram-style stale Position looks like a huge rewind every refresh — ignore lag
		// behind the local clock; only adopt forward seeks / fresh anchors.
		if (report.SparseSource && _rate > 0.0
		    && estimated > TimeSpan.FromSeconds(0.5) && lag < -1.0)
		{
			return false;
		}

		if (Math.Abs(lag) >= NonLiveAdoptSeconds || _rate <= 0.0)
		{
			SeekAnimating = false;
			SetAnchor(reported, playing: true);
			if (_seekGuardEnabled && lag <= -NonLiveAdoptSeconds && !report.SparseSource)
			{
				SeekGuardUntil = now + 1.25;
			}
			return true;
		}
		if (lag < 0.0)
		{
			_rate = 1.0;
			return false;
		}
		if (lag > 0.4)
		{
			SetAnchor(reported, playing: true);
			return true;
		}
		_rate = 1.0;
		return false;
	}

	private TimeSpan ClampToDuration(TimeSpan position)
	{
		if (position < TimeSpan.Zero)
		{
			return TimeSpan.Zero;
		}
		if (!LiveMode && Duration > TimeSpan.Zero && position > Duration)
		{
			return Duration;
		}
		return position;
	}
}
