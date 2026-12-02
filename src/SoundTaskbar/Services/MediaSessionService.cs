using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using SoundTaskbar.Helpers;
using Windows.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace SoundTaskbar.Services;

public sealed class MediaSessionService : Abstractions.IMediaSessionGateway
{
	public const int SeekStepSeconds = 10;

	private readonly object _gate = new object();

	private readonly Dictionary<string, GlobalSystemMediaTransportControlsSession> _sessions = new Dictionary<string, GlobalSystemMediaTransportControlsSession>(StringComparer.OrdinalIgnoreCase);

	private readonly SemaphoreSlim _seekGate = new SemaphoreSlim(1, 1);

	private GlobalSystemMediaTransportControlsSessionManager? _manager;

	private string? _focusedKey;

	private bool _disposed;

	private string? _lastSeekSessionKey;

	private TimeSpan _lastSeekTarget;

	private long _lastSeekMs;

	public string? FocusedKey
	{
		get
		{
			lock (_gate)
			{
				return _focusedKey;
			}
		}
	}

	public event EventHandler? Changed;

	public event EventHandler? TimelineChanged;

	public async Task StartAsync()
	{
		_manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
		_manager.CurrentSessionChanged += OnCurrentSessionChanged;
		_manager.SessionsChanged += OnSessionsChanged;
		RebuildSessions();
		// After RequestAsync, GetSessions() often returns empty for ~100–500ms even when
		// media is already playing. Poll briefly so a restart still sees active players.
		for (int i = 0; i < 12 && !_disposed; i++)
		{
			int count;
			lock (_gate)
			{
				count = _sessions.Count;
			}
			if (count > 0)
			{
				break;
			}
			await Task.Delay(100).ConfigureAwait(false);
			RebuildSessions();
		}
		// One extra rebuild after a short settle — late SessionsChanged can race StartAsync.
		if (!_disposed)
		{
			await Task.Delay(150).ConfigureAwait(false);
			RebuildSessions();
		}
		RaiseChanged();
	}

	public IReadOnlyList<MediaSessionSnapshot> CaptureAll()
	{
		lock (_gate)
		{
			if (_sessions.Count == 0)
			{
				return Array.Empty<MediaSessionSnapshot>();
			}
			List<MediaSessionSnapshot> list = new List<MediaSessionSnapshot>(_sessions.Count);
			foreach (var (key, session) in _sessions)
			{
				list.Add(CaptureSession(key, session, null));
			}
			return list;
		}
	}

	public async Task<IReadOnlyList<MediaSessionSnapshot>> CaptureAllFullAsync()
	{
		List<(string Key, GlobalSystemMediaTransportControlsSession Session)> pairs;
		lock (_gate)
		{
			pairs = _sessions.Select((KeyValuePair<string, GlobalSystemMediaTransportControlsSession> kv) => (Key: kv.Key, Value: kv.Value)).ToList();
		}
		if (pairs.Count == 0)
		{
			return Array.Empty<MediaSessionSnapshot>();
		}
		IEnumerable<Task<(string Key, GlobalSystemMediaTransportControlsSession Session, string title, string artist, BitmapImage artwork, MediaPlaybackType? playbackType)>> mediaTasks = pairs.Select(async ((string Key, GlobalSystemMediaTransportControlsSession Session) pair) =>
		{
			BitmapImage artwork2 = null;
			string title2 = string.Empty;
			string artist2 = string.Empty;
			MediaPlaybackType? playbackType2 = null;
			try
			{
				GlobalSystemMediaTransportControlsSessionMediaProperties props = await pair.Session.TryGetMediaPropertiesAsync();
				if ((object)props != null)
				{
					title2 = props.Title ?? string.Empty;
					artist2 = props.Artist ?? string.Empty;
					playbackType2 = props.PlaybackType;
					if (props.Thumbnail != null)
					{
						artwork2 = await ToBitmapImageAsync(props.Thumbnail);
					}
				}
			}
			catch
			{
			}
			return (Key: pair.Key, Session: pair.Session, title: title2, artist: artist2, artwork: artwork2, playbackType: playbackType2);
		});
		(string Key, GlobalSystemMediaTransportControlsSession Session, string title, string artist, BitmapImage artwork, MediaPlaybackType? playbackType)[] media = await Task.WhenAll(mediaTasks);
		List<MediaSessionSnapshot> results = new List<MediaSessionSnapshot>(media.Length);
		lock (_gate)
		{
			(string Key, GlobalSystemMediaTransportControlsSession Session, string title, string artist, BitmapImage artwork, MediaPlaybackType? playbackType)[] array = media;
			for (int num = 0; num < array.Length; num++)
			{
				var (key, session, title, artist, artwork, playbackType) = array[num];
				if (_sessions.ContainsKey(key))
				{
					MediaSessionSnapshot snap = CaptureSession(key, session, artwork);
					results.Add(CloneWithMedia(snap, title, artist, artwork, playbackType));
				}
			}
		}
		return results;
	}

	public MediaSessionSnapshot Capture(string? sessionKey = null)
	{
		lock (_gate)
		{
			string text = ResolveKey(sessionKey);
			if (text == null || !_sessions.TryGetValue(text, out GlobalSystemMediaTransportControlsSession value))
			{
				return new MediaSessionSnapshot();
			}
			return CaptureSession(text, value, null);
		}
	}

	public async Task<MediaSessionSnapshot> CaptureFullAsync(string? sessionKey = null)
	{
		string key;
		GlobalSystemMediaTransportControlsSession session;
		lock (_gate)
		{
			key = ResolveKey(sessionKey);
			session = ((key != null && _sessions.TryGetValue(key, out GlobalSystemMediaTransportControlsSession s)) ? s : null);
		}
		if (key == null || (object)session == null)
		{
			return new MediaSessionSnapshot();
		}
		MediaSessionSnapshot snapshot = Capture(key);
		try
		{
			GlobalSystemMediaTransportControlsSessionMediaProperties props = await session.TryGetMediaPropertiesAsync();
			if ((object)props == null)
			{
				return snapshot;
			}
			BitmapImage artwork = null;
			if (props.Thumbnail != null)
			{
				artwork = await ToBitmapImageAsync(props.Thumbnail);
			}
			return CloneWithMedia(snapshot, props.Title ?? string.Empty, props.Artist ?? string.Empty, artwork, props.PlaybackType);
		}
		catch
		{
			return snapshot;
		}
	}

	public void Focus(string sessionKey)
	{
		lock (_gate)
		{
			if (_sessions.ContainsKey(sessionKey))
			{
				_focusedKey = sessionKey;
			}
		}
	}

	public bool PollSessions()
	{
		HashSet<string> hashSet;
		lock (_gate)
		{
			hashSet = new HashSet<string>(_sessions.Keys, StringComparer.OrdinalIgnoreCase);
		}
		RebuildSessions();
		lock (_gate)
		{
			if (hashSet.Count != _sessions.Count)
			{
				return true;
			}
			foreach (string key in _sessions.Keys)
			{
				if (!hashSet.Contains(key))
				{
					return true;
				}
			}
			return false;
		}
	}

	public Task<bool> PlayAsync(string? sessionKey = null)
	{
		return InvokeAsync(sessionKey, (GlobalSystemMediaTransportControlsSession s) => s.TryPlayAsync().AsTask());
	}

	public Task<bool> PauseAsync(string? sessionKey = null)
	{
		return InvokeAsync(sessionKey, (GlobalSystemMediaTransportControlsSession s) => s.TryPauseAsync().AsTask());
	}

	public Task<bool> SkipNextAsync(string? sessionKey = null)
	{
		return InvokeAsync(sessionKey, (GlobalSystemMediaTransportControlsSession s) => s.TrySkipNextAsync().AsTask());
	}

	public Task<bool> SkipPreviousAsync(string? sessionKey = null)
	{
		return InvokeAsync(sessionKey, (GlobalSystemMediaTransportControlsSession s) => s.TrySkipPreviousAsync().AsTask());
	}

	public async Task<bool> SeekByAsync(TimeSpan delta, string? sessionKey = null)
	{
		MediaSessionSnapshot snapshot = Capture(sessionKey);
		if (!snapshot.HasSession || !snapshot.CanSeek)
		{
			return false;
		}
		return await SeekToAsync(snapshot.Position + delta, snapshot.SessionKey);
	}

	public async Task<bool> SeekToAsync(TimeSpan position, string? sessionKey = null)
	{
		MediaSessionSnapshot snapshot = Capture(sessionKey);
		if (!snapshot.HasSession || !snapshot.CanSeek)
		{
			return false;
		}
		TimeSpan target = position < TimeSpan.Zero ? TimeSpan.Zero : position;
		TimeSpan max = snapshot.Duration;
		if (snapshot.TimelineMaxSeek > max)
		{
			max = snapshot.TimelineMaxSeek;
		}
		if (snapshot.TimelineEnd > max)
		{
			max = snapshot.TimelineEnd;
		}
		if (max > TimeSpan.Zero && target > max)
		{
			target = max;
		}

		long now = Environment.TickCount64;
		// Drop near-duplicate seeks — Spotify chirps when TryChangePlaybackPosition stacks.
		if (string.Equals(snapshot.SessionKey, _lastSeekSessionKey, StringComparison.OrdinalIgnoreCase)
		    && now - _lastSeekMs < 280
		    && Math.Abs((target - _lastSeekTarget).TotalSeconds) < 0.35)
		{
			return true;
		}

		await _seekGate.WaitAsync().ConfigureAwait(false);
		try
		{
			now = Environment.TickCount64;
			if (string.Equals(snapshot.SessionKey, _lastSeekSessionKey, StringComparison.OrdinalIgnoreCase)
			    && now - _lastSeekMs < 280
			    && Math.Abs((target - _lastSeekTarget).TotalSeconds) < 0.35)
			{
				return true;
			}
			bool ok = await InvokeAsync(
				snapshot.SessionKey,
				(GlobalSystemMediaTransportControlsSession s) => s.TryChangePlaybackPositionAsync(target.Ticks).AsTask()).ConfigureAwait(false);
			if (ok)
			{
				_lastSeekSessionKey = snapshot.SessionKey;
				_lastSeekTarget = target;
				_lastSeekMs = Environment.TickCount64;
			}
			return ok;
		}
		finally
		{
			_seekGate.Release();
		}
	}

	public Task<bool> TogglePlayPauseAsync(string? sessionKey = null)
	{
		MediaSessionSnapshot mediaSessionSnapshot = Capture(sessionKey);
		return mediaSessionSnapshot.IsPlaying ? PauseAsync(mediaSessionSnapshot.SessionKey) : PlayAsync(mediaSessionSnapshot.SessionKey);
	}

	public Task<bool> PreviousOrSeekBackAsync(string? sessionKey = null)
	{
		MediaSessionSnapshot snap = Capture(sessionKey);
		// Video always seeks when possible — SMTC often reports skip + seek together.
		if (snap.IsVideo && snap.CanSeek)
		{
			return SeekByAsync(TimeSpan.FromSeconds(-10.0), snap.SessionKey);
		}
		if (snap.CanSkipPrevious)
		{
			return SkipPreviousAsync(snap.SessionKey);
		}
		return snap.CanSeek
			? SeekByAsync(TimeSpan.FromSeconds(-10.0), snap.SessionKey)
			: Task.FromResult(result: false);
	}

	public Task<bool> NextOrSeekForwardAsync(string? sessionKey = null)
	{
		MediaSessionSnapshot snap = Capture(sessionKey);
		if (snap.IsVideo && snap.CanSeek)
		{
			return SeekByAsync(TimeSpan.FromSeconds(10.0), snap.SessionKey);
		}
		if (snap.CanSkipNext)
		{
			return SkipNextAsync(snap.SessionKey);
		}
		return snap.CanSeek
			? SeekByAsync(TimeSpan.FromSeconds(10.0), snap.SessionKey)
			: Task.FromResult(result: false);
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			ClearSessions();
			if ((object)_manager != null)
			{
				_manager.CurrentSessionChanged -= OnCurrentSessionChanged;
				_manager.SessionsChanged -= OnSessionsChanged;
				_manager = null;
			}
			_seekGate.Dispose();
		}
	}

	private Task<bool> InvokeAsync(string? sessionKey, Func<GlobalSystemMediaTransportControlsSession, Task<bool>> action)
	{
		GlobalSystemMediaTransportControlsSession globalSystemMediaTransportControlsSession;
		lock (_gate)
		{
			string text = ResolveKey(sessionKey);
			globalSystemMediaTransportControlsSession = ((text != null && _sessions.TryGetValue(text, out GlobalSystemMediaTransportControlsSession value)) ? value : null);
		}
		return ((object)globalSystemMediaTransportControlsSession == null) ? Task.FromResult(result: false) : action(globalSystemMediaTransportControlsSession);
	}

	private string? ResolveKey(string? sessionKey)
	{
		if (!string.IsNullOrWhiteSpace(sessionKey) && _sessions.ContainsKey(sessionKey))
		{
			return sessionKey;
		}
		if (_focusedKey != null && _sessions.ContainsKey(_focusedKey))
		{
			return _focusedKey;
		}
		return _sessions.Keys.FirstOrDefault();
	}

	private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
	{
		RebuildSessions();
		RaiseChanged();
	}

	private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
	{
		RebuildSessions();
		RaiseChanged();
	}

	private void RebuildSessions()
	{
		if ((object)_manager == null)
		{
			return;
		}
		lock (_gate)
		{
			ClearSessionsUnlocked();
			IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions = _manager.GetSessions();
			Dictionary<string, int> dictionary = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			string text = null;
			GlobalSystemMediaTransportControlsSession currentSession = _manager.GetCurrentSession();
			foreach (GlobalSystemMediaTransportControlsSession item in sessions)
			{
				string text2 = item.SourceAppUserModelId ?? "unknown";
				dictionary.TryGetValue(text2, out var value);
				dictionary[text2] = value + 1;
				string text3 = ((value == 0) ? text2 : $"{text2}#{value}");
				_sessions[text3] = item;
				item.MediaPropertiesChanged += OnMediaPropertiesChanged;
				item.PlaybackInfoChanged += OnPlaybackInfoChanged;
				item.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
				if ((object)currentSession != null && (object)item == currentSession)
				{
					text = text3;
				}
			}
			_focusedKey = text ?? _sessions.Keys.FirstOrDefault();
		}
	}

	private void ClearSessions()
	{
		lock (_gate)
		{
			ClearSessionsUnlocked();
		}
	}

	private void ClearSessionsUnlocked()
	{
		foreach (GlobalSystemMediaTransportControlsSession value in _sessions.Values)
		{
			value.MediaPropertiesChanged -= OnMediaPropertiesChanged;
			value.PlaybackInfoChanged -= OnPlaybackInfoChanged;
			value.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
		}
		_sessions.Clear();
		_focusedKey = null;
	}

	private static MediaSessionSnapshot CaptureSession(string key, GlobalSystemMediaTransportControlsSession session, BitmapImage? artwork)
	{
		try
		{
			GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo = session.GetPlaybackInfo();
			GlobalSystemMediaTransportControlsSessionTimelineProperties timelineProperties = session.GetTimelineProperties();
			GlobalSystemMediaTransportControlsSessionPlaybackControls controls = playbackInfo.Controls;
			GlobalSystemMediaTransportControlsSessionPlaybackStatus playbackStatus = playbackInfo.PlaybackStatus;
			bool flag = playbackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
			bool isParkable = flag || playbackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused;
			string appId = session.SourceAppUserModelId ?? string.Empty;
			TimeSpan duration = ResolveDuration(timelineProperties);
			TimeSpan position = ResolvePosition(timelineProperties, duration, flag);
			return new MediaSessionSnapshot
			{
				HasSession = true,
				SessionKey = key,
				AppId = appId,
				IsPlaying = flag,
				IsParkable = isParkable,
				CanPlay = controls.IsPlayEnabled,
				CanPause = controls.IsPauseEnabled,
				CanSkipNext = controls.IsNextEnabled,
				CanSkipPrevious = controls.IsPreviousEnabled,
				CanSeek = controls.IsPlaybackPositionEnabled,
				IsVideo = MediaKindHelper.IsVideo(null, appId, controls.IsPreviousEnabled, controls.IsNextEnabled, controls.IsPlaybackPositionEnabled),
				Position = position,
				Duration = duration,
				TimelineEnd = timelineProperties.EndTime,
				TimelineMaxSeek = timelineProperties.MaxSeekTime,
				Artwork = artwork,
				Title = string.Empty,
				Artist = string.Empty
			};
		}
		catch
		{
			return new MediaSessionSnapshot
			{
				SessionKey = key,
				HasSession = false
			};
		}
	}

	private static TimeSpan ResolveDuration(GlobalSystemMediaTransportControlsSessionTimelineProperties timeline)
	{
		if (timeline.EndTime > timeline.StartTime)
		{
			return timeline.EndTime - timeline.StartTime;
		}
		// Some players (incl. Telegram) fill MaxSeekTime instead of EndTime.
		if (timeline.MaxSeekTime > timeline.MinSeekTime)
		{
			return timeline.MaxSeekTime - timeline.MinSeekTime;
		}
		return TimeSpan.Zero;
	}

	/// <summary>
	/// SMTC Position is only as fresh as LastUpdatedTime. Telegram (and similar) push
	/// Position on track/seek/pause only — extrapolate while Playing so we don't treat
	/// a stale Position as a rewind and reset the local clock every refresh.
	/// </summary>
	private static TimeSpan ResolvePosition(
		GlobalSystemMediaTransportControlsSessionTimelineProperties timeline,
		TimeSpan duration,
		bool playing)
	{
		TimeSpan position = timeline.Position < TimeSpan.Zero ? TimeSpan.Zero : timeline.Position;
		if (playing)
		{
			DateTimeOffset last = timeline.LastUpdatedTime;
			if (last.Year >= 2001)
			{
				TimeSpan elapsed = DateTimeOffset.UtcNow - last;
				if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromHours(6))
				{
					position += elapsed;
				}
			}
		}
		if (duration > TimeSpan.Zero && position > duration)
		{
			position = duration;
		}
		return position;
	}

	private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
	{
		RaiseChanged();
	}

	private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
	{
		RaiseChanged();
	}

	private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
	{
		TimelineChanged?.Invoke(this, EventArgs.Empty);
	}

	private void RaiseChanged()
	{
		Changed?.Invoke(this, EventArgs.Empty);
	}

	private static MediaSessionSnapshot CloneWithMedia(MediaSessionSnapshot snap, string title, string artist, BitmapImage? artwork, MediaPlaybackType? playbackType)
	{
		return new MediaSessionSnapshot
		{
			HasSession = snap.HasSession,
			SessionKey = snap.SessionKey,
			Title = title,
			Artist = artist,
			AppId = snap.AppId,
			IsPlaying = snap.IsPlaying,
			IsParkable = snap.IsParkable,
			CanPlay = snap.CanPlay,
			CanPause = snap.CanPause,
			CanSkipNext = snap.CanSkipNext,
			CanSkipPrevious = snap.CanSkipPrevious,
			CanSeek = snap.CanSeek,
			IsVideo = MediaKindHelper.IsVideo(
				playbackType,
				snap.AppId,
				snap.CanSkipPrevious,
				snap.CanSkipNext,
				snap.CanSeek,
				title,
				artist),
			Position = snap.Position,
			Duration = snap.Duration,
			TimelineEnd = snap.TimelineEnd,
			TimelineMaxSeek = snap.TimelineMaxSeek,
			Artwork = (artwork ?? snap.Artwork)
		};
	}

	private static async Task<BitmapImage?> ToBitmapImageAsync(IRandomAccessStreamReference thumbnail)
	{
		try
		{
			using IRandomAccessStreamWithContentType randomAccessStream = await thumbnail.OpenReadAsync();
			BitmapImage result;
			await using (Stream netStream = randomAccessStream.AsStreamForRead())
			{
				using MemoryStream memory = new MemoryStream();
				await netStream.CopyToAsync(memory);
				memory.Position = 0L;
				BitmapImage image = new BitmapImage();
				image.BeginInit();
				image.CacheOption = BitmapCacheOption.OnLoad;
				image.StreamSource = memory;
				image.DecodePixelWidth = 64;
				image.EndInit();
				((Freezable)image).Freeze();
				result = image;
			}
			return result;
		}
		catch
		{
			return null;
		}
	}
}
