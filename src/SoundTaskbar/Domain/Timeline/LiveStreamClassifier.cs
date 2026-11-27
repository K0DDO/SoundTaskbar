using System;
using SoundTaskbar.Abstractions.Timeline;
using SoundTaskbar.Helpers;

namespace SoundTaskbar.Domain.Timeline;

/// <summary>Sticky "is this a live stream?" detection from title hints and growing SMTC End.</summary>
public sealed class LiveStreamClassifier : ILiveStreamClassifier
{
	private readonly ILiveHeadTracker _head;

	public LiveStreamClassifier(ILiveHeadTracker head)
	{
		_head = head;
	}

	public bool Observe(ref LiveDetectionState state, in LiveSample sample)
	{
		string appId = sample.AppId;
		string title = sample.Title;
		string artist = sample.Artist;
		TimeSpan duration = sample.Duration;
		TimeSpan timelineEnd = sample.End;
		TimeSpan timelineMaxSeek = sample.MaxSeek;

		if (!MediaKindHelper.IsLiveCapableSource(appId)
		    || MediaKindHelper.LooksLikeMusicWebSession(appId, title, artist))
		{
			LiveDetectionState.Reset(ref state);
			return false;
		}

		bool looksLive = MediaKindHelper.LooksLikeLiveBroadcast(appId, title, artist);

		// Browser music / audio (skip controls, Music playback type → IsVideo=false):
		// SMTC MaxSeek/End often creeps while buffering a normal track — that is NOT a live DVR.
		// Only title/app live hints may activate the lag UI for non-video sessions.
		if (!sample.IsVideo)
		{
			if (!looksLive)
			{
				LiveDetectionState.Reset(ref state);
				return false;
			}
			EnsureSession(ref state, sample, duration, timelineEnd, timelineMaxSeek, looksLive: true);
			state.Active = true;
			_head.NoteHead(ref state, MaxOf(duration, timelineEnd, timelineMaxSeek));
			return true;
		}

		EnsureSession(ref state, sample, duration, timelineEnd, timelineMaxSeek, looksLive);

		if (looksLive)
		{
			state.Active = true;
		}

		// YouTube Live often has no duration / Infinity → SMTC zero duration while playing.
		if (sample.Playing && sample.CanSeek && duration <= TimeSpan.Zero)
		{
			state.Active = true;
		}

		if (duration > TimeSpan.Zero)
		{
			if (state.SeenMinDuration <= TimeSpan.Zero || duration < state.SeenMinDuration)
			{
				state.SeenMinDuration = duration;
			}
			if (duration > state.SeenMaxDuration)
			{
				state.SeenMaxDuration = duration;
			}
			// Sliding DVR window — require a clear drift (VOD buffer flicker is usually smaller).
			if (state.SeenMaxDuration - state.SeenMinDuration >= TimeSpan.FromSeconds(8.0))
			{
				state.Active = true;
			}
		}

		// Absolute End advance = live edge moving (YouTube DVR).
		// Do NOT activate on MaxSeek alone — that is usually VOD buffered range growing.
		if (timelineEnd > state.SeenMaxEnd + TimeSpan.FromSeconds(1.5))
		{
			state.Active = true;
		}
		if (timelineEnd > state.SeenMaxEnd)
		{
			state.SeenMaxEnd = timelineEnd;
		}
		if (timelineMaxSeek > state.SeenMaxSeek)
		{
			state.SeenMaxSeek = timelineMaxSeek;
		}
		_head.NoteHead(ref state, MaxOf(duration, timelineEnd, timelineMaxSeek));

		// Watching with the stream: position stays near the live head while playing.
		TimeSpan head = _head.GetExtrapolatedHead(state, duration);
		if (head <= TimeSpan.Zero)
		{
			head = duration;
		}
		// Near-head only confirms live when duration is unknown (classic YT live) or
		// title already says live — finite VOD near EOF must not flip to "-lag".
		if (sample.Playing && sample.CanSeek && head > TimeSpan.FromSeconds(20.0)
		    && head - sample.Position <= TimeSpan.FromSeconds(6.0))
		{
			state.NearHeadHits++;
			if (state.NearHeadHits >= 2 && (looksLive || duration <= TimeSpan.Zero))
			{
				state.Active = true;
			}
		}
		else if (!sample.Playing || (head > TimeSpan.Zero && head - sample.Position > TimeSpan.FromSeconds(12.0)))
		{
			state.NearHeadHits = 0;
		}
		return state.Active;
	}

	private static void EnsureSession(
		ref LiveDetectionState state,
		in LiveSample sample,
		TimeSpan duration,
		TimeSpan timelineEnd,
		TimeSpan timelineMaxSeek,
		bool looksLive)
	{
		if (string.Equals(sample.SessionKey, state.SessionKey, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		state.SessionKey = sample.SessionKey;
		state.SeenMinDuration = duration;
		state.SeenMaxDuration = duration;
		state.SeenMaxEnd = timelineEnd;
		state.SeenMaxSeek = timelineMaxSeek;
		state.Head = MaxOf(duration, timelineEnd, timelineMaxSeek);
		state.HeadSampledAt = DateTimeOffset.UtcNow;
		state.NearHeadHits = 0;
		state.LastSmtcPosition = TimeSpan.Zero;
		state.Active = looksLive;
	}

	private static TimeSpan MaxOf(TimeSpan a, TimeSpan b, TimeSpan c)
	{
		TimeSpan max = a;
		if (b > max)
		{
			max = b;
		}
		if (c > max)
		{
			max = c;
		}
		return max < TimeSpan.Zero ? TimeSpan.Zero : max;
	}
}
