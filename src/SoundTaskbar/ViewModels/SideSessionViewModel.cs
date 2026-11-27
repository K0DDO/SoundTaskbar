using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SoundTaskbar.Controls;
using SoundTaskbar.Helpers;
using SoundTaskbar.Services;

namespace SoundTaskbar.ViewModels;

public sealed class SideSessionViewModel : INotifyPropertyChanged
{
	public const double MeterHeight = 22.0;

	private readonly AppVolumeService _volume;

	private readonly DeferredAppVolume _volumeWrite;

	private readonly Action _onVolumeEditorOpened;

	private readonly Action? _onChipLayoutChanged;

	private readonly DispatcherTimer _volumeHideTimer;

	private BitmapImage? _artwork;

	private BitmapImage? _appIcon;

	private string _title = string.Empty;

	private string _artist = string.Empty;

	private string _sourceName = string.Empty;

	private string _durationText = string.Empty;

	private string _timeText = "0:00 / 0:00";

	private double _progress;

	private bool _isPlaying;

	private bool _isVideo;

	private bool _showExpandedMeta;

	private double _expandProgress;

	private double _metaRailWidth;

	private double _targetMetaRailWidth;

	private bool _canToggle = true;

	private bool _usesSkipIcons;

	private bool _canSkipPrevious;

	private bool _canSkipNext;

	private bool _canSeek;

	private bool _transportLocked;

	private string _appId = string.Empty;

	private float _volumeLevel = 1f;

	private bool _isMuted;

	private bool _canControlVolume;

	private bool _isVolumeEditorOpen;

	private double _peakLevel;

	private bool _suppressVolumeWrite;

	private long _volumeWriteTicks;

	private TimeSpan _anchorPosition;

	private TimeSpan _durationSpan;

	private long _anchorTickMs;

	private string _lastPublishedSecond = string.Empty;

	private string? _liveSessionKey;

	private TimeSpan _liveSeenMinDuration;

	private TimeSpan _liveSeenMaxDuration;

	private TimeSpan _liveSeenMaxEnd;

	private TimeSpan _liveSeenMaxSeek;

	private TimeSpan _liveHead;

	private DateTimeOffset _liveHeadSampledAt;

	private TimeSpan _lastLiveSmtcPosition;

	private int _liveNearHeadHits;

	private bool _liveTimelineActive;

	public const double ChipVolumeOpenExtra = 50.0;

	public const double ChipMetaIconReserve = 13.0;

	public string SessionKey { get; private set; }

	public string AppId
	{
		get
		{
			return _appId;
		}
		set
		{
			SetField(ref _appId, value, "AppId");
		}
	}

	public int SeekSeconds => 10;

	public RelayCommand ToggleCommand { get; }

	public RelayCommand PreviousCommand { get; }

	public RelayCommand NextCommand { get; }

	public RelayCommand ToggleVolumeCommand { get; }

	public RelayCommand ToggleMuteCommand { get; }

	public BitmapImage? Artwork
	{
		get
		{
			return _artwork;
		}
		set
		{
			SetField(ref _artwork, value, "Artwork");
		}
	}

	public BitmapImage? AppIcon
	{
		get
		{
			return _appIcon;
		}
		set
		{
			if (SetField(ref _appIcon, value, "AppIcon"))
			{
				OnPropertyChanged("AppIconVisibility");
			}
		}
	}

	public Visibility AppIconVisibility => (AppIcon == null) ? Visibility.Collapsed : Visibility.Visible;

	public string Title
	{
		get
		{
			return _title;
		}
		set
		{
			if (SetField(ref _title, value, "Title"))
			{
				RecalculateMetaWidth();
			}
		}
	}

	public string Artist
	{
		get
		{
			return _artist;
		}
		set
		{
			if (SetField(ref _artist, value, "Artist"))
			{
				RecalculateMetaWidth();
			}
		}
	}

	public string SourceName
	{
		get
		{
			return _sourceName;
		}
		set
		{
			SetField(ref _sourceName, value, "SourceName");
		}
	}

	public string DurationText
	{
		get
		{
			return _durationText;
		}
		set
		{
			SetField(ref _durationText, value, "DurationText");
		}
	}

	public string TimeText
	{
		get
		{
			return _timeText;
		}
		set
		{
			SetField(ref _timeText, value, "TimeText");
		}
	}

	public double Progress
	{
		get
		{
			return _progress;
		}
		set
		{
			SetField(ref _progress, value, "Progress");
		}
	}

	public bool IsVideo
	{
		get
		{
			return _isVideo;
		}
		set
		{
			if (!SetField(ref _isVideo, value, "IsVideo"))
			{
				return;
			}
			_usesSkipIcons = !_isVideo && (_canSkipPrevious || _canSkipNext);
			OnPropertyChanged("PreviousIconKind");
			OnPropertyChanged("NextIconKind");
		}
	}

	public bool ShowExpandedMeta
	{
		get
		{
			return _showExpandedMeta;
		}
		set
		{
			if (SetField(ref _showExpandedMeta, value, "ShowExpandedMeta"))
			{
				RecalculateMetaWidth();
				_onChipLayoutChanged?.Invoke();
			}
		}
	}

	public double ExpandProgress
	{
		get
		{
			return _expandProgress;
		}
		set
		{
			double value2 = Math.Clamp(value, 0.0, 1.0);
			if (SetField(ref _expandProgress, value2, "ExpandProgress"))
			{
				OnPropertyChanged("ExpandedChromeVisibility");
				OnPropertyChanged("CompactOverlayVisibility");
				OnPropertyChanged("CompactLayerOpacity");
				OnPropertyChanged("ExpandedLayerOpacity");
				OnPropertyChanged("EffectiveMetaRailWidth");
			}
		}
	}

	public Visibility ExpandedChromeVisibility => (!(ExpandProgress > 0.001)) ? Visibility.Collapsed : Visibility.Visible;

	public Visibility CompactOverlayVisibility => (!(ExpandProgress < 0.999)) ? Visibility.Collapsed : Visibility.Visible;

	public double CompactLayerOpacity => Math.Clamp(1.0 - ExpandProgress, 0.0, 1.0);

	public double ExpandedLayerOpacity => Math.Clamp(ExpandProgress, 0.0, 1.0);

	public double MetaRailWidth
	{
		get
		{
			return _metaRailWidth;
		}
		set
		{
			if (SetField(ref _metaRailWidth, value, "MetaRailWidth"))
			{
				OnPropertyChanged("EffectiveMetaRailWidth");
			}
		}
	}

	public double TargetMetaRailWidth => ShowExpandedMeta ? _targetMetaRailWidth : 0.0;

	public double MeasuredMetaRailWidth => _targetMetaRailWidth;

	public double MetaContentWidth => Math.Max(0.0, _targetMetaRailWidth - 5.0);

	public bool IsPlaying
	{
		get
		{
			return _isPlaying;
		}
		set
		{
			if (SetField(ref _isPlaying, value, "IsPlaying"))
			{
				OnPropertyChanged("OverlayGlyph");
				OnPropertyChanged("PlayPauseLabel");
				if (IsVolumeEditorOpen)
				{
					IsVolumeEditorOpen = false;
				}
			}
		}
	}

	public string PlayPauseLabel => IsPlaying ? "❚❚" : "▶";

	public bool CanToggle
	{
		get
		{
			return _canToggle;
		}
		set
		{
			if (SetField(ref _canToggle, value, "CanToggle"))
			{
				CommandManager.InvalidateRequerySuggested();
			}
		}
	}

	public float Volume
	{
		get
		{
			return _volumeLevel;
		}
		set
		{
			float num = Math.Clamp(value, 0f, 1f);
			if (!(Math.Abs(_volumeLevel - num) < 0.0005f))
			{
				if (!_suppressVolumeWrite && CanControlVolume && !string.IsNullOrWhiteSpace(AppId))
				{
					_volumeWrite.Queue(AppId, num);
					_volumeWriteTicks = _volumeWrite.LastWriteTicks;
				}
				_volumeLevel = num;
				if (_volumeLevel > 0.001f)
				{
					IsMuted = false;
				}
				OnPropertyChanged("Volume");
				OnPropertyChanged("VolumeGlyph");
				OnPropertyChanged("MuteGlyph");
				OnPropertyChanged("IsEffectivelyMuted");
				if (!_suppressVolumeWrite && IsVolumeEditorOpen)
				{
					BounceVolumeHideTimer();
				}
			}
		}
	}

	public bool IsMuted
	{
		get
		{
			return _isMuted;
		}
		private set
		{
			if (SetField(ref _isMuted, value, "IsMuted"))
			{
				OnPropertyChanged("VolumeGlyph");
				OnPropertyChanged("MuteGlyph");
				OnPropertyChanged("IsEffectivelyMuted");
			}
		}
	}

	public bool CanControlVolume
	{
		get
		{
			return _canControlVolume;
		}
		private set
		{
			if (SetField(ref _canControlVolume, value, "CanControlVolume"))
			{
				CommandManager.InvalidateRequerySuggested();
			}
		}
	}

	public bool IsVolumeEditorOpen
	{
		get
		{
			return _isVolumeEditorOpen;
		}
		set
		{
			if (SetField(ref _isVolumeEditorOpen, value, "IsVolumeEditorOpen"))
			{
				if (value)
				{
					_onVolumeEditorOpened();
					BounceVolumeHideTimer();
				}
				else
				{
					_volumeHideTimer.Stop();
				}
				OnPropertyChanged("EffectiveMetaRailWidth");
			}
		}
	}

	public double EffectiveMetaRailWidth
	{
		get
		{
			double num = MetaRailWidth;
			if (ShowExpandedMeta && IsVolumeEditorOpen && ExpandProgress > 0.5)
			{
				num = Math.Max(13.0, num - 50.0);
			}
			return num;
		}
	}

	public double PeakLevel
	{
		get
		{
			return _peakLevel;
		}
		private set
		{
			if (SetField(ref _peakLevel, value, "PeakLevel"))
			{
				OnPropertyChanged("PeakCoverHeight");
			}
		}
	}

	public double PeakCoverHeight => Math.Clamp((1.0 - PeakLevel) * 22.0, 0.0, 22.0);

	public string VolumeGlyph
	{
		get
		{
			string result;
			if (CanControlVolume)
			{
				if (IsMuted || Volume <= 0.001f)
				{
					result = "\ue74f";
				}
				else
				{
					result = ((Volume < 0.35f) ? "\ue993" : "\ue994");
				}
			}
			else
			{
				result = "\ue767";
			}
			return result;
		}
	}

	public bool IsEffectivelyMuted => IsMuted || Volume <= 0.001f;

	public string MuteGlyph => IsEffectivelyMuted ? "\ue74f" : "\ue767";

	public bool CanGoPrevious => _canSkipPrevious || _canSeek;

	public bool CanGoNext => _canSkipNext || _canSeek;

	public TransportIconKind PreviousIconKind => (!_usesSkipIcons) ? TransportIconKind.SeekBack : TransportIconKind.SkipPrevious;

	public TransportIconKind NextIconKind => _usesSkipIcons ? TransportIconKind.SkipNext : TransportIconKind.SeekForward;

	public string OverlayGlyph => IsPlaying ? "❚❚" : "▶";

	public event PropertyChangedEventHandler? PropertyChanged;

	public SideSessionViewModel(string sessionKey, AppVolumeService volume, Action onVolumeEditorOpened, Action? onChipLayoutChanged, Func<string, Task> toggleAsync, Func<string, Task> previousAsync, Func<string, Task> nextAsync)
	{
		//IL_015a: Unknown result type (might be due to invalid IL or missing references)
		//IL_015f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0179: Expected Obj, but got Unknown
		SideSessionViewModel sideSessionViewModel = this;
		SessionKey = sessionKey;
		_volume = volume;
		_volumeWrite = new DeferredAppVolume(volume);
		_onVolumeEditorOpened = onVolumeEditorOpened;
		_onChipLayoutChanged = onChipLayoutChanged;
		ToggleCommand = new RelayCommand(async (object? _) =>
		{
			await toggleAsync(sideSessionViewModel.SessionKey);
		}, (object? _) => sideSessionViewModel._canToggle);
		PreviousCommand = new RelayCommand(async (object? _) =>
		{
			await previousAsync(sideSessionViewModel.SessionKey);
		}, (object? _) => sideSessionViewModel.CanGoPrevious);
		NextCommand = new RelayCommand(async (object? _) =>
		{
			await nextAsync(sideSessionViewModel.SessionKey);
		}, (object? _) => sideSessionViewModel.CanGoNext);
		ToggleVolumeCommand = new RelayCommand((object? _) =>
		{
			sideSessionViewModel.ToggleVolumeEditor();
		}, (object? _) => sideSessionViewModel.CanControlVolume);
		ToggleMuteCommand = new RelayCommand((object? _) =>
		{
			sideSessionViewModel.ToggleMute();
		}, (object? _) => sideSessionViewModel.CanControlVolume);
		_volumeHideTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(2.5)
		};
		_volumeHideTimer.Tick += (object? _, EventArgs _) =>
		{
			sideSessionViewModel._volumeHideTimer.Stop();
			sideSessionViewModel.IsVolumeEditorOpen = false;
		};
	}

	public void RetargetSessionKey(string sessionKey)
	{
		if (!string.IsNullOrWhiteSpace(sessionKey) && !string.Equals(SessionKey, sessionKey, StringComparison.Ordinal))
		{
			SessionKey = sessionKey;
			_transportLocked = false;
		}
	}

	public void ApplyTimeline(TimeSpan position, TimeSpan duration, TimeSpan timelineEnd = default, TimeSpan timelineMaxSeek = default)
	{
		TimeSpan timeSpan = ((duration < TimeSpan.Zero) ? TimeSpan.Zero : duration);
		TimeSpan timeSpan2 = ((position < TimeSpan.Zero) ? TimeSpan.Zero : position);
		if (!_liveTimelineActive && timeSpan > TimeSpan.Zero && timeSpan2 > timeSpan)
		{
			timeSpan2 = timeSpan;
		}
		UpdateLiveTimelineState(SessionKey, AppId, Title, Artist, timeSpan, timeSpan2, timelineEnd, timelineMaxSeek, IsPlaying, IsVideo, _canSeek);
		if (timeSpan > TimeSpan.Zero)
		{
			_durationSpan = timeSpan;
			DurationText = FormatTime(timeSpan);
		}
		// Live / sparse: keep a local clock; don't snap back to a frozen SMTC Position.
		if (IsPlaying && (_liveTimelineActive || MediaKindHelper.UsesSparseSmtcTimeline(AppId)))
		{
			double elapsed = (double)(Environment.TickCount64 - _anchorTickMs) / 1000.0;
			if (elapsed < 0.0)
			{
				elapsed = 0.0;
			}
			TimeSpan estimated = _anchorPosition + TimeSpan.FromSeconds(elapsed);
			if (!_liveTimelineActive && estimated > _durationSpan && _durationSpan > TimeSpan.Zero)
			{
				estimated = _durationSpan;
			}
			double lag = (timeSpan2 - estimated).TotalSeconds;
			if (_liveTimelineActive)
			{
				TimeSpan previousReport = _lastLiveSmtcPosition;
				_lastLiveSmtcPosition = timeSpan2;
				bool smtcRewound = previousReport > TimeSpan.Zero
				                   && (previousReport - timeSpan2).TotalSeconds >= 2.0;
				if (lag >= 1.25 || smtcRewound)
				{
					_anchorPosition = timeSpan2;
					_anchorTickMs = Environment.TickCount64;
					PublishTime(timeSpan2);
					return;
				}
				PublishTime(estimated);
				return;
			}
			if (lag < -1.0 && estimated > TimeSpan.FromSeconds(0.5))
			{
				PublishTime(estimated);
				return;
			}
			if (lag > 1.0)
			{
				_anchorPosition = timeSpan2;
				_anchorTickMs = Environment.TickCount64;
				PublishTime(timeSpan2);
				return;
			}
			PublishTime(estimated);
			return;
		}
		_durationSpan = timeSpan > TimeSpan.Zero ? timeSpan : _durationSpan;
		_anchorPosition = timeSpan2;
		_anchorTickMs = Environment.TickCount64;
		DurationText = FormatTime(_durationSpan);
		PublishTime(timeSpan2);
	}

	public void TickTimelineClock()
	{
		if (_liveTimelineActive)
		{
			double elapsed = IsPlaying
				? Math.Max(0.0, (double)(Environment.TickCount64 - _anchorTickMs) / 1000.0)
				: 0.0;
			PublishTime(_anchorPosition + TimeSpan.FromSeconds(elapsed));
			return;
		}
		if (IsPlaying && !(_durationSpan <= TimeSpan.Zero))
		{
			double num = (double)(Environment.TickCount64 - _anchorTickMs) / 1000.0;
			if (num < 0.0)
			{
				num = 0.0;
			}
			TimeSpan timeSpan = _anchorPosition + TimeSpan.FromSeconds(num);
			if (timeSpan > _durationSpan)
			{
				timeSpan = _durationSpan;
			}
			PublishTime(timeSpan);
		}
	}

	private void PublishTime(TimeSpan position)
	{
		string text;
		double num;
		string text2;
		if (_liveTimelineActive)
		{
			TimeSpan head = GetExtrapolatedLiveHead();
			(text, num) = LiveTimeline.Format(position, _durationSpan, head);
			text2 = text;
		}
		else
		{
			text = FormatTime(position) + " / " + FormatTime(_durationSpan);
			text2 = FormatTime(position);
			num = ((_durationSpan.TotalSeconds <= 0.0) ? 0.0 : Math.Clamp(position.TotalSeconds / _durationSpan.TotalSeconds, 0.0, 1.0));
		}
		if (text2 != _lastPublishedSecond || text != TimeText)
		{
			_lastPublishedSecond = text2;
			TimeText = text;
		}
		if (!(Math.Abs(num - Progress) < 0.0025))
		{
			Progress = num;
		}
	}

	private void UpdateLiveTimelineState(
		string sessionKey,
		string appId,
		string title,
		string artist,
		TimeSpan duration,
		TimeSpan position,
		TimeSpan timelineEnd,
		TimeSpan timelineMaxSeek,
		bool playing,
		bool isVideo,
		bool canSeek)
	{
		if (!MediaKindHelper.IsLiveCapableSource(appId)
		    || MediaKindHelper.LooksLikeMusicWebSession(appId, title, artist))
		{
			_liveSessionKey = null;
			_liveSeenMinDuration = TimeSpan.Zero;
			_liveSeenMaxDuration = TimeSpan.Zero;
			_liveSeenMaxEnd = TimeSpan.Zero;
			_liveSeenMaxSeek = TimeSpan.Zero;
			_liveHead = TimeSpan.Zero;
			_liveHeadSampledAt = default;
			_lastLiveSmtcPosition = TimeSpan.Zero;
			_liveNearHeadHits = 0;
			_liveTimelineActive = false;
			return;
		}

		if (!string.Equals(sessionKey, _liveSessionKey, StringComparison.OrdinalIgnoreCase))
		{
			_liveSessionKey = sessionKey;
			_liveSeenMinDuration = duration;
			_liveSeenMaxDuration = duration;
			_liveSeenMaxEnd = timelineEnd;
			_liveSeenMaxSeek = timelineMaxSeek;
			_liveHead = LiveTimeline.MaxHead(duration, timelineEnd, timelineMaxSeek);
			_liveHeadSampledAt = DateTimeOffset.UtcNow;
			_liveNearHeadHits = 0;
			_liveTimelineActive = MediaKindHelper.LooksLikeLiveBroadcast(appId, title, artist);
		}

		if (MediaKindHelper.LooksLikeLiveBroadcast(appId, title, artist))
		{
			_liveTimelineActive = true;
		}

		if (playing && isVideo && canSeek && duration <= TimeSpan.Zero)
		{
			_liveTimelineActive = true;
		}

		if (duration > TimeSpan.Zero)
		{
			if (_liveSeenMinDuration <= TimeSpan.Zero || duration < _liveSeenMinDuration)
			{
				_liveSeenMinDuration = duration;
			}
			if (duration > _liveSeenMaxDuration)
			{
				_liveSeenMaxDuration = duration;
			}
			if (_liveSeenMaxDuration - _liveSeenMinDuration >= TimeSpan.FromSeconds(2.0))
			{
				_liveTimelineActive = true;
			}
		}

		if (timelineEnd > _liveSeenMaxEnd + TimeSpan.FromSeconds(1.5))
		{
			_liveTimelineActive = true;
		}
		if (timelineEnd > _liveSeenMaxEnd)
		{
			_liveSeenMaxEnd = timelineEnd;
		}
		if (timelineMaxSeek > _liveSeenMaxSeek + TimeSpan.FromSeconds(1.5))
		{
			_liveTimelineActive = true;
		}
		if (timelineMaxSeek > _liveSeenMaxSeek)
		{
			_liveSeenMaxSeek = timelineMaxSeek;
		}
		NoteLiveHead(LiveTimeline.MaxHead(duration, timelineEnd, timelineMaxSeek));

		TimeSpan head = GetExtrapolatedLiveHead();
		if (head <= TimeSpan.Zero)
		{
			head = duration;
		}
		if (playing && isVideo && canSeek && head > TimeSpan.FromSeconds(20.0)
		    && head - position <= TimeSpan.FromSeconds(6.0))
		{
			_liveNearHeadHits++;
			if (_liveNearHeadHits >= 2)
			{
				_liveTimelineActive = true;
			}
		}
		else if (!playing || (head > TimeSpan.Zero && head - position > TimeSpan.FromSeconds(12.0)))
		{
			_liveNearHeadHits = 0;
		}
	}

	private TimeSpan GetExtrapolatedLiveHead()
	{
		TimeSpan head = LiveTimeline.MaxHead(_liveHead, _durationSpan, _liveSeenMaxEnd, _liveSeenMaxSeek);
		if (head <= TimeSpan.Zero)
		{
			return head;
		}
		if (_liveHeadSampledAt.Year >= 2001)
		{
			TimeSpan advance = DateTimeOffset.UtcNow - _liveHeadSampledAt;
			if (advance > TimeSpan.Zero && advance < TimeSpan.FromHours(6))
			{
				head += advance;
			}
		}
		return head;
	}

	private void NoteLiveHead(TimeSpan candidate)
	{
		if (candidate <= TimeSpan.Zero)
		{
			return;
		}
		TimeSpan extrapolated = GetExtrapolatedLiveHead();
		if (candidate > extrapolated)
		{
			_liveHead = candidate;
			_liveHeadSampledAt = DateTimeOffset.UtcNow;
		}
		else if (_liveHeadSampledAt.Year < 2001)
		{
			_liveHead = candidate;
			_liveHeadSampledAt = DateTimeOffset.UtcNow;
		}
		else if (extrapolated > _liveHead)
		{
			_liveHead = extrapolated;
			_liveHeadSampledAt = DateTimeOffset.UtcNow;
		}
	}

	private void RecalculateMetaWidth()
	{
		double num;
		if (ShowExpandedMeta)
		{
			num = 96.0;
		}
		else
		{
			double val = TextMeasure.Width(Title, 10.0, FontWeights.SemiBold);
			double val2 = TextMeasure.Width(Artist, 8.0, FontWeights.Normal);
			double val3 = TextMeasure.Width(_liveTimelineActive ? "-0:00" : "0:00 / 0:00", 8.0, FontWeights.Normal);
			double a = Math.Max(val, Math.Max(val2, val3));
			num = Math.Clamp(Math.Ceiling(a) + 8.0, 44.0, 96.0);
		}
		if (!(Math.Abs(num - _targetMetaRailWidth) < 0.5))
		{
			_targetMetaRailWidth = num;
			OnPropertyChanged("TargetMetaRailWidth");
			OnPropertyChanged("MetaContentWidth");
			OnPropertyChanged("MeasuredMetaRailWidth");
			if (!ShowExpandedMeta)
			{
				_onChipLayoutChanged?.Invoke();
			}
		}
	}

	public void SetTransportMode(bool canSkipPrevious, bool canSkipNext, bool canSeek, bool lockMode)
	{
		if (_transportLocked)
		{
			// Still allow video→seek icon correction if we locked as skip before IsVideo arrived.
			bool wantSkip = !_isVideo && (canSkipPrevious || canSkipNext);
			if (_usesSkipIcons && !wantSkip)
			{
				_usesSkipIcons = false;
				OnPropertyChanged("PreviousIconKind");
				OnPropertyChanged("NextIconKind");
			}
			return;
		}
		_canSkipPrevious = canSkipPrevious;
		_canSkipNext = canSkipNext;
		_canSeek = canSeek;
		_usesSkipIcons = !_isVideo && (canSkipPrevious || canSkipNext);
		if (lockMode)
		{
			_transportLocked = true;
		}
		OnPropertyChanged("CanGoPrevious");
		OnPropertyChanged("CanGoNext");
		OnPropertyChanged("PreviousIconKind");
		OnPropertyChanged("NextIconKind");
		CommandManager.InvalidateRequerySuggested();
	}

	private static string FormatTime(TimeSpan value)
	{
		if (value.TotalHours >= 1.0)
		{
			return value.ToString("h\\:mm\\:ss");
		}
		return value.ToString("m\\:ss");
	}

	public void RefreshVolume()
	{
		if (string.IsNullOrWhiteSpace(AppId))
		{
			CanControlVolume = false;
			PeakLevel = 0.0;
			return;
		}
		if (IsVolumeEditorOpen && Environment.TickCount64 - _volumeWriteTicks < 450)
		{
			return;
		}
		AppVolumeState state = _volume.GetState(AppId);
		CanControlVolume = state.Found;
		if (!state.Found)
		{
			PeakLevel = 0.0;
			if (IsVolumeEditorOpen)
			{
				IsVolumeEditorOpen = false;
			}
			return;
		}
		if (Environment.TickCount64 - _volumeWriteTicks >= 280 && Math.Abs(state.Volume - _volumeLevel) > 0.004f)
		{
			_suppressVolumeWrite = true;
			try
			{
				Volume = state.Volume;
			}
			finally
			{
				_suppressVolumeWrite = false;
			}
		}
		IsMuted = state.IsMuted;
		PeakLevel = (state.IsMuted ? 0f : Math.Clamp(state.Peak * (0.2f + 0.8f * state.Volume), 0f, 1f));
	}

	public void CloseVolumeEditor()
	{
		if (IsVolumeEditorOpen)
		{
			IsVolumeEditorOpen = false;
		}
	}

	private void ToggleVolumeEditor()
	{
		RefreshVolume();
		if (CanControlVolume)
		{
			IsVolumeEditorOpen = !IsVolumeEditorOpen;
		}
	}

	private void ToggleMute()
	{
		if (CanControlVolume && !string.IsNullOrWhiteSpace(AppId) && _volume.TryToggleMute(AppId))
		{
			_volumeWriteTicks = Environment.TickCount64;
			RefreshVolume();
			if (IsVolumeEditorOpen)
			{
				BounceVolumeHideTimer();
			}
		}
	}

	private void BounceVolumeHideTimer()
	{
		_volumeHideTimer.Stop();
		_volumeHideTimer.Start();
	}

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
