using System;
using SoundTaskbar.Abstractions.Timeline;
using SoundTaskbar.Helpers;

namespace SoundTaskbar.Domain.Timeline;

/// <summary>
/// Shared timeline pipeline for primary and parked chips:
/// normalize → classify live → adopt into local clock → present.
/// </summary>
public sealed class MediaTimelinePipeline : IMediaTimelinePipeline
{
	private readonly MediaTimelineOptions _options;

	private readonly ISmtcTimelineNormalizer _normalizer;

	private readonly ILiveStreamClassifier _classifier;

	private readonly ILiveHeadTracker _head;

	private readonly ITimelineClock _clock;

	private readonly ITimelinePresenter _presenter;

	private LiveDetectionState _live;

	private TimelineUiState _current = new("0:00 / 0:00", 0.0, TimeSpan.Zero, TimeSpan.Zero, false);

	private bool _scrubbing;

	private TimeSpan _scrubPosition;

	public MediaTimelinePipeline(MediaTimelineOptions options)
		: this(options, new LiveHeadTracker())
	{
	}

	private MediaTimelinePipeline(MediaTimelineOptions options, ILiveHeadTracker head)
		: this(
			options,
			new SmtcTimelineNormalizer(),
			new LiveStreamClassifier(head),
			head,
			new PlaybackTimelineClock(options.EnableSeekGuard),
			new TimelinePresenter(head))
	{
	}

	public MediaTimelinePipeline(
		MediaTimelineOptions options,
		ISmtcTimelineNormalizer normalizer,
		ILiveStreamClassifier classifier,
		ILiveHeadTracker head,
		ITimelineClock clock,
		ITimelinePresenter presenter)
	{
		_options = options;
		_normalizer = normalizer;
		_classifier = classifier;
		_head = head;
		_clock = clock;
		_presenter = presenter;
	}

	public TimelineUiState Current => _current;

	public bool IsLiveActive => _live.Active;

	public TimeSpan Duration => _clock.Duration;

	public bool SeekAnimating => _clock.SeekAnimating;

	public bool IsScrubbing => _scrubbing;

	public void OnSample(in TimelineSample sample, bool? clockPlaying = null)
	{
		NormalizedTimeline n = _normalizer.Normalize(sample.Position, sample.Duration, sample.End, sample.MaxSeek, sample.Playing);

		var liveSample = new LiveSample(
			sample.SessionKey,
			sample.AppId,
			sample.Title,
			sample.Artist,
			n.Position,
			n.Duration,
			n.End,
			n.MaxSeek,
			sample.Playing,
			sample.IsVideo,
			sample.CanSeek);
		bool live = _classifier.Observe(ref _live, liveSample);

		// Clamp: VOD → duration; live → only above the (extrapolated) head, never to a stale duration.
		TimeSpan reported = ClampPosition(n.Position, n.Duration, live);

		if (_scrubbing)
		{
			// Keep duration / live head fresh, but never move the scrubbed playhead.
			if (n.Duration > TimeSpan.Zero)
			{
				_clock.Duration = n.Duration;
			}
			_clock.LiveMode = live;
			Publish(_scrubPosition);
			return;
		}

		bool rewound = false;
		if (live)
		{
			rewound = _live.LastSmtcPosition > TimeSpan.Zero
			          && (_live.LastSmtcPosition - reported).TotalSeconds >= 2.0;
			_live.LastSmtcPosition = reported;
		}

		_clock.ApplyReport(new TimelineReport(
			reported,
			n.Duration,
			clockPlaying ?? sample.Playing,
			live,
			rewound,
			MediaKindHelper.UsesSparseSmtcTimeline(sample.AppId)));

		Publish(EstimatePosition());
	}

	public void OnUiTick()
	{
		if (_scrubbing)
		{
			Publish(_scrubPosition);
			return;
		}
		Publish(EstimatePosition());
	}

	public TimeSpan EstimatePosition()
	{
		return ClampPosition(_clock.EstimateNow(), _clock.Duration, _live.Active);
	}

	public void BeginSeekAnimation(double deltaSeconds)
	{
		if (!_options.EnableSeekAnimation)
		{
			return;
		}
		TimeSpan from = EstimatePosition();
		TimeSpan to = ClampPosition(from + TimeSpan.FromSeconds(deltaSeconds), _clock.Duration, _live.Active);
		_clock.BeginSeek(from, to, 1.6);
		Publish(from);
	}

	public void JumpTo(TimeSpan position, bool playing, double seekGuardSeconds = 0.0)
	{
		_clock.SetAnchor(position, playing);
		if (_options.EnableSeekGuard && seekGuardSeconds > 0.0)
		{
			_clock.SeekGuardUntil = _clock.NowSeconds + seekGuardSeconds;
		}
		Publish(position);
	}

	public void BeginScrub(TimeSpan position)
	{
		_scrubbing = true;
		_scrubPosition = ClampPosition(position, _clock.Duration, _live.Active);
		_clock.SetAnchor(_scrubPosition, playing: false);
		Publish(_scrubPosition);
	}

	public void UpdateScrub(TimeSpan position)
	{
		if (!_scrubbing)
		{
			BeginScrub(position);
			return;
		}
		_scrubPosition = ClampPosition(position, _clock.Duration, _live.Active);
		_clock.SetAnchor(_scrubPosition, playing: false);
		Publish(_scrubPosition);
	}

	public void EndScrub()
	{
		_scrubbing = false;
	}

	public void Freeze()
	{
		_clock.SetAnchor(_clock.AnchorPosition, playing: false);
	}

	public void ResetLive()
	{
		LiveDetectionState.Reset(ref _live);
		_clock.LiveMode = false;
	}

	private TimeSpan ClampPosition(TimeSpan position, TimeSpan duration, bool live)
	{
		if (position < TimeSpan.Zero)
		{
			return TimeSpan.Zero;
		}
		if (live)
		{
			TimeSpan head = _head.GetExtrapolatedHead(_live, duration);
			return head > TimeSpan.Zero && position > head ? head : position;
		}
		return duration > TimeSpan.Zero && position > duration ? duration : position;
	}

	private void Publish(TimeSpan position)
	{
		TimeSpan duration = _clock.Duration;
		(string text, double progress) = _presenter.Format(position, duration, _live);
		_current = new TimelineUiState(text, progress, position, duration, _live.Active);
	}
}
