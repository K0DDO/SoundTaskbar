using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using SoundTaskbar.Abstractions;
using SoundTaskbar.Helpers;
using SoundTaskbar.Services;

namespace SoundTaskbar.Domain.Lyrics;

/// <summary>
/// Owns lyrics mode/preference, fetch + LRU cache + neighbour prefetch, line sync and display strings.
/// UI-thread affine (same threading contract the view model had before extraction).
/// </summary>
public sealed class LyricsCoordinator : ILyricsCoordinator
{
	public const string InstrumentalGlyph = "♪";

	public const string VideoUnsupportedStatus = "У видео нет текста";

	private const string NotFoundStatus = "Текст не найден";

	private const int CacheMax = 16;

	/// <summary>Mid-song / outro instrumental Start gap → show ♪.</summary>
	private static readonly TimeSpan GapThreshold = TimeSpan.FromSeconds(7.5);

	/// <summary>
	/// Pre-first-line wait (short intros like ~5s). Lower than mid-song so Borderline-style
	/// openers get ♪ + 3/2/1 instead of flashing the first lyric twice.
	/// </summary>
	private static readonly TimeSpan IntroGapThreshold = TimeSpan.FromSeconds(2.0);

	/// <summary>Keep the sung line visible before mid-song ♪ (avoids cutting phrases short).</summary>
	private static readonly TimeSpan LineHold = TimeSpan.FromSeconds(2.5);

	/// <summary>Yandex-style countdown window before the next sung line during a gap.</summary>
	private static readonly TimeSpan CountdownWindow = TimeSpan.FromSeconds(3.0);

	/// <summary>Stable line index for any instrumental slot (empty LRC / synthetic / outro).</summary>
	private const int GapLineIndex = -1;

	private readonly ILyricsGateway _lyrics;

	private ILyricsPlaybackContext? _context;

	private bool _disposed;

	private bool _mode;

	private bool _modePreferred;

	private bool _restorePending;

	private bool _shellLocked;

	private bool _sourceRestartPending;

	private string _current = string.Empty;

	private string _next = string.Empty;

	private string _status = string.Empty;

	private string _displayCurrent = string.Empty;

	private IReadOnlyList<LyricLine> _lines = Array.Empty<LyricLine>();

	private int _index = -1;

	private bool _inGap;

	private string? _trackKey;

	private TimeSpan _fetchedWithDuration;

	private CancellationTokenSource? _cts;

	private bool _loading;

	private TaskCompletionSource? _readyTcs;

	private bool _deferDisplay;

	private bool _freezeScrub;

	private TimeSpan _lastPosition;

	private bool _suppressLineAnim;

	private Action? _pendingApply;

	private readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);

	private readonly LinkedList<string> _cacheLru = new();

	private readonly Dictionary<string, (string Title, string Artist, TimeSpan Duration)> _trackMeta =
		new(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, string> _linkNext = new(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, string> _linkPrev = new(StringComparer.OrdinalIgnoreCase);

	private string? _skipFromKey;

	private int? _skipDir;

	private CancellationTokenSource? _prefetchCts;

	private string? _prefetchKey;

	private sealed class CacheEntry
	{
		public required string Title { get; init; }

		public required string Artist { get; init; }

		public required TimeSpan Duration { get; init; }

		public required LyricsResult Result { get; init; }
	}

	public LyricsCoordinator(ILyricsGateway lyrics)
	{
		_lyrics = lyrics ?? throw new ArgumentNullException(nameof(lyrics));
		_modePreferred = LoadModePreference();
		_mode = _modePreferred;
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	public event EventHandler<LyricsLineChangingEventArgs>? LyricsLineChanging;

	public event EventHandler? LyricsTrackRefreshing;

	public event EventHandler? LyricsSourceRestarting;

	public event EventHandler? LyricsRestoreRequested;

	private ILyricsPlaybackContext Ctx =>
		_context ?? throw new InvalidOperationException("Lyrics coordinator has no playback context attached.");

	// ── State ────────────────────────────────────────────────────────────

	public bool LyricsMode => _mode;

	public bool LyricsModePreferred => _modePreferred;

	public bool RestorePending => _restorePending;

	public bool ShellLocked
	{
		get => _shellLocked;
		set => _shellLocked = value;
	}

	public bool SourceRestartPending => _sourceRestartPending;

	public string LyricsCurrentLine
	{
		get => _current;
		private set
		{
			if (SetField(ref _current, value))
			{
				RefreshDisplayCurrent();
				OnPropertyChanged(nameof(IsLyricsStatus));
				OnPropertyChanged(nameof(IsLyricsInstrumentalBlock));
			}
		}
	}

	public string LyricsStatus
	{
		get => _status;
		private set
		{
			if (SetField(ref _status, value))
			{
				RefreshDisplayCurrent();
				OnPropertyChanged(nameof(IsLyricsStatus));
			}
		}
	}

	public string LyricsNextLine
	{
		get => _next;
		private set => SetField(ref _next, value);
	}

	public string LyricsDisplayCurrent => _displayCurrent;

	public bool IsLyricsStatus => string.IsNullOrEmpty(LyricsCurrentLine) && !string.IsNullOrEmpty(LyricsStatus);

	public bool IsLyricsInstrumentalBlock =>
		string.Equals(LyricsCurrentLine, InstrumentalGlyph, StringComparison.Ordinal)
		|| IsCountdownToken(LyricsCurrentLine);

	public bool HasTimedLines => _lines.Count > 0;

	public bool IsDisplayDeferred => _deferDisplay;

	public bool IsVideoNoticeActive =>
		_mode && string.Equals(_status, VideoUnsupportedStatus, StringComparison.Ordinal);

	// ── Wiring ───────────────────────────────────────────────────────────

	public void Attach(ILyricsPlaybackContext context)
	{
		_context = context ?? throw new ArgumentNullException(nameof(context));
	}

	// ── Mode ─────────────────────────────────────────────────────────────

	public bool SetLyricsMode(bool enabled, bool persist = true)
	{
		if (persist)
		{
			_modePreferred = enabled;
			SaveModePreference(enabled);
		}
		if (enabled)
		{
			_restorePending = false;
		}
		if (_mode == enabled)
		{
			return false;
		}
		_mode = enabled;
		OnPropertyChanged(nameof(LyricsMode));
		return true;
	}

	public void CancelRestorePending() => _restorePending = false;

	public void EvaluateRestore(bool playingMusic)
	{
		if (_restorePending && (!_modePreferred || !playingMusic))
		{
			_restorePending = false;
		}
		// Preference still on after a temporary yield → UI wipe→enter (keep pair layout until then).
		if (!_mode && _modePreferred && playingMusic)
		{
			if (!_restorePending)
			{
				_restorePending = true;
				LyricsRestoreRequested?.Invoke(this, EventArgs.Empty);
			}
		}
	}

	public void BeginSourceRestart()
	{
		_sourceRestartPending = true;
		LyricsSourceRestarting?.Invoke(this, EventArgs.Empty);
	}

	public void ClearSourceRestart() => _sourceRestartPending = false;

	// ── Track / fetch ────────────────────────────────────────────────────

	public void EnsureForTrack()
	{
		ILyricsPlaybackContext ctx = Ctx;
		string title = ctx.Title;
		string artist = ctx.Artist;
		TimeSpan duration = ctx.Duration;
		if (!_mode || _disposed || !ctx.HasSession || ctx.IsVideo
		    || MediaKindHelper.IsKnownVideoAppId(ctx.AppId)
		    || IsPlaceholderTitle(title) || string.IsNullOrWhiteSpace(artist))
		{
			return;
		}
		string text = BuildTrackKey(title, artist);
		// Still armed on the previous title after skip — wait for fresh SMTC meta.
		if (ctx.IsPrimaryTrackSkipPending
		    && !string.IsNullOrWhiteSpace(_skipFromKey)
		    && string.Equals(text, _skipFromKey, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		RememberTrackMeta(text, title, artist, duration);
		if (_skipDir.HasValue
		    && !string.IsNullOrWhiteSpace(_skipFromKey)
		    && !string.Equals(text, _skipFromKey, StringComparison.OrdinalIgnoreCase))
		{
			RememberNavLink(_skipFromKey, text, _skipDir.Value);
			_skipFromKey = null;
			_skipDir = null;
		}

		bool flag = string.Equals(text, _trackKey, StringComparison.OrdinalIgnoreCase);
		bool flag2 = NeedsDurationRefetch();
		bool flag3 = flag && _fetchedWithDuration > TimeSpan.FromSeconds(5.0) && duration > TimeSpan.FromSeconds(5.0) && Math.Abs((duration - _fetchedWithDuration).TotalSeconds) >= 2.5;
		if (!flag || flag2 || flag3)
		{
			bool flag4 = _trackKey != null && !flag;
			bool sameTrackRefetch = flag && (flag2 || flag3);

			// Instant path when cache matches; for duration refetch keep showing good cache
			// while a background search runs (don't flash "Текст не найден").
			if (_cache.TryGetValue(text, out CacheEntry? cached)
			    && CacheMatchesCurrentTrack(cached)
			    && IsGoodSynced(cached.Result)
			    && (!CachedNeedsDurationRefetch(cached) || sameTrackRefetch))
			{
				CancelFetch();
				_trackKey = text;
				if (!sameTrackRefetch || _lines.Count == 0 || IsLyricsStatus)
				{
					_fetchedWithDuration = duration > TimeSpan.FromSeconds(5.0) ? duration : cached.Duration;
					_loading = false;
					_deferDisplay = false;
					_pendingApply = null;
					_freezeScrub = false;
					ApplyResult(cached.Result, position: ctx.EstimatePosition());
					TouchCache(text);
				}
				PrefetchNextAfter(text);
				if (flag4)
				{
					LyricsTrackRefreshing?.Invoke(this, EventArgs.Empty);
				}
				// Duration drift: still re-fetch in background without blanking the rail.
				if (!sameTrackRefetch || !CachedNeedsDurationRefetch(cached))
				{
					if (!flag2 && !flag3)
					{
						return;
					}
					if (!CachedNeedsDurationRefetch(cached) && !flag3)
					{
						return;
					}
				}
				if (!CachedNeedsDurationRefetch(cached) && !flag3 && !flag2)
				{
					return;
				}
				// Fall through to background refetch when duration drifted.
				if (!sameTrackRefetch)
				{
					return;
				}
			}
			else if (!flag2 && !flag3
			         && _cache.TryGetValue(text, out CacheEntry? softCached)
			         && IsGoodSynced(softCached.Result))
			{
				// Title/artist whitespace drift — still trust a good cache hit by key.
				CancelFetch();
				_trackKey = text;
				_fetchedWithDuration = duration > TimeSpan.FromSeconds(5.0) ? duration : softCached.Duration;
				_loading = false;
				_deferDisplay = false;
				_pendingApply = null;
				_freezeScrub = false;
				ApplyResult(softCached.Result, position: ctx.EstimatePosition());
				TouchCache(text);
				PrefetchNextAfter(text);
				if (flag4)
				{
					LyricsTrackRefreshing?.Invoke(this, EventArgs.Empty);
				}
				return;
			}

			_trackKey = text;
			_fetchedWithDuration = duration;
			CancelFetch();
			TaskCompletionSource ready = (_readyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
			_loading = true;
			CancellationTokenSource cancellationTokenSource = (_cts = new CancellationTokenSource());
			_pendingApply = null;
			_freezeScrub = false;
			_deferDisplay = false;
			// Same-track duration refetch: keep current lines on screen until Apply.
			// Track change: clear so we don't show the previous song's text.
			if (!sameTrackRefetch)
			{
				_lines = Array.Empty<LyricLine>();
				_index = -1;
				_inGap = false;
				_lastPosition = TimeSpan.Zero;
				LyricsCurrentLine = string.Empty;
				LyricsNextLine = string.Empty;
				LyricsStatus = string.Empty;
			}
			if (flag4)
			{
				LyricsTrackRefreshing?.Invoke(this, EventArgs.Empty);
			}
			_ = FetchAsync(title, artist, duration, text, cancellationTokenSource.Token, ready);
		}
		else
		{
			// Same track key but empty/status after rapid skips — recover from a good cache entry.
			TryRecoverFromCache(text);
			PrefetchNextAfter(text);
		}
	}

	public void OnPrimaryApplied(bool samePrimary)
	{
		ILyricsPlaybackContext ctx = Ctx;
		if (ctx.IsVideo)
		{
			CancelFetch();
		}
		else if (!samePrimary
		         || !string.Equals(_trackKey, BuildTrackKey(ctx.Title, ctx.Artist), StringComparison.OrdinalIgnoreCase)
		         || NeedsDurationRefetch()
		         || _lines.Count == 0)
		{
			// Closing a non-lyrics app must not wipe/refetch the current line.
			EnsureForTrack();
		}
	}

	public void OnTrackChanged(string title, string artist, TimeSpan duration, bool isVideo, string appId, int direction)
	{
		if (!_mode || isVideo || MediaKindHelper.IsKnownVideoAppId(appId))
		{
			return;
		}
		title = title?.Trim() ?? string.Empty;
		artist = artist?.Trim() ?? string.Empty;
		if (IsPlaceholderTitle(title) || string.IsNullOrWhiteSpace(artist))
		{
			return;
		}
		string key = BuildTrackKey(title, artist);
		RememberTrackMeta(key, title, artist, duration);
		if (!string.IsNullOrWhiteSpace(_skipFromKey))
		{
			RememberNavLink(_skipFromKey, key, _skipDir ?? direction);
		}
		EnsurePrefetch(key);
	}

	public void PrepareForPrimarySkip(int direction)
	{
		ILyricsPlaybackContext ctx = Ctx;
		string fromKey = _trackKey ?? BuildTrackKey(ctx.Title, ctx.Artist);
		if (!string.IsNullOrWhiteSpace(fromKey) && !IsPlaceholderTitle(ctx.Title))
		{
			_skipFromKey = fromKey;
			_skipDir = direction;
			StashCurrentToCache();
			RememberTrackMeta(fromKey, ctx.Title, ctx.Artist, ctx.Duration);
			// If we already know the neighbour from a previous visit, start fetching it now.
			string? neighborKey = null;
			if (direction >= 0)
			{
				_linkNext.TryGetValue(fromKey, out neighborKey);
			}
			else
			{
				_linkPrev.TryGetValue(fromKey, out neighborKey);
			}
			if (!string.IsNullOrWhiteSpace(neighborKey))
			{
				EnsurePrefetch(neighborKey);
			}
		}
		BlankForTrackChange();
	}

	public void CommitDeferredDisplay()
	{
		_deferDisplay = false;
		_freezeScrub = false;
		Action? pendingApply = _pendingApply;
		_pendingApply = null;
		_suppressLineAnim = true;
		try
		{
			pendingApply?.Invoke();
		}
		finally
		{
			_suppressLineAnim = false;
		}
	}

	public async Task WaitForReadyAsync()
	{
		ILyricsPlaybackContext ctx = Ctx;
		if (!_mode || _disposed || ctx.IsVideo || MediaKindHelper.IsKnownVideoAppId(ctx.AppId))
		{
			return;
		}
		for (int i = 0; i < 40; i++)
		{
			if (!ctx.HasSession)
			{
				break;
			}
			if (_disposed)
			{
				break;
			}
			if (HasStableMeta())
			{
				break;
			}
			await Task.Delay(100).ConfigureAwait(continueOnCapturedContext: true);
		}
		if (!ctx.HasSession || _disposed || IsPlaceholderTitle(ctx.Title) || string.IsNullOrWhiteSpace(ctx.Artist))
		{
			return;
		}
		for (int j = 0; j < 50; j++)
		{
			if (!ctx.HasSession)
			{
				break;
			}
			if (_disposed)
			{
				break;
			}
			if (IsPlaceholderTitle(ctx.Title) || string.IsNullOrWhiteSpace(ctx.Artist))
			{
				await Task.Delay(100).ConfigureAwait(continueOnCapturedContext: true);
				continue;
			}
			string wantKey = BuildTrackKey(ctx.Title, ctx.Artist);
			EnsureForTrack();
			TaskCompletionSource? ready = _readyTcs;
			if (ready == null)
			{
				if (!_loading && string.Equals(_trackKey, wantKey, StringComparison.OrdinalIgnoreCase) && !NeedsDurationRefetch() && HasTerminalState())
				{
					break;
				}
				if (!_loading && !HasTerminalState())
				{
					_trackKey = null;
					_fetchedWithDuration = TimeSpan.Zero;
				}
				await Task.Delay(50).ConfigureAwait(continueOnCapturedContext: true);
				continue;
			}
			await ready.Task.ConfigureAwait(continueOnCapturedContext: true);
			if (!_loading && string.Equals(_trackKey, wantKey, StringComparison.OrdinalIgnoreCase) && string.Equals(wantKey, BuildTrackKey(ctx.Title, ctx.Artist), StringComparison.OrdinalIgnoreCase) && !NeedsDurationRefetch() && HasTerminalState())
			{
				if (!(_fetchedWithDuration <= TimeSpan.FromSeconds(5.0)) || !(ctx.Duration <= TimeSpan.FromSeconds(5.0)) || j >= 35)
				{
					break;
				}
				await Task.Delay(100).ConfigureAwait(continueOnCapturedContext: true);
			}
		}
	}

	// ── Sync ─────────────────────────────────────────────────────────────

	public void SyncToPosition(TimeSpan position)
	{
		ILyricsPlaybackContext ctx = Ctx;
		if (!ctx.HasSession || _loading || _deferDisplay || _lines.Count == 0 || _freezeScrub)
		{
			return;
		}
		if (_trackKey != null)
		{
			string a = BuildTrackKey(ctx.Title, ctx.Artist);
			if (!string.Equals(a, _trackKey, StringComparison.OrdinalIgnoreCase))
			{
				return;
			}
		}
		if (position + TimeSpan.FromMilliseconds(150.0) < _lastPosition)
		{
			if ((!ctx.IsPlaying && position <= TimeSpan.FromSeconds(1.5) && _lastPosition > TimeSpan.FromSeconds(2.5))
			    || (!string.IsNullOrWhiteSpace(ctx.AppId) && !ctx.IsAppRunning(ctx.AppId)))
			{
				_freezeScrub = true;
			}
			else
			{
				SnapToPosition(position);
			}
			return;
		}
		_lastPosition = position;
		ApplyDisplay(ResolveDisplay(position), animate: true);
	}

	public void SnapToPosition(TimeSpan position)
	{
		_freezeScrub = false;
		_lastPosition = position;
		if (!Ctx.HasSession || _loading || _deferDisplay || _lines.Count == 0)
		{
			return;
		}
		ApplyDisplay(ResolveDisplay(position, leadMs: 0), animate: false);
	}

	public void PreviewScrubToPosition(TimeSpan position)
	{
		_lastPosition = position;
		_freezeScrub = true;
		if (!Ctx.HasSession || _loading || _deferDisplay || _lines.Count == 0)
		{
			return;
		}
		ApplyDisplay(ResolveDisplay(position, leadMs: 0), animate: false);
	}

	public void FreezeScrub() => _freezeScrub = true;

	public void UnfreezeScrub() => _freezeScrub = false;

	// ── Reset / clear ────────────────────────────────────────────────────

	public void ResetSession(bool clearDisplay)
	{
		CancelFetch();
		_deferDisplay = false;
		_freezeScrub = false;
		_pendingApply = null;
		_lines = Array.Empty<LyricLine>();
		_index = -1;
		_inGap = false;
		_trackKey = null;
		_fetchedWithDuration = TimeSpan.Zero;
		_lastPosition = TimeSpan.Zero;
		if (clearDisplay)
		{
			LyricsCurrentLine = string.Empty;
			LyricsNextLine = string.Empty;
			LyricsStatus = string.Empty;
		}
	}

	public void SuppressForVideo()
	{
		CancelFetch();
		_deferDisplay = false;
		_freezeScrub = false;
		_pendingApply = null;
		_lines = Array.Empty<LyricLine>();
		_index = -1;
		_inGap = false;
		_trackKey = null;
		_fetchedWithDuration = TimeSpan.Zero;
		LyricsCurrentLine = string.Empty;
		LyricsNextLine = string.Empty;
		// Keep the on-rail notice; SMTC ticks must not blank it mid-animation.
		if (!IsVideoNoticeActive)
		{
			LyricsStatus = string.Empty;
		}
	}

	public void ShowVideoNoLyricsStatus()
	{
		CancelFetch();
		_deferDisplay = false;
		_freezeScrub = false;
		_pendingApply = null;
		_lines = Array.Empty<LyricLine>();
		_index = -1;
		_inGap = false;
		_trackKey = null;
		_fetchedWithDuration = TimeSpan.Zero;
		LyricsCurrentLine = string.Empty;
		LyricsNextLine = string.Empty;
		LyricsStatus = VideoUnsupportedStatus;
	}

	public void OnStaleVisuals()
	{
		if (!_mode)
		{
			return;
		}
		_trackKey = null;
		_fetchedWithDuration = TimeSpan.Zero;
		_lines = Array.Empty<LyricLine>();
		_index = -1;
		LyricsCurrentLine = string.Empty;
		LyricsNextLine = string.Empty;
		if (!IsVideoNoticeActive)
		{
			LyricsStatus = string.Empty;
		}
	}

	public void Clear()
	{
		CancelFetch();
		_deferDisplay = false;
		_freezeScrub = true;
		_pendingApply = null;
		_lines = Array.Empty<LyricLine>();
		_trackKey = null;
		_fetchedWithDuration = TimeSpan.Zero;
		_sourceRestartPending = false;
	}

	public void PrefetchNeighbours()
	{
		string? key = _trackKey;
		if (string.IsNullOrWhiteSpace(key) && _context != null)
		{
			key = BuildTrackKey(_context.Title, _context.Artist);
		}
		if (!string.IsNullOrWhiteSpace(key))
		{
			PrefetchNextAfter(key);
		}
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		CancelFetch();
		try
		{
			_prefetchCts?.Cancel();
		}
		catch
		{
		}
		_prefetchCts?.Dispose();
		_prefetchCts = null;
		// Gateway is owned by AppComposition.
	}

	// ── Shared helpers ───────────────────────────────────────────────────

	public static string BuildTrackKey(string title, string artist)
	{
		return title.Trim() + "\u001f" + artist.Trim();
	}

	public static bool IsPlaceholderTitle(string? title)
	{
		return string.IsNullOrWhiteSpace(title) || string.Equals(title.Trim(), "Без названия", StringComparison.Ordinal);
	}

	// ── Private: state helpers ───────────────────────────────────────────

	private void RefreshDisplayCurrent()
	{
		string text = (string.IsNullOrEmpty(_current) ? _status : _current);
		SetField(
			value: (!string.IsNullOrEmpty(text)
			        && !string.Equals(text, InstrumentalGlyph, StringComparison.Ordinal)
			        && !IsCountdownToken(text))
				? LyricsTextBalance.Balance(text, 200.0, 9.0)
				: text,
			field: ref _displayCurrent,
			name: nameof(LyricsDisplayCurrent));
	}

	private bool HasTerminalState()
	{
		return _lines.Count > 0 || IsLyricsInstrumentalBlock || IsLyricsStatus;
	}

	private bool HasStableMeta()
	{
		ILyricsPlaybackContext ctx = Ctx;
		return !IsPlaceholderTitle(ctx.Title) && !string.IsNullOrWhiteSpace(ctx.Artist) && ctx.Duration > TimeSpan.FromSeconds(5.0);
	}

	private bool NeedsDurationRefetch()
	{
		return _trackKey != null && _fetchedWithDuration <= TimeSpan.FromSeconds(5.0) && Ctx.Duration > TimeSpan.FromSeconds(5.0);
	}

	private void BlankForTrackChange()
	{
		CancelFetch();
		_deferDisplay = false;
		_pendingApply = null;
		_lines = Array.Empty<LyricLine>();
		_index = -1;
		_inGap = false;
		_lastPosition = TimeSpan.Zero;
		_freezeScrub = false;
		_trackKey = null;
		_fetchedWithDuration = TimeSpan.Zero;
		_loading = false;
		LyricsCurrentLine = string.Empty;
		LyricsNextLine = string.Empty;
		LyricsStatus = string.Empty;
	}

	private void CancelFetch()
	{
		try
		{
			_cts?.Cancel();
		}
		catch
		{
		}
		_cts?.Dispose();
		_cts = null;
		_loading = false;
		TaskCompletionSource? readyTcs = _readyTcs;
		_readyTcs = null;
		readyTcs?.TrySetResult();
	}

	// ── Private: fetch / apply ───────────────────────────────────────────

	private bool TryRecoverFromCache(string trackKey)
	{
		if (_lines.Count > 0 && !IsLyricsStatus)
		{
			return false;
		}
		if (!_cache.TryGetValue(trackKey, out CacheEntry? recover)
		    || !IsGoodSynced(recover.Result))
		{
			return false;
		}
		_freezeScrub = false;
		_deferDisplay = false;
		_loading = false;
		ApplyResult(recover.Result, position: Ctx.EstimatePosition());
		TouchCache(trackKey);
		return true;
	}

	private async Task FetchAsync(string title, string artist, TimeSpan duration, string trackKey, CancellationToken cancellationToken, TaskCompletionSource ready)
	{
		ILyricsPlaybackContext ctx = Ctx;
		if (ctx.IsVideo || MediaKindHelper.IsKnownVideoAppId(ctx.AppId))
		{
			_loading = false;
			ready.TrySetResult();
			return;
		}
		LyricsResult result;
		try
		{
			result = await _lyrics.FetchAsync(title, artist, duration, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (OperationCanceledException)
		{
			ready.TrySetResult();
			return;
		}
		catch
		{
			result = new LyricsResult
			{
				Found = false,
				Lines = Array.Empty<LyricLine>()
			};
		}
		Application current = Application.Current;
		Dispatcher? dispatcher = current != null ? ((DispatcherObject)current).Dispatcher : null;
		if (dispatcher == null)
		{
			ready.TrySetResult();
			return;
		}
		await dispatcher.InvokeAsync((Action)(() =>
		{
			try
			{
				if (!_disposed && !cancellationToken.IsCancellationRequested && string.Equals(trackKey, _trackKey, StringComparison.OrdinalIgnoreCase))
				{
					_loading = false;
					StoreCache(trackKey, title, artist, duration, result);
					RememberTrackMeta(trackKey, title, artist, duration);
					if (_deferDisplay)
					{
						_pendingApply = () =>
						{
							ApplyResult(result, position: Ctx.EstimatePosition());
							PrefetchNextAfter(trackKey);
						};
						_ = CommitDeferredSoonAsync(trackKey);
					}
					else
					{
						ApplyResult(result, position: Ctx.EstimatePosition());
						PrefetchNextAfter(trackKey);
					}
				}
				else if (!_disposed && !cancellationToken.IsCancellationRequested)
				{
					// Fetch finished after we moved on — still keep for prev/next cache.
					StoreCache(trackKey, title, artist, duration, result);
					RememberTrackMeta(trackKey, title, artist, duration);
				}
			}
			finally
			{
				if (_readyTcs == ready)
				{
					_readyTcs = null;
				}
				ready.TrySetResult();
			}
		}));
	}

	private async Task CommitDeferredSoonAsync(string trackKey)
	{
		await Task.Delay(600).ConfigureAwait(true);
		if (_disposed || !_deferDisplay || _pendingApply == null)
		{
			return;
		}
		if (!string.Equals(trackKey, _trackKey, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		CommitDeferredDisplay();
	}

	private void ApplyResult(LyricsResult result, TimeSpan position)
	{
		if (!result.Found)
		{
			_lines = Array.Empty<LyricLine>();
			_index = -1;
			_inGap = false;
			LyricsStatus = NotFoundStatus;
			LyricsCurrentLine = string.Empty;
			LyricsNextLine = string.Empty;
			return;
		}
		if (result.Instrumental)
		{
			_lines = Array.Empty<LyricLine>();
			_index = -1;
			_inGap = true;
			LyricsStatus = string.Empty;
			LyricsCurrentLine = InstrumentalGlyph;
			LyricsNextLine = string.Empty;
			return;
		}
		_lines = result.Lines;
		_index = -1;
		_inGap = false;
		LyricsStatus = string.Empty;
		SnapToPosition(position);
	}

	// ── Private: cache / prefetch ────────────────────────────────────────

	private void StashCurrentToCache()
	{
		if (string.IsNullOrWhiteSpace(_trackKey) || _loading)
		{
			return;
		}
		ILyricsPlaybackContext ctx = Ctx;
		TimeSpan duration = _fetchedWithDuration > TimeSpan.Zero ? _fetchedWithDuration : ctx.Duration;

		// Intro/gap also shows ♪ — that is NOT instrumental. Always prefer real timed lines.
		if (_lines.Count > 0)
		{
			StoreCache(
				_trackKey,
				ctx.Title,
				ctx.Artist,
				duration,
				new LyricsResult
				{
					Lines = _lines,
					Instrumental = false,
					Found = true
				});
			return;
		}

		bool notFound = string.Equals(LyricsStatus, NotFoundStatus, StringComparison.Ordinal);
		if (notFound)
		{
			StoreCache(
				_trackKey,
				ctx.Title,
				ctx.Artist,
				duration,
				new LyricsResult
				{
					Lines = Array.Empty<LyricLine>(),
					Instrumental = false,
					Found = false
				});
			return;
		}

		// True instrumental: ♪ with no lines (ApplyResult Instrumental path).
		if (IsLyricsInstrumentalBlock)
		{
			StoreCache(
				_trackKey,
				ctx.Title,
				ctx.Artist,
				duration,
				new LyricsResult
				{
					Lines = Array.Empty<LyricLine>(),
					Instrumental = true,
					Found = true
				});
		}
		// else: blank mid-skip — do not overwrite a good cache entry
	}

	private void StoreCache(string trackKey, string title, string artist, TimeSpan duration, LyricsResult result)
	{
		if (string.IsNullOrWhiteSpace(trackKey))
		{
			return;
		}
		// Never replace a good synced entry with instrumental/not-found/empty (rapid-skip races).
		if (_cache.TryGetValue(trackKey, out CacheEntry? existing)
		    && IsGoodSynced(existing.Result)
		    && !IsGoodSynced(result))
		{
			TouchCache(trackKey);
			return;
		}
		_cache[trackKey] = new CacheEntry
		{
			Title = title,
			Artist = artist,
			Duration = duration,
			Result = result
		};
		TouchCache(trackKey);
		while (_cacheLru.Count > CacheMax)
		{
			string? oldest = _cacheLru.Last?.Value;
			if (oldest == null)
			{
				break;
			}
			_cacheLru.RemoveLast();
			_cache.Remove(oldest);
		}
	}

	private static bool IsGoodSynced(LyricsResult result) =>
		result.Found && !result.Instrumental && result.Lines.Count > 0;

	private void TouchCache(string trackKey)
	{
		LinkedListNode<string>? node = _cacheLru.Find(trackKey);
		if (node != null)
		{
			_cacheLru.Remove(node);
		}
		_cacheLru.AddFirst(trackKey);
	}

	private bool CacheMatchesCurrentTrack(CacheEntry cached)
	{
		ILyricsPlaybackContext ctx = Ctx;
		return string.Equals(cached.Title.Trim(), ctx.Title.Trim(), StringComparison.OrdinalIgnoreCase)
			&& string.Equals(cached.Artist.Trim(), ctx.Artist.Trim(), StringComparison.OrdinalIgnoreCase);
	}

	private bool CachedNeedsDurationRefetch(CacheEntry cached)
	{
		TimeSpan duration = Ctx.Duration;
		if (duration <= TimeSpan.FromSeconds(5.0))
		{
			return false;
		}
		// Any meaningful duration drift can mean LRC was aligned to the wrong length.
		return Math.Abs((duration - cached.Duration).TotalSeconds) >= 2.5;
	}

	private void RememberTrackMeta(string trackKey, string title, string artist, TimeSpan duration)
	{
		if (string.IsNullOrWhiteSpace(trackKey) || IsPlaceholderTitle(title) || string.IsNullOrWhiteSpace(artist))
		{
			return;
		}
		_trackMeta[trackKey] = (title, artist, duration);
	}

	private void RememberNavLink(string fromKey, string toKey, int direction)
	{
		if (string.IsNullOrWhiteSpace(fromKey) || string.IsNullOrWhiteSpace(toKey)
		    || string.Equals(fromKey, toKey, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		if (direction >= 0)
		{
			_linkNext[fromKey] = toKey;
			_linkPrev[toKey] = fromKey;
		}
		else
		{
			_linkNext[toKey] = fromKey;
			_linkPrev[fromKey] = toKey;
		}
	}

	/// <summary>
	/// If we already met the next track (skip history), warm its cached lyrics in the background.
	/// No album/queue discovery — only tracks we have seen before.
	/// </summary>
	private void PrefetchNextAfter(string currentKey)
	{
		if (!_mode || _disposed || string.IsNullOrWhiteSpace(currentKey))
		{
			return;
		}
		if (!_linkNext.TryGetValue(currentKey, out string? nextKey) || string.IsNullOrWhiteSpace(nextKey))
		{
			return;
		}
		EnsurePrefetch(nextKey);
	}

	private void EnsurePrefetch(string trackKey)
	{
		if (!_mode || _disposed || string.IsNullOrWhiteSpace(trackKey))
		{
			return;
		}
		if (_cache.TryGetValue(trackKey, out CacheEntry? cached) && IsGoodSynced(cached.Result))
		{
			return;
		}
		string title;
		string artist;
		TimeSpan duration;
		if (_trackMeta.TryGetValue(trackKey, out (string Title, string Artist, TimeSpan Duration) meta))
		{
			title = meta.Title;
			artist = meta.Artist;
			duration = meta.Duration;
		}
		else if (cached != null)
		{
			title = cached.Title;
			artist = cached.Artist;
			duration = cached.Duration;
		}
		else
		{
			return;
		}
		if (IsPlaceholderTitle(title) || string.IsNullOrWhiteSpace(artist))
		{
			return;
		}
		if (string.Equals(trackKey, _prefetchKey, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		try
		{
			_prefetchCts?.Cancel();
		}
		catch
		{
		}
		_prefetchCts?.Dispose();
		CancellationTokenSource cts = (_prefetchCts = new CancellationTokenSource());
		_prefetchKey = trackKey;
		_ = PrefetchAsync(trackKey, title, artist, duration, cts.Token);
	}

	private async Task PrefetchAsync(string trackKey, string title, string artist, TimeSpan duration, CancellationToken cancellationToken)
	{
		LyricsResult result;
		try
		{
			result = await _lyrics.FetchAsync(title, artist, duration, cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			return;
		}
		catch
		{
			return;
		}
		Application current = Application.Current;
		Dispatcher? dispatcher = current != null ? ((DispatcherObject)current).Dispatcher : null;
		if (dispatcher == null || cancellationToken.IsCancellationRequested)
		{
			return;
		}
		await dispatcher.InvokeAsync(() =>
		{
			if (_disposed || cancellationToken.IsCancellationRequested)
			{
				return;
			}
			StoreCache(trackKey, title, artist, duration, result);
			RememberTrackMeta(trackKey, title, artist, duration);
			if (string.Equals(_prefetchKey, trackKey, StringComparison.OrdinalIgnoreCase))
			{
				_prefetchKey = null;
			}
		});
	}

	// ── Private: line resolution ─────────────────────────────────────────

	/// <summary>
	/// 540ms lead. Instrumental is a real slot in the line flow:
	/// while singing, preview shows ♪ when a gap/empty is next; during the gap,
	/// current is ♪ and preview is the following sung line — never skip the gap in preview.
	/// </summary>
	private (string Current, string Preview, int Index, bool InGap) ResolveDisplay(TimeSpan position, int leadMs = 540)
	{
		if (_lines.Count == 0)
		{
			return (Current: string.Empty, Preview: string.Empty, Index: -1, InGap: false);
		}
		TimeSpan timeSpan = position + TimeSpan.FromMilliseconds(Math.Max(0, leadMs));
		int count = _lines.Count;
		if (timeSpan < _lines[0].Start)
		{
			string first = _lines[0].Text;
			string firstPreview = FormatPreview(first);
			// Any meaningful intro (≥2s): ♪ then countdown (may start at 2 or 1 for short opens).
			// Showing the first lyric early caused a same-line morph when the real Start hit.
			if (_lines[0].Start >= IntroGapThreshold)
			{
				return GapDisplay(_lines[0].Start - timeSpan, firstPreview, GapLineIndex);
			}
			// Tiny lead-in only (<2s): show the opener early.
			return (Current: firstPreview, Preview: PreviewAfter(0, first), Index: -1, InGap: false);
		}
		int num = 0;
		for (int i = 0; i < count && _lines[i].Start <= timeSpan; i++)
		{
			num = i;
		}
		LyricLine lyricLine = _lines[num];
		int nextSung = NextSungIndex(num);
		string nextSungText = nextSung >= 0 ? FormatPreview(_lines[nextSung].Text) : string.Empty;

		// One instrumental stretch until the next sung line (or outro end). Empty LRC rows and
		// synthetic Start-gaps share the same slot — never re-enter ♪ as a second "note type".
		if (string.IsNullOrWhiteSpace(lyricLine.Text))
		{
			if (nextSung >= 0)
			{
				return GapDisplay(_lines[nextSung].Start - timeSpan, nextSungText, GapLineIndex);
			}
			return OutroGapDisplay(timeSpan);
		}

		if (nextSung > num
		    && IsInstrumentalGap(lyricLine.Start, _lines[nextSung].Start)
		    && timeSpan >= lyricLine.Start + LineHold
		    && timeSpan < _lines[nextSung].Start)
		{
			return GapDisplay(_lines[nextSung].Start - timeSpan, nextSungText, GapLineIndex);
		}

		if (nextSung < 0 && HasOutroAfter(num) && timeSpan >= lyricLine.Start + LineHold)
		{
			return OutroGapDisplay(timeSpan);
		}

		// Still on a sung line: if the next slot is an instrumental, preview is ♪ — not the line after it.
		return (Current: lyricLine.Text, Preview: PreviewAfter(num, lyricLine.Text), Index: num, InGap: false);
	}

	/// <summary>Next line after <paramref name="index"/> with non-empty text, or -1.</summary>
	private int NextSungIndex(int index)
	{
		for (int i = index + 1; i < _lines.Count; i++)
		{
			if (!string.IsNullOrWhiteSpace(_lines[i].Text))
			{
				return i;
			}
		}
		return -1;
	}

	private static bool IsInstrumentalGap(TimeSpan fromStart, TimeSpan toStart) =>
		toStart - fromStart >= GapThreshold;

	/// <summary>
	/// Gap / intro slot: ♪, then Yandex-style 3→2→1 in the last three seconds — only when a
	/// next sung line exists (<paramref name="nextPreview"/>). Outro never countdowns.
	/// </summary>
	private static (string Current, string Preview, int Index, bool InGap) GapDisplay(
		TimeSpan untilNext,
		string nextPreview,
		int index)
	{
		string current = InstrumentalGlyph;
		bool hasNextLine = !string.IsNullOrWhiteSpace(nextPreview);
		if (hasNextLine && untilNext > TimeSpan.Zero && untilNext <= CountdownWindow)
		{
			int sec = (int)Math.Ceiling(untilNext.TotalSeconds);
			if (sec < 1)
			{
				sec = 1;
			}
			if (sec > 3)
			{
				sec = 3;
			}
			current = sec.ToString();
		}
		return (Current: current, Preview: nextPreview, Index: index, InGap: true);
	}

	/// <summary>Outro instrumental: plain ♪ until the end — no 3-2-1 (there is no next line).</summary>
	private (string Current, string Preview, int Index, bool InGap) OutroGapDisplay(TimeSpan timeSpan)
	{
		TimeSpan end = TrackEnd();
		if (end > TimeSpan.Zero && timeSpan >= end)
		{
			return (Current: string.Empty, Preview: string.Empty, Index: GapLineIndex, InGap: false);
		}
		return (Current: InstrumentalGlyph, Preview: string.Empty, Index: GapLineIndex, InGap: true);
	}

	private static bool IsCountdownToken(string? text) =>
		text is "1" or "2" or "3";

	private TimeSpan TrackEnd()
	{
		if (_context != null && _context.Duration > TimeSpan.Zero)
		{
			return _context.Duration;
		}
		return _fetchedWithDuration > TimeSpan.Zero ? _fetchedWithDuration : TimeSpan.Zero;
	}

	/// <summary>True when the track continues ≥ GapThreshold after the last sung line at index.</summary>
	private bool HasOutroAfter(int index)
	{
		if (NextSungIndex(index) >= 0)
		{
			return false;
		}
		// Trailing empty LRC rows after the last sung line.
		if (index + 1 < _lines.Count)
		{
			return true;
		}
		TimeSpan end = TrackEnd();
		if (end <= TimeSpan.Zero || index < 0)
		{
			return false;
		}
		return IsInstrumentalGap(_lines[index].Start, end);
	}

	/// <summary>
	/// Preview for the line after <paramref name="index"/>: ♪ when the next slot is a
	/// gap/empty/outro instrumental; otherwise the next distinct sung text.
	/// </summary>
	private string PreviewAfter(int index, string? currentText)
	{
		if (index < 0)
		{
			index = -1;
		}
		int nextSung = NextSungIndex(index);
		if (nextSung < 0)
		{
			return HasOutroAfter(index) ? InstrumentalGlyph : string.Empty;
		}
		// Explicit empty rows between here and the next sung line → instrumental is next.
		if (nextSung > index + 1)
		{
			return InstrumentalGlyph;
		}
		if (index + 1 < _lines.Count && string.IsNullOrWhiteSpace(_lines[index + 1].Text))
		{
			return InstrumentalGlyph;
		}
		// Long Start gap with no empty markers → still treat as an instrumental line in preview.
		TimeSpan from = index >= 0 ? _lines[index].Start : TimeSpan.Zero;
		if (IsInstrumentalGap(from, _lines[nextSung].Start))
		{
			return InstrumentalGlyph;
		}
		string text = _lines[nextSung].Text;
		if (string.Equals(text, currentText, StringComparison.OrdinalIgnoreCase))
		{
			return PreviewAfter(nextSung, currentText);
		}
		return FormatPreview(text);
	}

	private void ApplyDisplay((string Current, string Preview, int Index, bool InGap) state, bool animate)
	{
		if (state.Index == _index
		    && state.InGap == _inGap
		    && string.Equals(state.Current, LyricsCurrentLine, StringComparison.Ordinal)
		    && string.Equals(state.Preview, LyricsNextLine, StringComparison.Ordinal))
		{
			return;
		}

		bool continuingGap = _inGap
		                     && state.InGap
		                     && IsGapDisplayToken(LyricsCurrentLine)
		                     && IsGapDisplayToken(state.Current);
		if (continuingGap
		    && string.Equals(state.Current, LyricsCurrentLine, StringComparison.Ordinal)
		    && string.Equals(state.Preview, LyricsNextLine, StringComparison.Ordinal))
		{
			// Same instrumental (e.g. empty-row index churn) — do not spawn a second ♪.
			_index = state.Index;
			return;
		}

		// Gap tokens ♪/3/2/1: morph only the main line; keep preview (next verse) still.
		// While already in a gap, only animate real content changes (♪→3→2→1), never ♪→♪.
		bool samePreview = string.Equals(state.Preview, LyricsNextLine, StringComparison.Ordinal);
		bool gapTokenOnly = samePreview
		                    && state.InGap
		                    && (IsGapDisplayToken(state.Current) || IsGapDisplayToken(LyricsCurrentLine));
		bool shouldAnimate = animate
		                     && !_suppressLineAnim
		                     && !(continuingGap && string.Equals(state.Current, LyricsCurrentLine, StringComparison.Ordinal));
		if (shouldAnimate)
		{
			LyricsLineChanging?.Invoke(
				this,
				gapTokenOnly
					? LyricsLineChangingEventArgs.CurrentOnly
					: LyricsLineChangingEventArgs.Full);
		}
		_index = state.Index;
		_inGap = state.InGap;
		LyricsCurrentLine = state.Current;
		LyricsNextLine = state.Preview;
	}

	private static bool IsGapDisplayToken(string? text) =>
		string.Equals(text, InstrumentalGlyph, StringComparison.Ordinal) || IsCountdownToken(text);

	private static string FormatPreview(string? text)
	{
		return string.IsNullOrWhiteSpace(text) ? string.Empty : text;
	}

	// ── Private: preference persistence ──────────────────────────────────

	private static bool LoadModePreference()
	{
		try
		{
			string path = SettingsPath();
			if (!File.Exists(path))
			{
				return false;
			}
			return string.Equals(File.ReadAllText(path).Trim(), "1", StringComparison.Ordinal);
		}
		catch
		{
			return false;
		}
	}

	private static void SaveModePreference(bool enabled)
	{
		try
		{
			string? directoryName = Path.GetDirectoryName(SettingsPath());
			if (!string.IsNullOrEmpty(directoryName))
			{
				Directory.CreateDirectory(directoryName);
			}
			File.WriteAllText(SettingsPath(), enabled ? "1" : "0");
		}
		catch
		{
		}
	}

	private static string SettingsPath()
	{
		return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoundTaskbar", "lyrics_mode");
	}

	// ── Private: INPC ────────────────────────────────────────────────────

	private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
	{
		if (EqualityComparer<T>.Default.Equals(field, value))
		{
			return false;
		}
		field = value;
		OnPropertyChanged(name);
		return true;
	}

	private void OnPropertyChanged([CallerMemberName] string? name = null)
	{
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
	}
}
