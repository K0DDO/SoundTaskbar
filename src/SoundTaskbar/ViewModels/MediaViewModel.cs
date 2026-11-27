using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SoundTaskbar.Controls;
using SoundTaskbar.Helpers;
using SoundTaskbar.Services;

namespace SoundTaskbar.ViewModels;

public sealed class MediaViewModel : INotifyPropertyChanged, IDisposable
{
	private readonly MediaSessionService _media;

	private readonly AppVolumeService _volume;

	private readonly DeferredAppVolume _volumeWrite;

	private readonly DispatcherTimer _uiTicker;

	private readonly DispatcherTimer _volumeTicker;

	private readonly DispatcherTimer _volumeHideTimer;

	private readonly DispatcherTimer _parkedWatchdog;

	private readonly DispatcherTimer _demoteDelayTimer;

	private readonly SemaphoreSlim _refreshLock = new SemaphoreSlim(1, 1);

	private readonly Stopwatch _clock = Stopwatch.StartNew();

	private bool _disposed;

	private string _title = "Нет активного медиа";

	private string _artist = string.Empty;

	private string _appId = string.Empty;

	private string _timeText = "0:00 / 0:00";

	private double _progress;

	private bool _isPlaying;

	private bool _hasSession;

	private bool _canSkipNext;

	private bool _canSkipPrevious;

	private bool _canSeek;

	private bool _canTogglePlayback;

	private BitmapImage? _artwork;

	private float _volumeLevel = 1f;

	private bool _isMuted;

	private bool _canControlVolume;

	private bool _isVolumeEditorOpen;

	private double _peakLevel;

	private bool _suppressVolumeWrite;

	private TimeSpan _anchorPosition;

	private TimeSpan _duration;

	private double _anchorSeconds;

	private double _playbackRate;

	private bool _seekAnimating;

	private TimeSpan _seekFrom;

	private TimeSpan _seekTo;

	private double _seekAnimStart;

	private double _seekGuardUntil;

	private long _volumeWriteTicks;

	private string _primarySessionKey = string.Empty;

	private bool _showParkedRail;

	private bool _parkedDismissPending;

	public const double SoloWidgetWidth = 310.0;

	public const double PausePlayTrim = 28.0;

	public const double PlayPlayExtraTrim = 32.0;

	public const double PlayPlayMetaWidth = 96.0;

	public const double PausePlayDividerChrome = 16.5;

	public const double LyricsHostFixedWidth = 200.0;

	public const double LyricsRailWidth = 216.5;

	private double _desiredWidgetWidth = 310.0;

	private string? _forceParkedSideKey;

	private string? _forcePrimaryKey;

	private DateTimeOffset? _emptySessionsGraceUntil;

	private long _lastPrimaryAliveCheckMs;

	private const int EmptySessionsGraceMs = 900;

	private const int EmptyVideoSessionsGraceMs = 2200;

	private const int StickyMediaGraceMs = 2000;

	private string? _stickyMediaAppId;

	private string? _stickyMediaSessionKey;

	private DateTimeOffset _stickyMediaUntil;

	private bool _stickyMediaWasPlaying;

	private bool _lastPrimaryWasVideo;

	private string? _liveSessionKey;

	private TimeSpan _liveSeenMinDuration;

	private TimeSpan _liveSeenMaxDuration;

	private TimeSpan _liveSeenMaxEnd;

	private TimeSpan _liveSeenMaxSeek;

	/// <summary>Sticky live edge — never shrinks on DVR rewind.</summary>
	private TimeSpan _liveHead;

	/// <summary>When _liveHead was last anchored from SMTC / wall extrapolation.</summary>
	private DateTimeOffset _liveHeadSampledAt;

	private TimeSpan _lastLiveSmtcPosition;

	private int _liveNearHeadHits;

	private bool _liveTimelineActive;

	private bool _demoteCommitPending;

	private MediaSessionSnapshot? _pendingDemotePrimary;

	private List<MediaSessionSnapshot>? _pendingDemoteParked;

	private bool _pendingDemoteKeepArtwork;

	/// <summary>Batch PresentationState / pair flags across CommitDemoteLayout mutations.</summary>
	private bool _suppressWidgetStateNotify;

	private bool _demoteDelayArmed;

	private string? _demoteDelayFromPrimary;

	private string? _demoteDelayFromExpanded;

	private const int DemoteDelayMs = 1000;

	private string _displayedPrimaryKey = string.Empty;

	private string _displayedTrackKey = string.Empty;

	private int? _pendingTrackSkipDir;

	private string? _pendingTrackSkipSessionKey;

	private DateTimeOffset? _pendingTrackSkipUntil;

	private const int TrackSkipWaitMs = 3500;

	private readonly Dictionary<string, string> _sideTrackKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	private bool _refreshNeedsFull;

	private bool _staleVisuals;

	private BitmapImage? _appIcon;

	private readonly Dictionary<string, BitmapImage?> _iconCache = new Dictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);

	private string? _iconLoadAppId;

	private readonly Dictionary<string, BitmapImage?> _artworkCache = new Dictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, (string Title, string Artist)> _metaCache = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, bool> _kindCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

	private readonly LyricsService _lyrics = new LyricsService();

	private bool _lyricsMode;

	/// <summary>User preference from disk / menu. Runtime mode may yield temporarily without clearing this.</summary>
	private bool _lyricsModePreferred;

	private bool _lyricsRestorePending;

	private bool _isVideo;

	private string _lyricsCurrent = string.Empty;

	private string _lyricsNext = string.Empty;

	private string _lyricsStatus = string.Empty;

	private string _lyricsDisplayCurrent = string.Empty;

	private IReadOnlyList<LyricLine> _lyricsLines = Array.Empty<LyricLine>();

	private int _lyricsIndex = -1;

	private bool _lyricsInGap;

	private string? _lyricsTrackKey;

	private TimeSpan _lyricsFetchedWithDuration;

	public const string LyricsInstrumentalGlyph = "♪";

	public const string LyricsVideoUnsupportedStatus = "У видео нет текста";

	private static readonly TimeSpan LyricsGapThreshold = TimeSpan.FromSeconds(10.0);

	private CancellationTokenSource? _lyricsCts;

	private bool _lyricsLoading;

	private TaskCompletionSource? _lyricsReadyTcs;

	private bool _lyricsDeferDisplay;

	private bool _lyricsFreezeScrub;

	private bool _freezeTransportChrome;

	private TimeSpan _lyricsLastPosition;

	private bool _suppressLyricsLineAnim;

	private Action? _pendingLyricsApply;

	private bool _lyricsShellLocked;

	private bool _lyricsSourceRestartPending;

	private const int LyricsCacheMax = 16;

	private readonly Dictionary<string, LyricsCacheEntry> _lyricsCache = new(StringComparer.OrdinalIgnoreCase);

	private readonly LinkedList<string> _lyricsCacheLru = new();

	private readonly Dictionary<string, (string Title, string Artist, TimeSpan Duration)> _lyricsTrackMeta =
		new(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, string> _lyricsLinkNext = new(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, string> _lyricsLinkPrev = new(StringComparer.OrdinalIgnoreCase);

	private string? _lyricsSkipFromKey;

	private int? _lyricsSkipDir;

	private CancellationTokenSource? _lyricsPrefetchCts;

	private string? _lyricsPrefetchKey;

	private sealed class LyricsCacheEntry
	{
		public required string Title { get; init; }

		public required string Artist { get; init; }

		public required TimeSpan Duration { get; init; }

		public required LyricsResult Result { get; init; }
	}

	private MediaSessionSnapshot? _pendingLyricsRestartPrimary;

	private bool _pendingLyricsRestartKeepArtwork;

	public const double MeterHeight = 24.0;

	private const double SeekAnimSeconds = 0.3;

	private const int VolumeWriteGraceMs = 280;

	public RelayCommand PreviousCommand { get; }

	public RelayCommand PlayPauseCommand { get; }

	public RelayCommand NextCommand { get; }

	public RelayCommand ToggleMuteCommand { get; }

	public RelayCommand ToggleVolumeCommand { get; }

	public ObservableCollection<SideSessionViewModel> SideSessions { get; } = new ObservableCollection<SideSessionViewModel>();

	public int SeekSeconds => 10;

	public bool IsPlayPlay => ShowParkedRail && SideSessions.Any((SideSessionViewModel s) => s.ShowExpandedMeta);

	public WidgetState PresentationState => WidgetStatePlanner.Plan(
		HasSession,
		_displayedPrimaryKey,
		IsPlaying,
		ShowParkedRail ? SideSessions.FirstOrDefault() : null,
		IsLyricsMode,
		IsLyricsMode && IsVideo);

	public WidgetState? PendingDemoteState
	{
		get
		{
			if (_pendingDemotePrimary == null)
			{
				return null;
			}
			ResolveDemotePair(_pendingDemotePrimary, _pendingDemoteParked, out MediaSessionSnapshot primary, out MediaSessionSnapshot? side);
			if (side == null)
			{
				return WidgetStatePlanner.Plan(primary, null, lyricsMode: false);
			}
			// Never emit Single for demote-with-side. WidgetStatePlanner.Plan collapses to
			// Single when !primary.IsPlaying (SMTC flicker), and SnapBlockLayout(Single) then
			// paints pause+pause before a second StateChanged fixes PausedPlay.
			return new WidgetState(
				WidgetMode.PausedPlay,
				RightChipBase.PausedPlay,
				new ChipState(
					side.SessionKey,
					ChipSlot.Left,
					side.IsPlaying ? ChipPlayback.Playing : ChipPlayback.Paused),
				new ChipState(primary.SessionKey, ChipSlot.Right, ChipPlayback.Playing));
		}
	}

	public WidgetState? PendingLyricsSourceState =>
		_pendingLyricsRestartPrimary == null
			? null
			: WidgetStatePlanner.Plan(
				_pendingLyricsRestartPrimary,
				side: null,
				lyricsMode: true,
				videoNotice: _pendingLyricsRestartPrimary.IsVideo);

	public bool ShowPairAppIcon => IsPlayPlay || IsLyricsMode;

	public Visibility AppIconVisibility => (AppIcon == null) ? Visibility.Collapsed : Visibility.Visible;

	public Visibility SourceLabelVisibility => Visibility.Visible;

	public double DesiredWidgetWidth
	{
		get
		{
			return _desiredWidgetWidth;
		}
		private set
		{
			SetField(ref _desiredWidgetWidth, value, "DesiredWidgetWidth");
		}
	}

	public bool ShowParkedRail
	{
		get
		{
			return _showParkedRail;
		}
		private set
		{
			if (SetField(ref _showParkedRail, value, "ShowParkedRail"))
			{
				NotifySourceSlotChanged();
			}
		}
	}

	public string Title
	{
		get
		{
			return _title;
		}
		private set
		{
			SetField(ref _title, value, "Title");
		}
	}

	public string Artist
	{
		get
		{
			return _artist;
		}
		private set
		{
			SetField(ref _artist, value, "Artist");
		}
	}

	public string AppId
	{
		get
		{
			return _appId;
		}
		private set
		{
			if (SetField(ref _appId, value, "AppId"))
			{
				OnPropertyChanged("SourceName");
			}
		}
	}

	public string SourceName => MediaSourceFormatter.Format(AppId);

	public string TimeText
	{
		get
		{
			return _timeText;
		}
		private set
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
		private set
		{
			SetField(ref _progress, value, "Progress");
		}
	}

	public bool IsPlaying
	{
		get
		{
			return _isPlaying;
		}
		private set
		{
			if (SetField(ref _isPlaying, value, "IsPlaying"))
			{
				OnPropertyChanged("PlayPauseLabel");
				NotifyPresentationState();
				if (IsVolumeEditorOpen)
				{
					IsVolumeEditorOpen = false;
				}
				CloseSideVolumeEditors();
			}
		}
	}

	public string PlayPauseLabel => IsPlaying ? "❚❚" : "▶";

	public bool HasSession
	{
		get
		{
			return _hasSession;
		}
		private set
		{
			if (SetField(ref _hasSession, value, "HasSession"))
			{
				OnPropertyChanged(nameof(PresentationState));
			}
		}
	}

	public bool IsLyricsMode
	{
		get
		{
			return _lyricsMode;
		}
		private set => SetLyricsModeCore(value, persist: true);
	}

	private void SetLyricsModeCore(bool enabled, bool persist)
	{
		if (persist)
		{
			_lyricsModePreferred = enabled;
			SaveLyricsModePreference(enabled);
		}
		if (enabled)
		{
			_lyricsRestorePending = false;
		}
		if (_lyricsMode == enabled)
		{
			return;
		}
		_lyricsMode = enabled;
		OnPropertyChanged(nameof(IsLyricsMode));
		OnPropertyChanged(nameof(ShowPairAppIcon));
		OnPropertyChanged(nameof(PresentationState));
		if (!_lyricsShellLocked)
		{
			DesiredWidgetWidth = enabled ? LyricsFullShellWidth : SoloWidgetWidth;
		}
	}

	public void CancelLyricsRestorePending() => _lyricsRestorePending = false;

	public bool IsVideo
	{
		get
		{
			return _isVideo;
		}
		private set
		{
			if (!SetField(ref _isVideo, value, "IsVideo"))
			{
				return;
			}
			OnPropertyChanged("NextIconKind");
			OnPropertyChanged("PreviousIconKind");
			OnPropertyChanged(nameof(PresentationState));
			if (_lyricsMode && !_lyricsShellLocked)
			{
				DesiredWidgetWidth = LyricsShellWidth();
			}
		}
	}

	/// <summary>Same primary width as play+play (v0.2.0): solo − pause trim − play/play trim.</summary>
	public double LyricsPrimaryShellWidth => SoloWidgetWidth - PausePlayTrim - PlayPlayExtraTrim;

	/// <summary>lyrics+play shell matches play+play with a 200px text chip.</summary>
	public double LyricsFullShellWidth => ComputePlayPlayCompositeWidth(LyricsHostFixedWidth);

	public string LyricsCurrentLine
	{
		get
		{
			return _lyricsCurrent;
		}
		private set
		{
			if (SetField(ref _lyricsCurrent, value, "LyricsCurrentLine"))
			{
				RefreshLyricsDisplayCurrent();
				OnPropertyChanged("IsLyricsStatus");
				OnPropertyChanged("IsLyricsInstrumentalBlock");
			}
		}
	}

	public string LyricsStatus
	{
		get
		{
			return _lyricsStatus;
		}
		private set
		{
			if (SetField(ref _lyricsStatus, value, "LyricsStatus"))
			{
				RefreshLyricsDisplayCurrent();
				OnPropertyChanged("IsLyricsStatus");
			}
		}
	}

	public string LyricsDisplayCurrent => _lyricsDisplayCurrent;

	public string LyricsNextLine
	{
		get
		{
			return _lyricsNext;
		}
		private set
		{
			SetField(ref _lyricsNext, value, "LyricsNextLine");
		}
	}

	public bool IsLyricsStatus => string.IsNullOrEmpty(LyricsCurrentLine) && !string.IsNullOrEmpty(LyricsStatus);

	public bool IsLyricsInstrumentalBlock => string.Equals(LyricsCurrentLine, "♪", StringComparison.Ordinal);

	public bool CanSkipNext
	{
		get
		{
			return _canSkipNext;
		}
		private set
		{
			if (SetField(ref _canSkipNext, value, "CanSkipNext"))
			{
				OnPropertyChanged("CanGoNext");
				OnPropertyChanged("NextIconKind");
				OnPropertyChanged("PreviousIconKind");
			}
		}
	}

	public bool CanSkipPrevious
	{
		get
		{
			return _canSkipPrevious;
		}
		private set
		{
			if (SetField(ref _canSkipPrevious, value, "CanSkipPrevious"))
			{
				OnPropertyChanged("CanGoPrevious");
				OnPropertyChanged("NextIconKind");
				OnPropertyChanged("PreviousIconKind");
			}
		}
	}

	public bool CanSeek
	{
		get
		{
			return _canSeek;
		}
		private set
		{
			if (SetField(ref _canSeek, value, "CanSeek"))
			{
				OnPropertyChanged("CanGoNext");
				OnPropertyChanged("CanGoPrevious");
				OnPropertyChanged("NextIconKind");
				OnPropertyChanged("PreviousIconKind");
			}
		}
	}

	public bool CanGoNext => CanSkipNext || CanSeek;

	public bool CanGoPrevious => CanSkipPrevious || CanSeek;

	// Video always shows seek glyphs (SMTC often reports skip+seek together; icons
	// used to flicker to SkipNext when CanSeek briefly dropped while IsVideo stayed true).
	public TransportIconKind NextIconKind =>
		IsVideo || (!CanSkipNext && CanSeek)
			? TransportIconKind.SeekForward
			: TransportIconKind.SkipNext;

	public TransportIconKind PreviousIconKind =>
		IsVideo || (!CanSkipPrevious && CanSeek)
			? TransportIconKind.SeekBack
			: TransportIconKind.SkipPrevious;

	public bool CanTogglePlayback
	{
		get
		{
			return _canTogglePlayback;
		}
		private set
		{
			SetField(ref _canTogglePlayback, value, "CanTogglePlayback");
		}
	}

	public BitmapImage? Artwork
	{
		get
		{
			return _artwork;
		}
		private set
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
		private set
		{
			if (SetField(ref _appIcon, value, "AppIcon"))
			{
				NotifySourceSlotChanged();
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
				OnPropertyChanged("VolumePercent");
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

	public int VolumePercent => (int)Math.Round(Volume * 100f);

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
					CloseSideVolumeEditors();
					BounceVolumeHideTimer();
				}
				else
				{
					_volumeHideTimer.Stop();
				}
			}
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

	public double PeakCoverHeight => Math.Clamp((1.0 - PeakLevel) * 24.0, 0.0, 24.0);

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

	public event PropertyChangedEventHandler? PropertyChanged;

	public event EventHandler? ParkedLayoutChanged;

	public event EventHandler<PrimarySwapEventArgs>? PrimarySwapping;

	public event EventHandler<PlayPlayDemoteEventArgs>? PlayPlayDemoting;

	public event EventHandler<TrackSkipEventArgs>? TrackSkipPreparing;

	public event EventHandler<TrackSkipEventArgs>? TrackSkipping;

	public event EventHandler? TrackSkipCancelled;

	public event EventHandler? LyricsLineChanging;

	public event EventHandler? LyricsTrackRefreshing;

	public event EventHandler? LyricsSourceRestarting;

	/// <summary>Preference still on after yield; UI should wipe→enter lyrics (do not snap).</summary>
	public event EventHandler? LyricsRestoreRequested;

	public MediaViewModel()
	{
		//IL_022c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0231: Unknown result type (might be due to invalid IL or missing references)
		//IL_024b: Expected Obj, but got Unknown
		//IL_0264: Unknown result type (might be due to invalid IL or missing references)
		//IL_0269: Unknown result type (might be due to invalid IL or missing references)
		//IL_0283: Expected Obj, but got Unknown
		//IL_029c: Unknown result type (might be due to invalid IL or missing references)
		//IL_02a1: Unknown result type (might be due to invalid IL or missing references)
		//IL_02bb: Expected Obj, but got Unknown
		//IL_02d4: Unknown result type (might be due to invalid IL or missing references)
		//IL_02d9: Unknown result type (might be due to invalid IL or missing references)
		//IL_02f3: Expected Obj, but got Unknown
		//IL_030c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0311: Unknown result type (might be due to invalid IL or missing references)
		//IL_032b: Expected Obj, but got Unknown
		_media = new MediaSessionService();
		_volume = new AppVolumeService();
		_volumeWrite = new DeferredAppVolume(_volume);
		Discord = new DiscordViewModel(_volume);
		_lyricsModePreferred = LoadLyricsModePreference();
		_lyricsMode = _lyricsModePreferred;
		_media.Changed += OnMediaChanged;
		_media.TimelineChanged += OnTimelineChanged;
		PreviousCommand = new RelayCommand(async (object? _) =>
		{
			await GoPreviousAsync();
		}, (object? _) => CanGoPrevious);
		PlayPauseCommand = new RelayCommand(async (object? _) =>
		{
			if (IsVolumeEditorOpen)
			{
				IsVolumeEditorOpen = false;
			}
			CloseSideVolumeEditors();
			await _media.TogglePlayPauseAsync(_primarySessionKey);
		}, (object? _) => CanTogglePlayback);
		NextCommand = new RelayCommand(async (object? _) =>
		{
			await GoNextAsync();
		}, (object? _) => CanGoNext);
		ToggleMuteCommand = new RelayCommand((object? _) =>
		{
			CloseSideVolumeEditors();
			ToggleMute();
		}, (object? _) => CanControlVolume);
		ToggleVolumeCommand = new RelayCommand((object? _) =>
		{
			RefreshVolume();
			if (CanControlVolume)
			{
				IsVolumeEditorOpen = !IsVolumeEditorOpen;
			}
		}, (object? _) => CanControlVolume);
		_uiTicker = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(50.0)
		};
		_uiTicker.Tick += (object? _, EventArgs _) =>
		{
			TickProgress();
		};
		_volumeTicker = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(33.0)
		};
		_volumeTicker.Tick += (object? _, EventArgs _) =>
		{
			RefreshVolume();
		};
		_volumeHideTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(2.5)
		};
		_volumeHideTimer.Tick += (object? _, EventArgs _) =>
		{
			_volumeHideTimer.Stop();
			IsVolumeEditorOpen = false;
		};
		_parkedWatchdog = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(400.0)
		};
		_parkedWatchdog.Tick += (object? _, EventArgs _) =>
		{
			OnParkedWatchdog();
		};
		_demoteDelayTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(1000.0)
		};
		_demoteDelayTimer.Tick += (object? _, EventArgs _) =>
		{
			OnDemoteDelayElapsed();
		};
	}

	public double ComputeParkedCompositeWidth(double? parkedMeasuredWidth)
	{
		if (!parkedMeasuredWidth.HasValue || parkedMeasuredWidth < 1.0)
		{
			return SoloWidgetWidth;
		}
		// v0.2.0: solo − pause trim + chip + divider
		return SoloWidgetWidth - PausePlayTrim + parkedMeasuredWidth.Value + PausePlayDividerChrome;
	}

	public double ComputePlayPlayCompositeWidth(double parkedMeasuredWidth)
	{
		// v0.2.0: solo − pause trim − play/play trim + chip + divider
		return SoloWidgetWidth - PausePlayTrim - PlayPlayExtraTrim
			+ Math.Max(0.0, parkedMeasuredWidth) + PausePlayDividerChrome;
	}

	public void ApplyParkedCompositeWidth(double? parkedMeasuredWidth)
	{
		if (IsPlayPlay)
		{
			return;
		}
		if (!parkedMeasuredWidth.HasValue || parkedMeasuredWidth < 1.0 || !ShowParkedRail)
		{
			if (!_lyricsShellLocked)
			{
				DesiredWidgetWidth = LyricsShellWidth();
			}
		}
		else
		{
			DesiredWidgetWidth = ComputeParkedCompositeWidth(parkedMeasuredWidth);
		}
	}

	public void ApplyPlayPlayCompositeWidth(double parkedMeasuredWidth)
	{
		if (!(parkedMeasuredWidth < 1.0))
		{
			DesiredWidgetWidth = ComputePlayPlayCompositeWidth(parkedMeasuredWidth);
		}
	}

	private void NotifySourceSlotChanged()
	{
		if (_suppressWidgetStateNotify)
		{
			return;
		}
		OnPropertyChanged("IsPlayPlay");
		OnPropertyChanged("ShowPairAppIcon");
		OnPropertyChanged("AppIconVisibility");
		OnPropertyChanged("SourceLabelVisibility");
		OnPropertyChanged(nameof(PresentationState));
	}

	private void NotifyPresentationState()
	{
		if (!_suppressWidgetStateNotify)
		{
			OnPropertyChanged(nameof(PresentationState));
		}
	}

	public void CompleteParkedDismiss()
	{
		if (_parkedDismissPending || SideSessions.Count != 0)
		{
			_parkedDismissPending = false;
			SideSessions.Clear();
			UpdateParkedWatchdog();
		}
	}

	public void LockLyricsShell(bool locked, bool applyWidth = true)
	{
		_lyricsShellLocked = locked;
		if (!locked & applyWidth)
		{
			DesiredWidgetWidth = LyricsShellWidth();
		}
	}

	public void PublishWidgetWidth(double width)
	{
		if (!(width < 1.0))
		{
			DesiredWidgetWidth = width;
		}
	}

	private void RefreshLyricsDisplayCurrent()
	{
		string text = (string.IsNullOrEmpty(_lyricsCurrent) ? _lyricsStatus : _lyricsCurrent);
		SetField(value: (!string.IsNullOrEmpty(text) && !string.Equals(text, "♪", StringComparison.Ordinal)) ? LyricsTextBalance.Balance(text, 200.0, 9.0) : text, field: ref _lyricsDisplayCurrent, name: "LyricsDisplayCurrent");
	}

	public async Task SetLyricsModeAsync(bool enabled)
	{
		if (IsLyricsMode == enabled)
		{
			return;
		}
		IsLyricsMode = enabled;
		// Disabling keeps the last line on screen so it can slide into the divider frozen.
		ResetLyricsSessionState(clearDisplay: enabled);
		if (enabled)
		{
			CancelDemoteDelay();
			_demoteCommitPending = false;
			_forcePrimaryKey = null;
			_forceParkedSideKey = null;
			await RefreshAsync(full: true);
			// Video never searches LRC — keep status ready for the notice rail.
			if (IsVideo)
			{
				CancelLyricsFetch();
				ShowVideoNoLyricsStatus();
			}
			return;
		}
		if (!_lyricsShellLocked)
		{
			DesiredWidgetWidth = 310.0;
		}
		await RefreshAsync(full: true);
	}

	private void ResetLyricsSessionState(bool clearDisplay)
	{
		CancelLyricsFetch();
		_lyricsDeferDisplay = false;
		_lyricsFreezeScrub = false;
		_pendingLyricsApply = null;
		_lyricsLines = Array.Empty<LyricLine>();
		_lyricsIndex = -1;
		_lyricsInGap = false;
		_lyricsTrackKey = null;
		_lyricsFetchedWithDuration = TimeSpan.Zero;
		_lyricsLastPosition = TimeSpan.Zero;
		if (clearDisplay)
		{
			LyricsCurrentLine = string.Empty;
			LyricsNextLine = string.Empty;
			LyricsStatus = string.Empty;
		}
	}

	public void RequestLyricsFetch()
	{
		QueueLyricsFetchIfNeeded();
	}

	public void CommitDeferredLyricsDisplay()
	{
		_lyricsDeferDisplay = false;
		_lyricsFreezeScrub = false;
		Action pendingLyricsApply = _pendingLyricsApply;
		_pendingLyricsApply = null;
		_suppressLyricsLineAnim = true;
		try
		{
			pendingLyricsApply?.Invoke();
		}
		finally
		{
			_suppressLyricsLineAnim = false;
		}
	}

	private async Task CommitDeferredLyricsSoonAsync(string trackKey)
	{
		await Task.Delay(600).ConfigureAwait(true);
		if (_disposed || !_lyricsDeferDisplay || _pendingLyricsApply == null)
		{
			return;
		}
		if (!string.Equals(trackKey, _lyricsTrackKey, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		CommitDeferredLyricsDisplay();
	}

	public async Task WaitForLyricsReadyAsync()
	{
		if (!_lyricsMode || _disposed || IsVideo || MediaKindHelper.IsKnownVideoAppId(AppId))
		{
			return;
		}
		for (int i = 0; i < 40; i++)
		{
			if (!HasSession)
			{
				break;
			}
			if (_disposed)
			{
				break;
			}
			if (HasStableLyricsMeta())
			{
				break;
			}
			await Task.Delay(100).ConfigureAwait(continueOnCapturedContext: true);
		}
		if (!HasSession || _disposed || IsPlaceholderTitle(Title) || string.IsNullOrWhiteSpace(Artist))
		{
			return;
		}
		for (int j = 0; j < 50; j++)
		{
			if (!HasSession)
			{
				break;
			}
			if (_disposed)
			{
				break;
			}
			if (IsPlaceholderTitle(Title) || string.IsNullOrWhiteSpace(Artist))
			{
				await Task.Delay(100).ConfigureAwait(continueOnCapturedContext: true);
				continue;
			}
			string wantKey = BuildTrackKey(Title, Artist);
			QueueLyricsFetchIfNeeded();
			TaskCompletionSource ready = _lyricsReadyTcs;
			if (ready == null)
			{
				if (!_lyricsLoading && string.Equals(_lyricsTrackKey, wantKey, StringComparison.OrdinalIgnoreCase) && !NeedsLyricsDurationRefetch() && HasTerminalLyricsState())
				{
					break;
				}
				if (!_lyricsLoading && !HasTerminalLyricsState())
				{
					_lyricsTrackKey = null;
					_lyricsFetchedWithDuration = TimeSpan.Zero;
				}
				await Task.Delay(50).ConfigureAwait(continueOnCapturedContext: true);
				continue;
			}
			await ready.Task.ConfigureAwait(continueOnCapturedContext: true);
			if (!_lyricsLoading && string.Equals(_lyricsTrackKey, wantKey, StringComparison.OrdinalIgnoreCase) && string.Equals(wantKey, BuildTrackKey(Title, Artist), StringComparison.OrdinalIgnoreCase) && !NeedsLyricsDurationRefetch() && HasTerminalLyricsState())
			{
				if (!(_lyricsFetchedWithDuration <= TimeSpan.FromSeconds(5.0)) || !(_duration <= TimeSpan.FromSeconds(5.0)) || j >= 35)
				{
					break;
				}
				await Task.Delay(100).ConfigureAwait(continueOnCapturedContext: true);
			}
		}
	}

	private bool HasTerminalLyricsState()
	{
		return _lyricsLines.Count > 0 || IsLyricsInstrumentalBlock || IsLyricsStatus;
	}

	private static bool IsPlaceholderTitle(string? title)
	{
		return string.IsNullOrWhiteSpace(title) || string.Equals(title.Trim(), "Без названия", StringComparison.Ordinal);
	}

	private bool HasStableLyricsMeta()
	{
		return !IsPlaceholderTitle(Title) && !string.IsNullOrWhiteSpace(Artist) && _duration > TimeSpan.FromSeconds(5.0);
	}

	private bool NeedsLyricsDurationRefetch()
	{
		return _lyricsTrackKey != null && _lyricsFetchedWithDuration <= TimeSpan.FromSeconds(5.0) && _duration > TimeSpan.FromSeconds(5.0);
	}

	private double LyricsShellWidth()
	{
		// Lyrics / video-notice rail always needs the full play+play composite (text chip + divider).
		double result = _lyricsMode ? LyricsFullShellWidth : 310.0;
		return result;
	}

	public void ToggleMute()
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

	public DiscordViewModel Discord { get; }

	public async Task InitializeAsync()
	{
		await _media.StartAsync();
		await RefreshAsync(full: true);
		_uiTicker.Start();
		_volumeTicker.Start();
		// Peak meters / SMTC status can lag just after attach — re-sample a few times
		// so already-playing apps appear without requiring a pause/play toggle.
		_ = WarmStartSessionDiscoveryAsync();
		await Discord.InitializeAsync();
	}

	private async Task WarmStartSessionDiscoveryAsync()
	{
		for (int i = 0; i < 5 && !_disposed; i++)
		{
			await Task.Delay(250).ConfigureAwait(true);
			if (_disposed)
			{
				return;
			}
			await RefreshAsync(full: true);
			if (HasSession)
			{
				// Keep sampling briefly so a second audible app can join as pause/play.
				if (i >= 2)
				{
					return;
				}
			}
		}
	}

	public void RefreshVolume()
	{
		if (_disposed || string.IsNullOrWhiteSpace(AppId))
		{
			CanControlVolume = false;
			PeakLevel = 0.0;
			return;
		}
		// Skip WASAPI reads while the user is dragging — keeps the thumb sticky.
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
		foreach (SideSessionViewModel sideSession in SideSessions)
		{
			sideSession.RefreshVolume();
		}
	}

	private void CloseSideVolumeEditors()
	{
		foreach (SideSessionViewModel sideSession in SideSessions)
		{
			sideSession.CloseVolumeEditor();
		}
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			_uiTicker.Stop();
			_volumeTicker.Stop();
			_volumeHideTimer.Stop();
			_parkedWatchdog.Stop();
			CancelDemoteDelay();
			CancelLyricsFetch();
			try
			{
				_lyricsPrefetchCts?.Cancel();
			}
			catch
			{
			}
			_lyricsPrefetchCts?.Dispose();
			_lyricsPrefetchCts = null;
			_media.Changed -= OnMediaChanged;
			_media.TimelineChanged -= OnTimelineChanged;
			Discord.Dispose();
			_media.Dispose();
			_volumeWrite.Dispose();
			_volume.Dispose();
			_lyrics.Dispose();
			_refreshLock.Dispose();
		}
	}

	private void BounceVolumeHideTimer()
	{
		_volumeHideTimer.Stop();
		_volumeHideTimer.Start();
	}

	private void OnMediaChanged(object? sender, EventArgs e)
	{
		Application current = Application.Current;
		Dispatcher val = ((current != null) ? ((DispatcherObject)current).Dispatcher : null);
		if (val != null)
		{
			val.InvokeAsync<Task>((Func<Task>)(async () =>
			{
				await RefreshAsync(full: true);
			}));
		}
	}

	private void OnTimelineChanged(object? sender, EventArgs e)
	{
		Application current = Application.Current;
		Dispatcher val = ((current != null) ? ((DispatcherObject)current).Dispatcher : null);
		if (val != null)
		{
			val.InvokeAsync<Task>((Func<Task>)(async () =>
			{
				await RefreshAsync(full: false);
			}));
		}
	}

	private async Task RefreshAsync(bool full, bool waitForLock = false)
	{
		if (_disposed)
		{
			return;
		}
		if (waitForLock)
		{
			await _refreshLock.WaitAsync();
		}
		else if (!(await _refreshLock.WaitAsync(0)))
		{
			int num;
			if (!full)
			{
				int? pendingTrackSkipDir = _pendingTrackSkipDir;
				num = (pendingTrackSkipDir.HasValue ? 1 : 0);
			}
			else
			{
				num = 1;
			}
			if (num != 0)
			{
				_refreshNeedsFull = true;
			}
			return;
		}
		try
		{
			do
			{
				bool useFull = full || _refreshNeedsFull;
				_refreshNeedsFull = false;
				IReadOnlyList<MediaSessionSnapshot> readOnlyList = ((!useFull) ? _media.CaptureAll() : (await _media.CaptureAllFullAsync()));
				IReadOnlyList<MediaSessionSnapshot> snapshots = readOnlyList;
				await ApplyAllOnUiAsync(snapshots, !useFull);
				full = false;
			}
			while (_refreshNeedsFull && !_disposed);
		}
		finally
		{
			_refreshLock.Release();
		}
	}

	private Task ApplyAllOnUiAsync(IReadOnlyList<MediaSessionSnapshot> snapshots, bool keepArtwork)
	{
		Application current = Application.Current;
		Dispatcher val = ((current != null) ? ((DispatcherObject)current).Dispatcher : null);
		if (val == null || val.CheckAccess())
		{
			ApplyAll(snapshots, keepArtwork);
			return Task.CompletedTask;
		}
		return val.InvokeAsync((Action)(() =>
		{
			ApplyAll(snapshots, keepArtwork);
		})).Task;
	}

	private void ApplyAll(IReadOnlyList<MediaSessionSnapshot> snapshots, bool keepArtwork)
	{
		if (snapshots.Count == 0)
		{
			if (!ShouldHoldEmptySessions())
			{
				ClearAllSessions();
			}
			return;
		}
		foreach (MediaSessionSnapshot snapshot in snapshots)
		{
			if (snapshot.Artwork != null)
			{
				_artworkCache[snapshot.SessionKey] = snapshot.Artwork;
			}
			if (!string.IsNullOrWhiteSpace(snapshot.Title) || !string.IsNullOrWhiteSpace(snapshot.Artist))
			{
				_metaCache[snapshot.SessionKey] = (snapshot.Title, snapshot.Artist);
			}
		}
		List<MediaSessionSnapshot> list = (from s in StabilizeTransientMedia(snapshots).Select(Enrich)
			where s.HasSession && s.IsParkable
			select s).ToList();
		if (list.Count == 0)
		{
			MediaSessionSnapshot mediaSessionSnapshot = TryHoldStickyMediaSession();
			if (mediaSessionSnapshot == null)
			{
				if (!ShouldHoldEmptySessions())
				{
					ClearAllSessions();
				}
				return;
			}
			list.Add(Enrich(mediaSessionSnapshot));
		}
		_emptySessionsGraceUntil = null;
		List<MediaSessionSnapshot> list2 = list.Where((MediaSessionSnapshot s) => s.IsPlaying).ToList();
		List<MediaSessionSnapshot> list3 = ((list2.Count >= 2 || IsPlayPlay || ShowParkedRail) ? list2 : list.Where(IsEffectivelyPlaying).ToList());
		if (_demoteCommitPending)
		{
			if (list3.Count < 2)
			{
				MediaSessionSnapshot mediaSessionSnapshot2 = PickPrimary(list, list3, _media.FocusedKey);
				if (mediaSessionSnapshot2 != null)
				{
					_pendingDemotePrimary = mediaSessionSnapshot2;
					_pendingDemoteParked = BuildSideList(list, mediaSessionSnapshot2.SessionKey, null);
					_pendingDemoteKeepArtwork = keepArtwork;
				}
				return;
			}
			CancelDemoteDelay();
			_demoteCommitPending = false;
			_pendingDemotePrimary = null;
			_pendingDemoteParked = null;
		}
		string focusedKey = _media.FocusedKey;
		MediaSessionSnapshot mediaSessionSnapshot3 = PickPrimary(list, list3, focusedKey);
		if (mediaSessionSnapshot3 == null)
		{
			CancelDemoteDelay();
			if (!ShouldHoldEmptySessions())
			{
				ClearAllSessions();
			}
			return;
		}
		bool playingMusic = list2.Any(static s => !s.IsVideo);
		if (_lyricsRestorePending && (!_lyricsModePreferred || !playingMusic))
		{
			_lyricsRestorePending = false;
		}
		// Preference still on after a temporary yield → UI wipe→enter (keep pair layout until then).
		if (!_lyricsMode && _lyricsModePreferred && playingMusic)
		{
			if (!_lyricsRestorePending)
			{
				_lyricsRestorePending = true;
				LyricsRestoreRequested?.Invoke(this, EventArgs.Empty);
			}
		}
		if (_lyricsMode)
		{
			// Yield only when we were already on music lyrics and music stopped while
			// something else plays. Enabling lyrics on a video primary must stay in
			// lyrics mode so UI can collapse the pause chip → "no text" → restore.
			bool previousPrimaryWasMusic = HasSession && !IsVideo;
			if (!playingMusic && list2.Count > 0 && previousPrimaryWasMusic)
			{
				ResetLyricsSessionState(clearDisplay: true);
				SetLyricsModeCore(enabled: false, persist: false);
				CancelDemoteDelay();
				_demoteCommitPending = false;
				_forcePrimaryKey = null;
				_forceParkedSideKey = null;
				if (!_lyricsShellLocked)
				{
					DesiredWidgetWidth = SoloWidgetWidth;
				}
				mediaSessionSnapshot3 = PickPrimary(list, list2, focusedKey) ?? mediaSessionSnapshot3;
				// Fall through to pair/solo layout below.
			}
			else
			{
				CancelDemoteDelay();
				_demoteCommitPending = false;
				_forcePrimaryKey = null;
				_forceParkedSideKey = null;
				string previousKey = _primarySessionKey;
				bool flag = HasSession && !string.IsNullOrEmpty(previousKey) && list.All((MediaSessionSnapshot s) => !string.Equals(s.SessionKey, previousKey, StringComparison.OrdinalIgnoreCase));
				// No playing music + playing video → keep video primary for the notice
				// (do not sticky PickLyricsPrimary onto paused music).
				if (!playingMusic && list2.Count > 0)
				{
					mediaSessionSnapshot3 = PickPrimary(list, list2, focusedKey) ?? mediaSessionSnapshot3;
				}
				else
				{
					mediaSessionSnapshot3 = PickLyricsPrimary(list, list3, focusedKey) ?? mediaSessionSnapshot3;
				}
				if (_lyricsSourceRestartPending)
				{
					_pendingLyricsRestartPrimary = mediaSessionSnapshot3;
					_pendingLyricsRestartKeepArtwork = keepArtwork;
					return;
				}
				if (flag)
				{
					_lyricsSourceRestartPending = true;
					_pendingLyricsRestartPrimary = mediaSessionSnapshot3;
					_pendingLyricsRestartKeepArtwork = keepArtwork;
					LyricsSourceRestarting?.Invoke(this, EventArgs.Empty);
					return;
				}
				RaiseSwapIfNeeded(mediaSessionSnapshot3.SessionKey);
				if (!_lyricsShellLocked)
				{
					DesiredWidgetWidth = LyricsShellWidth();
				}
				RequestParkedDismiss();
				bool sameLyricsPrimary = string.Equals(
					_primarySessionKey,
					mediaSessionSnapshot3.SessionKey,
					StringComparison.OrdinalIgnoreCase);
				_primarySessionKey = mediaSessionSnapshot3.SessionKey;
				_media.Focus(mediaSessionSnapshot3.SessionKey);
				ApplyPrimary(mediaSessionSnapshot3, keepArtwork);
				if (IsVideo)
				{
					CancelLyricsFetch();
				}
				else if (!sameLyricsPrimary
				         || !string.Equals(_lyricsTrackKey, BuildTrackKey(Title, Artist), StringComparison.OrdinalIgnoreCase)
				         || NeedsLyricsDurationRefetch()
				         || _lyricsLines.Count == 0)
				{
					// Closing a non-lyrics app must not wipe/refetch the current line.
					QueueLyricsFetchIfNeeded();
				}
				return;
			}
		}
		if (list3.Count >= 2)
		{
			CancelDemoteDelay();
			bool forceStickyPrimary = !string.IsNullOrEmpty(_forcePrimaryKey) || !string.IsNullOrEmpty(_forceParkedSideKey);
			string parkedSideKey = (ShowParkedRail ? PickParkedSideKey(list3) : null);
			PairPlan plan = PairLayoutPlanner.Plan(list3, _primarySessionKey, parkedSideKey, forceStickyPrimary);
			_forcePrimaryKey = null;
			RaiseSwapIfNeeded(plan.Primary.SessionKey);
			mediaSessionSnapshot3 = ApplyPairPlan(plan, list);
		}
		else
		{
			bool flag2 = IsPlayPlay || _demoteDelayArmed;
			List<MediaSessionSnapshot> list4 = mediaSessionSnapshot3.IsPlaying
				? BuildSideList(list, mediaSessionSnapshot3.SessionKey, null)
				: new List<MediaSessionSnapshot>();
			if (list4.Count > 0)
			{
				if (flag2)
				{
					HoldPlayPlayDuringDemoteDelay(list, mediaSessionSnapshot3, list4, keepArtwork);
					return;
				}
				RaiseSwapIfNeeded(mediaSessionSnapshot3.SessionKey);
				_parkedDismissPending = false;
				SyncCollection(SideSessions, list4, freezeTransportIcons: true);
				ShowParkedRail = true;
				UpdateParkedWatchdog();
			}
			else
			{
				CancelDemoteDelay();
				if (!flag2)
				{
					RaiseSwapIfNeeded(mediaSessionSnapshot3.SessionKey);
				}
				DesiredWidgetWidth = 310.0;
				RequestParkedDismiss();
			}
		}
		_primarySessionKey = mediaSessionSnapshot3.SessionKey;
		_media.Focus(mediaSessionSnapshot3.SessionKey);
		ApplyPrimary(mediaSessionSnapshot3, keepArtwork);
	}

	private void HoldPlayPlayDuringDemoteDelay(List<MediaSessionSnapshot> enriched, MediaSessionSnapshot primary, List<MediaSessionSnapshot> parked, bool keepArtwork)
	{
		if (!_demoteDelayArmed)
		{
			_demoteDelayArmed = true;
			_demoteDelayFromPrimary = _displayedPrimaryKey;
			_demoteDelayFromExpanded = SideSessions.FirstOrDefault((SideSessionViewModel s) => s.ShowExpandedMeta)?.SessionKey;
			// Keep play+play PresentationState during the delay. Applying the sticky paused
			// primary with IsPlaying=false collapses Plan() to Single; that snap shrinks the
			// shell to SoloWidth while the left chip is still open and leaves playing content
			// parked on the left with an empty primary.
			_freezeTransportChrome = true;
			_demoteDelayTimer.Stop();
			_demoteDelayTimer.Start();
		}
		_pendingDemoteKeepArtwork = keepArtwork;
		// Prefer a playing pending primary; don't let a paused SMTC flicker replace it.
		if (_pendingDemotePrimary == null
		    || (primary.IsPlaying && (primary.SessionKey == _pendingDemotePrimary.SessionKey || !_pendingDemotePrimary.IsPlaying)))
		{
			_pendingDemotePrimary = primary;
			_pendingDemoteParked = parked;
		}
		else if (_pendingDemotePrimary.IsPlaying)
		{
			_pendingDemoteParked = BuildSideList(enriched, _pendingDemotePrimary.SessionKey, null);
		}
		else
		{
			_pendingDemotePrimary = primary;
			_pendingDemoteParked = parked;
		}
		string holdPrimaryKey = _demoteDelayFromPrimary ?? _displayedPrimaryKey;
		MediaSessionSnapshot mediaSessionSnapshot = ((!string.IsNullOrEmpty(holdPrimaryKey)) ? enriched.FirstOrDefault((MediaSessionSnapshot s) => s.SessionKey == holdPrimaryKey) : null) ?? primary;
		string holdExpandedKey = _demoteDelayFromExpanded ?? SideSessions.FirstOrDefault((SideSessionViewModel s) => s.ShowExpandedMeta)?.SessionKey;
		MediaSessionSnapshot mediaSessionSnapshot2 = ((holdExpandedKey == null) ? null : enriched.FirstOrDefault((MediaSessionSnapshot s) => s.SessionKey == holdExpandedKey));
		_parkedDismissPending = false;
		// Suppress PresentationState while holding — mid-hold Single snaps overwrite Demote.
		_suppressWidgetStateNotify = true;
		try
		{
			SyncCollection(SideSessions, BuildSideList(enriched, mediaSessionSnapshot.SessionKey, mediaSessionSnapshot2), freezeTransportIcons: true, mediaSessionSnapshot2?.SessionKey);
			ShowParkedRail = true;
			UpdateParkedWatchdog();
			_primarySessionKey = mediaSessionSnapshot.SessionKey;
			_media.Focus(mediaSessionSnapshot.SessionKey);
			ApplyPrimary(mediaSessionSnapshot, keepArtwork);
			// Belt-and-suspenders: frozen chrome should already keep this true.
			if (!IsPlaying)
			{
				IsPlaying = true;
			}
		}
		finally
		{
			_suppressWidgetStateNotify = false;
		}
	}

	private void OnDemoteDelayElapsed()
	{
		_demoteDelayTimer.Stop();
		if (!_disposed && _demoteDelayArmed)
		{
			_demoteDelayArmed = false;
			if (_pendingDemotePrimary == null || _pendingDemoteParked == null)
			{
				CancelDemoteDelay();
				return;
			}
			_demoteCommitPending = true;
			PlayPlayDemoting?.Invoke(this, new PlayPlayDemoteEventArgs(_demoteDelayFromPrimary ?? _displayedPrimaryKey, _pendingDemotePrimary.SessionKey, _demoteDelayFromExpanded));
		}
	}

	private void CancelDemoteDelay()
	{
		_demoteDelayTimer.Stop();
		_demoteDelayArmed = false;
		_demoteDelayFromPrimary = null;
		_demoteDelayFromExpanded = null;
		if (!_demoteCommitPending)
		{
			_pendingDemotePrimary = null;
			_pendingDemoteParked = null;
		}
	}

	public void CommitDemoteLayout()
	{
		if (!_demoteCommitPending || _pendingDemotePrimary == null || _pendingDemoteParked == null)
		{
			_demoteCommitPending = false;
			_pendingDemotePrimary = null;
			_pendingDemoteParked = null;
			return;
		}
		ResolveDemotePair(_pendingDemotePrimary, _pendingDemoteParked, out MediaSessionSnapshot pendingDemotePrimary, out MediaSessionSnapshot? side);
		List<MediaSessionSnapshot> pendingDemoteParked = side == null
			? new List<MediaSessionSnapshot>()
			: new List<MediaSessionSnapshot> { side };
		_demoteCommitPending = false;
		_pendingDemotePrimary = null;
		_pendingDemoteParked = null;
		_parkedDismissPending = false;
		// Primary first, then side. SyncCollection-before-ApplyPrimary left both chips on the
		// paused session for a frame (pause+pause) when demote swaps who is primary.
		// Suppress all PresentationState / pair notifies until SnapBlockLayout finishes
		// (caller ends suppress via EndDemoteCommitNotify).
		_suppressWidgetStateNotify = true;
		// Hold froze transport on the sticky primary — take the demote target's glyph/art.
		_freezeTransportChrome = false;
		// Prefer art already shown on the left chip for the session we promote.
		BitmapImage? promoteArt = SideSessions
			.FirstOrDefault(s => string.Equals(s.SessionKey, pendingDemotePrimary.SessionKey, StringComparison.Ordinal))
			?.Artwork;
		_primarySessionKey = pendingDemotePrimary.SessionKey;
		_media.Focus(pendingDemotePrimary.SessionKey);
		// keepArtwork=false: role swap must adopt the new primary's identity, not the sticky pause.
		ApplyPrimary(pendingDemotePrimary, keepArtwork: false);
		if (Artwork == null && promoteArt != null)
		{
			Artwork = promoteArt;
		}
		// Demote-with-side always means the right chip is the playing one for chrome.
		if (pendingDemoteParked.Count > 0 && !IsPlaying)
		{
			IsPlaying = true;
		}
		SyncCollection(SideSessions, pendingDemoteParked, freezeTransportIcons: true);
		ShowParkedRail = true;
		UpdateParkedWatchdog();
		// Collapse expand before the next layout pass so we don't paint play+play chrome
		// on the paused side while SnapBlockLayout is still queued.
		foreach (SideSessionViewModel s in SideSessions)
		{
			s.ExpandProgress = 0.0;
			s.MetaRailWidth = 0.0;
		}
		_demoteDelayFromPrimary = null;
		_demoteDelayFromExpanded = null;
	}

	public void EndDemoteCommitNotify()
	{
		if (_suppressWidgetStateNotify)
		{
			_suppressWidgetStateNotify = false;
			NotifySourceSlotChanged();
		}
	}

	/// <summary>
	/// SMTC can briefly report the playing session as paused while demote is armed.
	/// Keep the still-playing session on the right so Plan() does not collapse to Single
	/// (which painted pause+pause, then corrected to paused+play).
	/// </summary>
	private void ResolveDemotePair(
		MediaSessionSnapshot primary,
		List<MediaSessionSnapshot>? parked,
		out MediaSessionSnapshot resolvedPrimary,
		out MediaSessionSnapshot? resolvedSide)
	{
		resolvedPrimary = primary;
		resolvedSide = parked?.FirstOrDefault();
		if (resolvedSide == null)
		{
			return;
		}
		if (!resolvedPrimary.IsPlaying && resolvedSide.IsPlaying)
		{
			resolvedPrimary = resolvedSide;
			resolvedSide = primary;
			return;
		}
		// Both paused (SMTC flicker): promote the session that was the expanded left chip.
		string? expanded = _demoteDelayFromExpanded;
		if (!resolvedPrimary.IsPlaying
		    && !string.IsNullOrEmpty(expanded)
		    && string.Equals(resolvedSide.SessionKey, expanded, StringComparison.Ordinal)
		    && !string.Equals(resolvedPrimary.SessionKey, expanded, StringComparison.Ordinal))
		{
			resolvedPrimary = resolvedSide;
			resolvedSide = primary;
		}
	}

	private bool ShouldHoldEmptySessions()
	{
		if (!HasSession && SideSessions.Count == 0)
		{
			return false;
		}
		int num = ((_lastPrimaryWasVideo || MediaKindHelper.IsTransientMediaAppId(AppId)) ? 2200 : 900);
		DateTimeOffset valueOrDefault = _emptySessionsGraceUntil.GetValueOrDefault();
		if (!_emptySessionsGraceUntil.HasValue)
		{
			valueOrDefault = DateTimeOffset.UtcNow.AddMilliseconds(num);
			_emptySessionsGraceUntil = valueOrDefault;
		}
		return DateTimeOffset.UtcNow < _emptySessionsGraceUntil.Value;
	}

	private List<MediaSessionSnapshot> StabilizeTransientMedia(IReadOnlyList<MediaSessionSnapshot> snapshots)
	{
		DateTimeOffset utcNow = DateTimeOffset.UtcNow;
		List<MediaSessionSnapshot> list = new List<MediaSessionSnapshot>(snapshots.Count);
		foreach (MediaSessionSnapshot snapshot in snapshots)
		{
			if (snapshot.HasSession)
			{
				if (snapshot.IsParkable)
				{
					TouchStickyMedia(snapshot);
					// SMTC may still say Paused right after our restart while WASAPI is Active.
					list.Add(snapshot.IsPlaying || !IsAudibleApp(snapshot.AppId)
						? snapshot
						: CloneAsAudiblePlaying(snapshot));
				}
				else if (IsAudibleApp(snapshot.AppId))
				{
					// Opened/Stopped/Changing but currently rendering audio → treat as playing.
					MediaSessionSnapshot audible = CloneAsAudiblePlaying(snapshot);
					TouchStickyMedia(audible);
					list.Add(audible);
				}
				else if (MediaKindHelper.IsTransientMediaAppId(snapshot.AppId) && _volume.IsAppRunning(snapshot.AppId) && IsStickyMediaActive(snapshot.AppId, utcNow))
				{
					list.Add(CloneAsStickyParkable(snapshot));
				}
			}
		}
		return list;
	}

	private void TouchStickyMedia(MediaSessionSnapshot snap)
	{
		if (MediaKindHelper.IsTransientMediaAppId(snap.AppId))
		{
			_stickyMediaAppId = snap.AppId;
			_stickyMediaSessionKey = snap.SessionKey;
			_stickyMediaUntil = DateTimeOffset.UtcNow.AddMilliseconds(2000.0);
			_stickyMediaWasPlaying = snap.IsPlaying;
		}
	}

	private bool IsStickyMediaActive(string? appId, DateTimeOffset now)
	{
		return !string.IsNullOrWhiteSpace(appId) && string.Equals(_stickyMediaAppId, appId, StringComparison.OrdinalIgnoreCase) && now < _stickyMediaUntil;
	}

	private MediaSessionSnapshot? TryHoldStickyMediaSession()
	{
		DateTimeOffset utcNow = DateTimeOffset.UtcNow;
		if (string.IsNullOrWhiteSpace(_stickyMediaAppId) || utcNow >= _stickyMediaUntil || !_volume.IsAppRunning(_stickyMediaAppId))
		{
			return null;
		}
		string text = _stickyMediaSessionKey ?? _stickyMediaAppId;
		_metaCache.TryGetValue(text, out (string, string) value);
		if (string.IsNullOrWhiteSpace(value.Item1) && !string.IsNullOrWhiteSpace(_primarySessionKey) && string.Equals(AppId, _stickyMediaAppId, StringComparison.OrdinalIgnoreCase))
		{
			value = (Title, Artist);
		}
		_artworkCache.TryGetValue(text, out BitmapImage value2);
		if (value2 == null)
		{
			value2 = Artwork;
		}
		return new MediaSessionSnapshot
		{
			HasSession = true,
			SessionKey = text,
			AppId = _stickyMediaAppId,
			Title = (value.Item1 ?? Title),
			Artist = (value.Item2 ?? Artist),
			IsPlaying = _stickyMediaWasPlaying,
			IsParkable = true,
			CanPlay = true,
			CanPause = _stickyMediaWasPlaying,
			CanSkipNext = CanSkipNext,
			CanSkipPrevious = CanSkipPrevious,
			CanSeek = CanSeek,
			IsVideo = true,
			Position = EstimatePosition(),
			Duration = _duration,
			TimelineEnd = _duration,
			TimelineMaxSeek = _duration,
			Artwork = value2
		};
	}

	private MediaSessionSnapshot CloneAsStickyParkable(MediaSessionSnapshot snap)
	{
		return new MediaSessionSnapshot
		{
			HasSession = true,
			SessionKey = snap.SessionKey,
			AppId = snap.AppId,
			Title = snap.Title,
			Artist = snap.Artist,
			IsPlaying = _stickyMediaWasPlaying,
			IsParkable = true,
			CanPlay = true,
			CanPause = (snap.CanPause || _stickyMediaWasPlaying),
			CanSkipNext = snap.CanSkipNext,
			CanSkipPrevious = snap.CanSkipPrevious,
			CanSeek = snap.CanSeek,
			IsVideo = true,
			Position = snap.Position,
			Duration = snap.Duration,
			TimelineEnd = snap.TimelineEnd,
			TimelineMaxSeek = snap.TimelineMaxSeek,
			Artwork = snap.Artwork
		};
	}

	private MediaSessionSnapshot CloneAsAudiblePlaying(MediaSessionSnapshot snap)
	{
		return new MediaSessionSnapshot
		{
			HasSession = true,
			SessionKey = snap.SessionKey,
			AppId = snap.AppId,
			Title = snap.Title,
			Artist = snap.Artist,
			IsPlaying = true,
			IsParkable = true,
			CanPlay = snap.CanPlay,
			CanPause = true,
			CanSkipNext = snap.CanSkipNext,
			CanSkipPrevious = snap.CanSkipPrevious,
			CanSeek = snap.CanSeek,
			IsVideo = snap.IsVideo,
			Position = snap.Position,
			Duration = snap.Duration,
			TimelineEnd = snap.TimelineEnd,
			TimelineMaxSeek = snap.TimelineMaxSeek,
			Artwork = snap.Artwork
		};
	}

	private bool IsAudibleApp(string? appId)
	{
		if (string.IsNullOrWhiteSpace(appId))
		{
			return false;
		}
		return _volume.GetState(appId).IsAudible;
	}

	public void CommitLyricsSourceRestart()
	{
		if (!_lyricsSourceRestartPending || _pendingLyricsRestartPrimary == null)
		{
			_lyricsSourceRestartPending = false;
			_pendingLyricsRestartPrimary = null;
			return;
		}
		MediaSessionSnapshot pendingLyricsRestartPrimary = _pendingLyricsRestartPrimary;
		bool pendingLyricsRestartKeepArtwork = _pendingLyricsRestartKeepArtwork;
		_lyricsSourceRestartPending = false;
		_pendingLyricsRestartPrimary = null;
		CancelDemoteDelay();
		_demoteCommitPending = false;
		_forcePrimaryKey = null;
		_forceParkedSideKey = null;
		RequestParkedDismiss();
		CompleteParkedDismiss();
		if (pendingLyricsRestartPrimary.IsVideo)
		{
			SuppressLyricsForVideo();
		}
		else
		{
			ResetLyricsSessionState(clearDisplay: true);
		}
		if (!_lyricsShellLocked)
		{
			DesiredWidgetWidth = LyricsShellWidth();
		}
		_primarySessionKey = pendingLyricsRestartPrimary.SessionKey;
		_media.Focus(pendingLyricsRestartPrimary.SessionKey);
		ApplyPrimary(pendingLyricsRestartPrimary, pendingLyricsRestartKeepArtwork);
		if (_lyricsMode && !pendingLyricsRestartPrimary.IsVideo)
		{
			QueueLyricsFetchIfNeeded();
		}
	}

	private List<MediaSessionSnapshot> BuildSideList(List<MediaSessionSnapshot> enriched, string primaryKey, MediaSessionSnapshot? expanded)
	{
		MediaSessionSnapshot? side = WidgetStatePlanner.SelectSide(
			enriched.Where(s => s.IsPlaying || _volume.IsAppRunning(s.AppId)),
			primaryKey,
			expanded);
		return side == null ? new List<MediaSessionSnapshot>() : new List<MediaSessionSnapshot> { side };
	}

	private string? PickParkedSideKey(List<MediaSessionSnapshot> playing)
	{
		if (!string.IsNullOrEmpty(_forceParkedSideKey))
		{
			string forced = _forceParkedSideKey;
			_forceParkedSideKey = null;
			if (playing.Any((MediaSessionSnapshot s) => s.SessionKey == forced))
			{
				return forced;
			}
		}
		SideSessionViewModel sideSessionViewModel = SideSessions.FirstOrDefault((SideSessionViewModel s) => s.ShowExpandedMeta);
		if (sideSessionViewModel != null)
		{
			return sideSessionViewModel.SessionKey;
		}
		return SideSessions.FirstOrDefault((SideSessionViewModel s) => playing.Any((MediaSessionSnapshot p) => p.SessionKey == s.SessionKey))?.SessionKey;
	}

	public void SwapPrimaryAndSide()
	{
		if (!ShowParkedRail || SideSessions.Count == 0 || string.IsNullOrWhiteSpace(_primarySessionKey))
		{
			return;
		}
		SideSessionViewModel sideSessionViewModel = SideSessions.LastOrDefault((SideSessionViewModel s) => s.ShowExpandedMeta);
		if (sideSessionViewModel == null)
		{
			ObservableCollection<SideSessionViewModel> sideSessions = SideSessions;
			sideSessionViewModel = sideSessions[sideSessions.Count - 1];
		}
		SideSessionViewModel sideSessionViewModel2 = sideSessionViewModel;
		if (!string.Equals(sideSessionViewModel2.SessionKey, _primarySessionKey, StringComparison.Ordinal)
			&& sideSessionViewModel2.IsPlaying == IsPlaying)
		{
			CloseSideVolumeEditors();
			if (IsVolumeEditorOpen)
			{
				IsVolumeEditorOpen = false;
			}
			_forceParkedSideKey = _primarySessionKey;
			_forcePrimaryKey = sideSessionViewModel2.SessionKey;
			_media.Focus(sideSessionViewModel2.SessionKey);
			_primarySessionKey = sideSessionViewModel2.SessionKey;
			RefreshAsync(full: true);
		}
	}

	private void RaiseSwapIfNeeded(string nextPrimaryKey)
	{
		// Lyrics owns its own morph — divider cube-swap fights enter/exit and causes a wipe feel.
		if (_lyricsMode || _lyricsShellLocked)
		{
			return;
		}
		if (HasSession && !string.IsNullOrEmpty(_displayedPrimaryKey) && !string.Equals(nextPrimaryKey, _displayedPrimaryKey, StringComparison.Ordinal) && !SideSessions.All((SideSessionViewModel s) => s.SessionKey != nextPrimaryKey))
		{
			PrimarySwapping?.Invoke(this, new PrimarySwapEventArgs(_displayedPrimaryKey, nextPrimaryKey));
		}
	}

	private MediaSessionSnapshot ApplyPairPlan(PairPlan plan, List<MediaSessionSnapshot> enriched)
	{
		PairKind kind = plan.Kind;
		PairKind pairKind = kind;
		if (pairKind == PairKind.PlayPlay)
		{
			_parkedDismissPending = false;
			MediaSessionSnapshot mediaSessionSnapshot = ((plan.SideSessions.Count > 0) ? plan.SideSessions[0] : null);
			SyncCollection(SideSessions, BuildSideList(enriched, plan.Primary.SessionKey, mediaSessionSnapshot), freezeTransportIcons: true, mediaSessionSnapshot?.SessionKey);
			ShowParkedRail = true;
			UpdateParkedWatchdog();
			return plan.Primary;
		}
		DesiredWidgetWidth = 310.0;
		RequestParkedDismiss();
		return plan.Primary;
	}

	private MediaSessionSnapshot? PickLyricsPrimary(List<MediaSessionSnapshot> enriched, List<MediaSessionSnapshot> playing, string? focusedKey)
	{
		List<MediaSessionSnapshot> list = enriched.Where((MediaSessionSnapshot s) => !s.IsVideo).ToList();
		if (list.Count == 0)
		{
			return PickPrimary(enriched, playing, focusedKey);
		}
		List<MediaSessionSnapshot> list2 = playing.Where((MediaSessionSnapshot s) => !s.IsVideo).ToList();
		return PickPrimary(list, (list2.Count > 0) ? list2 : list, focusedKey);
	}

	private MediaSessionSnapshot? PickPrimary(List<MediaSessionSnapshot> enriched, List<MediaSessionSnapshot> playing, string? focusedKey)
	{
		if (!string.IsNullOrEmpty(_forcePrimaryKey))
		{
			string forcedKey = _forcePrimaryKey;
			MediaSessionSnapshot mediaSessionSnapshot = enriched.FirstOrDefault((MediaSessionSnapshot s) => s.SessionKey == forcedKey && s.IsParkable && _volume.IsAppRunning(s.AppId));
			if (mediaSessionSnapshot != null)
			{
				if (playing.Count < 2)
				{
					_forcePrimaryKey = null;
				}
				return mediaSessionSnapshot;
			}
			_forcePrimaryKey = null;
		}
		if (playing.Count > 0)
		{
			return playing.FirstOrDefault((MediaSessionSnapshot s) => s.SessionKey == focusedKey) ?? playing.FirstOrDefault((MediaSessionSnapshot s) => s.SessionKey == _primarySessionKey) ?? playing[0];
		}
		if (!string.IsNullOrEmpty(_primarySessionKey))
		{
			MediaSessionSnapshot mediaSessionSnapshot2 = enriched.FirstOrDefault((MediaSessionSnapshot s) => s.SessionKey == _primarySessionKey && _volume.IsAppRunning(s.AppId));
			if (mediaSessionSnapshot2 != null)
			{
				return mediaSessionSnapshot2;
			}
		}
		return enriched.FirstOrDefault((MediaSessionSnapshot s) => s.SessionKey == focusedKey && _volume.IsAppRunning(s.AppId)) ?? enriched.FirstOrDefault((MediaSessionSnapshot s) => _volume.IsAppRunning(s.AppId));
	}

	private bool IsEffectivelyPlaying(MediaSessionSnapshot snap)
	{
		if (snap.IsPlaying)
		{
			return true;
		}
		if (!snap.IsParkable || string.IsNullOrWhiteSpace(snap.AppId))
		{
			return false;
		}
		return IsAudibleApp(snap.AppId);
	}

	private MediaSessionSnapshot Enrich(MediaSessionSnapshot snap)
	{
		_artworkCache.TryGetValue(snap.SessionKey, out BitmapImage value);
		_metaCache.TryGetValue(snap.SessionKey, out (string, string) value2);
		// During a primary track-skip, never resurrect the previous title from meta cache —
		// that made us re-fetch the old song instead of searching for the new one.
		bool pendingPrimarySkip = _pendingTrackSkipDir.HasValue
			&& string.IsNullOrEmpty(_pendingTrackSkipSessionKey)
			&& (string.IsNullOrEmpty(_primarySessionKey)
			    || string.Equals(snap.SessionKey, _primarySessionKey, StringComparison.OrdinalIgnoreCase));
		string text = !string.IsNullOrWhiteSpace(snap.Title)
			? snap.Title
			: (pendingPrimarySkip ? string.Empty : (value2.Item1 ?? string.Empty));
		string text2 = !string.IsNullOrWhiteSpace(snap.Artist)
			? snap.Artist
			: (pendingPrimarySkip ? string.Empty : (value2.Item2 ?? string.Empty));
		// Trust MediaKindHelper (via snap.IsVideo). Do not force every browser session to video —
		// Spotify / Яндекс Музыка in Chrome report as chrome.exe but PlaybackType=Music.
		bool flag = MediaKindHelper.IsKnownMusicAppId(snap.AppId)
			|| MediaKindHelper.LooksLikeMusicWebSession(snap.AppId, text, text2)
			? false
			: MediaKindHelper.IsKnownVideoAppId(snap.AppId) || snap.IsVideo;
		_kindCache[snap.SessionKey] = flag;
		return new MediaSessionSnapshot
		{
			HasSession = snap.HasSession,
			SessionKey = snap.SessionKey,
			Title = (text ?? string.Empty),
			Artist = (text2 ?? string.Empty),
			AppId = snap.AppId,
			IsPlaying = snap.IsPlaying,
			IsParkable = snap.IsParkable,
			CanPlay = snap.CanPlay,
			CanPause = snap.CanPause,
			CanSkipNext = snap.CanSkipNext,
			CanSkipPrevious = snap.CanSkipPrevious,
			CanSeek = snap.CanSeek,
			IsVideo = flag,
			Position = snap.Position,
			Duration = snap.Duration,
			TimelineEnd = snap.TimelineEnd,
			TimelineMaxSeek = snap.TimelineMaxSeek,
			Artwork = (snap.Artwork ?? value)
		};
	}

	private void SyncCollection(ObservableCollection<SideSessionViewModel> target, List<MediaSessionSnapshot> source, bool freezeTransportIcons, string? expandedKey = null)
	{
		if (!string.IsNullOrEmpty(expandedKey) && target.All((SideSessionViewModel t) => t.SessionKey != expandedKey) && source.Any((MediaSessionSnapshot s) => s.SessionKey == expandedKey))
		{
			SideSessionViewModel sideSessionViewModel = target.FirstOrDefault((SideSessionViewModel s) => s.ShowExpandedMeta);
			if (sideSessionViewModel != null && !string.Equals(sideSessionViewModel.SessionKey, expandedKey, StringComparison.Ordinal))
			{
				sideSessionViewModel.RetargetSessionKey(expandedKey);
			}
		}
		int i;
		for (i = target.Count - 1; i >= 0; i--)
		{
			if (source.All((MediaSessionSnapshot s) => s.SessionKey != target[i].SessionKey))
			{
				_sideTrackKeys.Remove(target[i].SessionKey);
				target.RemoveAt(i);
			}
		}
		for (int num = 0; num < source.Count; num++)
		{
			MediaSessionSnapshot snap = source[num];
			SideSessionViewModel sideSessionViewModel2 = target.FirstOrDefault((SideSessionViewModel s) => s.SessionKey == snap.SessionKey);
			if (sideSessionViewModel2 == null)
			{
				sideSessionViewModel2 = new SideSessionViewModel(snap.SessionKey, _volume, () =>
				{
					if (IsVolumeEditorOpen)
					{
						IsVolumeEditorOpen = false;
					}
				}, () =>
				{
					ParkedLayoutChanged?.Invoke(this, EventArgs.Empty);
				}, ToggleSideSessionAsync, PreviousSideSessionAsync, NextSideSessionAsync);
				target.Add(sideSessionViewModel2);
			}
			bool flag = string.Equals(snap.SessionKey, expandedKey, StringComparison.Ordinal);
			sideSessionViewModel2.AppId = snap.AppId;
			TryRaiseSideTrackSkip(sideSessionViewModel2, snap);
			sideSessionViewModel2.Artwork = snap.Artwork ?? sideSessionViewModel2.Artwork;
			sideSessionViewModel2.Title = (string.IsNullOrWhiteSpace(snap.Title) ? sideSessionViewModel2.Title : snap.Title);
			if (string.IsNullOrWhiteSpace(sideSessionViewModel2.Title))
			{
				sideSessionViewModel2.Title = "Без названия";
			}
			if (!string.IsNullOrWhiteSpace(snap.Artist) || !flag)
			{
				sideSessionViewModel2.Artist = snap.Artist?.Trim() ?? string.Empty;
			}
			sideSessionViewModel2.SourceName = MediaSourceFormatter.Format(snap.AppId);
			sideSessionViewModel2.IsPlaying = snap.IsPlaying;
			// IsVideo before SetTransportMode so seek/skip glyphs lock from the right kind.
			sideSessionViewModel2.IsVideo = snap.IsVideo;
			sideSessionViewModel2.SetTransportMode(snap.CanSkipPrevious, snap.CanSkipNext, snap.CanSeek, freezeTransportIcons);
			sideSessionViewModel2.CanToggle = (snap.IsPlaying ? snap.CanPause : snap.CanPlay);
			sideSessionViewModel2.ShowExpandedMeta = flag;
			sideSessionViewModel2.ApplyTimeline(snap.Position, snap.Duration, snap.TimelineEnd, snap.TimelineMaxSeek);
			sideSessionViewModel2.RefreshVolume();
			if (_iconCache.TryGetValue(snap.AppId, out BitmapImage value))
			{
				sideSessionViewModel2.AppIcon = value;
			}
			else if (sideSessionViewModel2.AppIcon == null && !string.IsNullOrWhiteSpace(snap.AppId))
			{
				LoadSideAppIconAsync(sideSessionViewModel2, snap.AppId);
			}
			_sideTrackKeys[snap.SessionKey] = BuildTrackKey(sideSessionViewModel2.Title, sideSessionViewModel2.Artist);
		}
		NotifySourceSlotChanged();
		for (int num2 = 0; num2 < source.Count; num2++)
		{
			string sessionKey = source[num2].SessionKey;
			int num3 = -1;
			for (int num4 = 0; num4 < target.Count; num4++)
			{
				if (target[num4].SessionKey == sessionKey)
				{
					num3 = num4;
					break;
				}
			}
			if (num3 >= 0 && num3 != num2 && num2 < target.Count)
			{
				target.Move(num3, num2);
			}
		}
	}

	private async Task ToggleSideSessionAsync(string sessionKey)
	{
		if (IsVolumeEditorOpen)
		{
			IsVolumeEditorOpen = false;
		}
		_primarySessionKey = sessionKey;
		_media.Focus(sessionKey);
		await _media.TogglePlayPauseAsync(sessionKey);
		await RefreshAsync(full: true);
	}

	private async Task PreviousSideSessionAsync(string sessionKey)
	{
		_media.Focus(sessionKey);
		MediaSessionSnapshot snap = _media.Capture(sessionKey);
		if ((snap.IsVideo && snap.CanSeek) || (!snap.CanSkipPrevious && snap.CanSeek))
		{
			await _media.PreviousOrSeekBackAsync(sessionKey);
			await RefreshAsync(full: false);
			return;
		}
		if (snap.CanSkipPrevious)
		{
			ArmTrackSkip(-1, sessionKey);
			_ = PollTrackSkipAsync();
		}
		await _media.PreviousOrSeekBackAsync(sessionKey);
	}

	private async Task NextSideSessionAsync(string sessionKey)
	{
		_media.Focus(sessionKey);
		MediaSessionSnapshot snap = _media.Capture(sessionKey);
		if ((snap.IsVideo && snap.CanSeek) || (!snap.CanSkipNext && snap.CanSeek))
		{
			await _media.NextOrSeekForwardAsync(sessionKey);
			await RefreshAsync(full: false);
			return;
		}
		if (snap.CanSkipNext)
		{
			ArmTrackSkip(1, sessionKey);
			_ = PollTrackSkipAsync();
		}
		await _media.NextOrSeekForwardAsync(sessionKey);
	}

	private void RequestParkedDismiss()
	{
		if (ShowParkedRail || SideSessions.Count > 0)
		{
			_parkedDismissPending = true;
			ShowParkedRail = false;
		}
		UpdateParkedWatchdog();
	}

	private void UpdateParkedWatchdog()
	{
		if (ShowParkedRail && SideSessions.Count > 0)
		{
			if (!_parkedWatchdog.IsEnabled)
			{
				_parkedWatchdog.Start();
			}
		}
		else if (_parkedWatchdog.IsEnabled)
		{
			_parkedWatchdog.Stop();
		}
	}

	private void OnParkedWatchdog()
	{
		if (_disposed || !ShowParkedRail || SideSessions.Count == 0)
		{
			_parkedWatchdog.Stop();
			return;
		}
		int num = SideSessions.Count((SideSessionViewModel s) => !_volume.IsAppRunning(s.AppId));
		if (num == SideSessions.Count)
		{
			RequestParkedDismiss();
		}
		else if (num > 0)
		{
			RefreshAsync(full: false);
		}
		else if (_media.PollSessions())
		{
			RefreshAsync(full: false);
		}
	}

	private void ClearAllSessions()
	{
		if (HasSession || SideSessions.Count != 0)
		{
			RequestParkedDismiss();
			CancelLyricsFetch();
			_lyricsDeferDisplay = false;
			_lyricsFreezeScrub = true;
			_pendingLyricsApply = null;
			_lyricsLines = Array.Empty<LyricLine>();
			_lyricsTrackKey = null;
			_lyricsFetchedWithDuration = TimeSpan.Zero;
			_kindCache.Clear();
			CancelDemoteDelay();
			_demoteCommitPending = false;
			_pendingDemotePrimary = null;
			_pendingDemoteParked = null;
			_lyricsSourceRestartPending = false;
			_pendingLyricsRestartPrimary = null;
			_stickyMediaAppId = null;
			_stickyMediaSessionKey = null;
			_stickyMediaUntil = DateTimeOffset.MinValue;
			_stickyMediaWasPlaying = false;
			ClearLiveTimelineState();
			_emptySessionsGraceUntil = null;
			_primarySessionKey = string.Empty;
			_displayedPrimaryKey = string.Empty;
			_displayedTrackKey = string.Empty;
			_pendingTrackSkipDir = null;
			_pendingTrackSkipSessionKey = null;
			_pendingTrackSkipUntil = null;
			_sideTrackKeys.Clear();
			_staleVisuals = true;
			_freezeTransportChrome = true;
			SetTimelineAnchor(_anchorPosition, playing: false);
			IsVolumeEditorOpen = false;
			PeakLevel = 0.0;
			HasSession = false;
		}
	}

	private async Task LoadAppIconAsync(string? appId)
	{
		if (string.IsNullOrWhiteSpace(appId))
		{
			AppIcon = null;
			return;
		}
		if (_iconCache.TryGetValue(appId, out BitmapImage cached))
		{
			AppIcon = cached;
			return;
		}
		_iconLoadAppId = appId;
		BitmapImage icon = await AppIconLoader.TryLoadAsync(appId);
		if (_disposed || !string.Equals(_iconLoadAppId, appId, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		_iconCache[appId] = icon;
		AppIcon = icon;
		foreach (SideSessionViewModel side in SideSessions)
		{
			if (string.Equals(side.AppId, appId, StringComparison.OrdinalIgnoreCase))
			{
				side.AppIcon = icon;
			}
		}
	}

	private async Task LoadSideAppIconAsync(SideSessionViewModel side, string appId)
	{
		if (_iconCache.TryGetValue(appId, out BitmapImage cached))
		{
			side.AppIcon = cached;
			return;
		}
		BitmapImage icon = await AppIconLoader.TryLoadAsync(appId);
		if (!_disposed)
		{
			_iconCache[appId] = icon;
			if (string.Equals(side.AppId, appId, StringComparison.OrdinalIgnoreCase))
			{
				side.AppIcon = icon;
			}
		}
	}

	private void ApplyPrimary(MediaSessionSnapshot snapshot, bool keepArtwork)
	{
		bool staleVisuals = _staleVisuals;
		_staleVisuals = false;
		if (staleVisuals || !string.Equals(AppId, snapshot.AppId, StringComparison.OrdinalIgnoreCase))
		{
			_freezeTransportChrome = false;
			_lyricsFreezeScrub = false;
		}
		if (staleVisuals && _lyricsMode)
		{
			_lyricsTrackKey = null;
			_lyricsFetchedWithDuration = TimeSpan.Zero;
			_lyricsLines = Array.Empty<LyricLine>();
			_lyricsIndex = -1;
			LyricsCurrentLine = string.Empty;
			LyricsNextLine = string.Empty;
			if (!IsVideoNoLyricsNoticeActive())
			{
				LyricsStatus = string.Empty;
			}
		}
		_primarySessionKey = snapshot.SessionKey;
		_displayedPrimaryKey = snapshot.SessionKey;
		TryRaiseTrackSkip(snapshot);
		if ((!keepArtwork | staleVisuals) || !string.IsNullOrWhiteSpace(snapshot.Title))
		{
			Title = (string.IsNullOrWhiteSpace(snapshot.Title) ? "Без названия" : snapshot.Title);
		}
		if ((!keepArtwork | staleVisuals) || !string.IsNullOrWhiteSpace(snapshot.Artist))
		{
			Artist = snapshot.Artist?.Trim() ?? string.Empty;
		}
		_displayedTrackKey = BuildTrackKey(Title, Artist);
		bool flag = !string.Equals(AppId, snapshot.AppId, StringComparison.OrdinalIgnoreCase);
		AppId = snapshot.AppId;
		IsVideo = snapshot.IsVideo;
		_lastPrimaryWasVideo = snapshot.IsVideo;
		if (IsVideo)
		{
			SuppressLyricsForVideo();
		}
		if (!_freezeTransportChrome && ShouldFreezeTransportChrome(snapshot))
		{
			_freezeTransportChrome = true;
		}
		// Freeze only skip/seek *icons* across SMTC flickers. Always take IsPlaying unless
		// demote-hold is pinning the sticky primary (video pause used to freeze the glyph).
		if (!_freezeTransportChrome)
		{
			CanSkipNext = snapshot.CanSkipNext;
			CanSkipPrevious = snapshot.CanSkipPrevious;
			CanSeek = snapshot.CanSeek;
		}
		if (!_demoteDelayArmed)
		{
			CanTogglePlayback = (snapshot.IsPlaying ? snapshot.CanPause : snapshot.CanPlay);
			IsPlaying = snapshot.IsPlaying;
		}
		// After key + playback are consistent — early notify used stale IsPlaying and
		// collapsed Plan() to Single (pause+pause flash while parked rail still open).
		NotifyPresentationState();
		if (flag && IsVolumeEditorOpen)
		{
			IsVolumeEditorOpen = false;
		}
		if (flag || !CanControlVolume)
		{
			RefreshVolume();
		}
		if (flag || AppIcon == null)
		{
			LoadAppIconAsync(snapshot.AppId);
		}
		TimeSpan timeSpan = ((snapshot.Duration < TimeSpan.Zero) ? TimeSpan.Zero : snapshot.Duration);
		TimeSpan timeSpan2 = ((snapshot.Position < TimeSpan.Zero) ? TimeSpan.Zero : snapshot.Position);
		if (timeSpan > TimeSpan.Zero && timeSpan2 > timeSpan)
		{
			timeSpan2 = timeSpan;
		}
		UpdateLiveTimelineState(
			snapshot.SessionKey,
			snapshot.AppId,
			snapshot.Title,
			snapshot.Artist,
			timeSpan,
			timeSpan2,
			snapshot.TimelineEnd,
			snapshot.TimelineMaxSeek,
			snapshot.IsPlaying,
			snapshot.IsVideo,
			snapshot.CanSeek);
		SyncTimeline(timeSpan2, timeSpan, _freezeTransportChrome ? IsPlaying : snapshot.IsPlaying);
		BitmapImage value;
		if (snapshot.Artwork != null)
		{
			Artwork = snapshot.Artwork;
		}
		else if ((staleVisuals || !keepArtwork) && Artwork == null && _artworkCache.TryGetValue(snapshot.SessionKey, out value))
		{
			Artwork = value;
		}
		HasSession = true;
		if (_lyricsMode && !IsVideo)
		{
			QueueLyricsFetchIfNeeded();
		}
		CommandManager.InvalidateRequerySuggested();
	}

	private void SuppressLyricsForVideo()
	{
		CancelLyricsFetch();
		_lyricsDeferDisplay = false;
		_lyricsFreezeScrub = false;
		_pendingLyricsApply = null;
		_lyricsLines = Array.Empty<LyricLine>();
		_lyricsIndex = -1;
		_lyricsInGap = false;
		_lyricsTrackKey = null;
		_lyricsFetchedWithDuration = TimeSpan.Zero;
		LyricsCurrentLine = string.Empty;
		LyricsNextLine = string.Empty;
		// Keep the on-rail notice; SMTC ticks must not blank it mid-animation.
		if (!IsVideoNoLyricsNoticeActive())
		{
			LyricsStatus = string.Empty;
		}
	}

	public void ShowVideoNoLyricsStatus()
	{
		CancelLyricsFetch();
		_lyricsDeferDisplay = false;
		_lyricsFreezeScrub = false;
		_pendingLyricsApply = null;
		_lyricsLines = Array.Empty<LyricLine>();
		_lyricsIndex = -1;
		_lyricsInGap = false;
		_lyricsTrackKey = null;
		_lyricsFetchedWithDuration = TimeSpan.Zero;
		LyricsCurrentLine = string.Empty;
		LyricsNextLine = string.Empty;
		LyricsStatus = LyricsVideoUnsupportedStatus;
	}

	private bool IsVideoNoLyricsNoticeActive() =>
		_lyricsMode &&
		string.Equals(_lyricsStatus, LyricsVideoUnsupportedStatus, StringComparison.Ordinal);

	private bool ShouldFreezeTransportChrome(MediaSessionSnapshot snapshot)
	{
		if (!string.IsNullOrWhiteSpace(snapshot.AppId) && !_volume.IsAppRunning(snapshot.AppId))
		{
			return true;
		}
		return (CanSkipNext || CanSkipPrevious) && !snapshot.CanSkipNext && !snapshot.CanSkipPrevious;
	}

	private async Task GoPreviousAsync()
	{
		if ((IsVideo && CanSeek) || (!CanSkipPrevious && CanSeek))
		{
			BeginSeekAnimation(-SeekSeconds);
			await _media.PreviousOrSeekBackAsync(_primarySessionKey);
			return;
		}
		if (CanSkipPrevious)
		{
			// Position > 3s → player restarts the same song; keep lyrics and jump to the start.
			if (EstimatePosition() > TimeSpan.FromSeconds(3.0))
			{
				if (_lyricsMode && _lyricsLines.Count > 0 && !_lyricsDeferDisplay)
				{
					SetTimelineAnchor(TimeSpan.Zero, IsPlaying);
					_seekGuardUntil = _clock.Elapsed.TotalSeconds + 1.25;
					PublishTimeline(TimeSpan.Zero);
					SnapLyricsToPosition(TimeSpan.Zero);
				}
				await _media.PreviousOrSeekBackAsync(_primarySessionKey);
				return;
			}
			ArmTrackSkip(-1, null);
			// Don't await poll — RelayCommand stays disabled while _isRunning, which felt like a cooldown.
			_ = PollTrackSkipAsync();
			await _media.PreviousOrSeekBackAsync(_primarySessionKey);
			return;
		}
		await _media.PreviousOrSeekBackAsync(_primarySessionKey);
	}

	private async Task GoNextAsync()
	{
		if ((IsVideo && CanSeek) || (!CanSkipNext && CanSeek))
		{
			BeginSeekAnimation(SeekSeconds);
			await _media.NextOrSeekForwardAsync(_primarySessionKey);
			return;
		}
		if (CanSkipNext)
		{
			ArmTrackSkip(1, null);
			_ = PollTrackSkipAsync();
			await _media.NextOrSeekForwardAsync(_primarySessionKey);
			return;
		}
		await _media.NextOrSeekForwardAsync(_primarySessionKey);
	}

	private async Task PollTrackSkipAsync()
	{
		int? pendingTrackSkipDir = _pendingTrackSkipDir;
		if (!pendingTrackSkipDir.HasValue)
		{
			return;
		}
		int i = 0;
		while (true)
		{
			int num;
			if (i < 12 && !_disposed)
			{
				pendingTrackSkipDir = _pendingTrackSkipDir;
				num = (pendingTrackSkipDir.HasValue ? 1 : 0);
			}
			else
			{
				num = 0;
			}
			if (num == 0)
			{
				break;
			}
			await Task.Delay(100);
			int num2;
			if (!_disposed)
			{
				pendingTrackSkipDir = _pendingTrackSkipDir;
				num2 = ((!pendingTrackSkipDir.HasValue) ? 1 : 0);
			}
			else
			{
				num2 = 1;
			}
			if (num2 != 0)
			{
				break;
			}
			await RefreshAsync(full: true, waitForLock: true);
			i++;
		}
	}

	private void ArmTrackSkip(int direction, string? sessionKey)
	{
		_pendingTrackSkipDir = direction;
		_pendingTrackSkipSessionKey = sessionKey;
		_pendingTrackSkipUntil = DateTimeOffset.UtcNow.AddMilliseconds(3500.0);
		if (_lyricsMode && string.IsNullOrEmpty(sessionKey))
		{
			PrepareLyricsForPrimarySkip(direction);
		}
		TrackSkipPreparing?.Invoke(this, new TrackSkipEventArgs(direction, sessionKey));
	}

	/// <summary>
	/// Stash current lyrics for cache/prefetch, then blank until the new track title is confirmed.
	/// Kick a full SMTC refresh so the next title arrives quickly and prefetch can start.
	/// </summary>
	private void PrepareLyricsForPrimarySkip(int direction)
	{
		string fromKey = _lyricsTrackKey ?? BuildTrackKey(Title, Artist);
		if (!string.IsNullOrWhiteSpace(fromKey) && !IsPlaceholderTitle(Title))
		{
			_lyricsSkipFromKey = fromKey;
			_lyricsSkipDir = direction;
			StashCurrentLyricsToCache();
			RememberTrackMeta(fromKey, Title, Artist, _duration);
			// If we already know the neighbour from a previous visit, start fetching it now.
			string? neighborKey = null;
			if (direction >= 0)
			{
				_lyricsLinkNext.TryGetValue(fromKey, out neighborKey);
			}
			else
			{
				_lyricsLinkPrev.TryGetValue(fromKey, out neighborKey);
			}
			if (!string.IsNullOrWhiteSpace(neighborKey))
			{
				EnsurePrefetch(neighborKey);
			}
		}
		if (!string.IsNullOrEmpty(_primarySessionKey))
		{
			_metaCache.Remove(_primarySessionKey);
		}
		BlankLyricsForTrackChange();
		_ = RefreshAsync(full: true);
	}

	private void BlankLyricsForTrackChange()
	{
		CancelLyricsFetch();
		_lyricsDeferDisplay = false;
		_pendingLyricsApply = null;
		_lyricsLines = Array.Empty<LyricLine>();
		_lyricsIndex = -1;
		_lyricsInGap = false;
		_lyricsLastPosition = TimeSpan.Zero;
		_lyricsFreezeScrub = false;
		_lyricsTrackKey = null;
		_lyricsFetchedWithDuration = TimeSpan.Zero;
		_lyricsLoading = false;
		LyricsCurrentLine = string.Empty;
		LyricsNextLine = string.Empty;
		LyricsStatus = string.Empty;
	}

	private void CancelTrackSkipArm()
	{
		int? pendingTrackSkipDir = _pendingTrackSkipDir;
		if (pendingTrackSkipDir.HasValue)
		{
			_pendingTrackSkipDir = null;
			_pendingTrackSkipSessionKey = null;
			_pendingTrackSkipUntil = null;
			_lyricsFreezeScrub = false;
			TrackSkipCancelled?.Invoke(this, EventArgs.Empty);
		}
	}

	private void TryRaiseTrackSkip(MediaSessionSnapshot snapshot)
	{
		int? pendingTrackSkipDir = _pendingTrackSkipDir;
		if (pendingTrackSkipDir.HasValue && string.IsNullOrEmpty(_pendingTrackSkipSessionKey))
		{
			TryCommitTrackSkip(snapshot, _displayedTrackKey);
		}
	}

	private void TryRaiseSideTrackSkip(SideSessionViewModel existing, MediaSessionSnapshot snap)
	{
		int? pendingTrackSkipDir = _pendingTrackSkipDir;
		if (pendingTrackSkipDir.HasValue && !string.IsNullOrEmpty(_pendingTrackSkipSessionKey) && string.Equals(_pendingTrackSkipSessionKey, snap.SessionKey, StringComparison.Ordinal))
		{
			_sideTrackKeys.TryGetValue(snap.SessionKey, out string value);
			TryCommitTrackSkip(snap, value ?? string.Empty);
		}
	}

	private void TryCommitTrackSkip(MediaSessionSnapshot snapshot, string displayedKey)
	{
		int? pendingTrackSkipDir = _pendingTrackSkipDir;
		if (!pendingTrackSkipDir.HasValue)
		{
			return;
		}
		DateTimeOffset? pendingTrackSkipUntil = _pendingTrackSkipUntil;
		if (pendingTrackSkipUntil.HasValue)
		{
			DateTimeOffset valueOrDefault = pendingTrackSkipUntil.GetValueOrDefault();
			if (DateTimeOffset.UtcNow > valueOrDefault)
			{
				CancelTrackSkipArm();
				return;
			}
		}
		if (snapshot.IsVideo && !MediaKindHelper.IsKnownMusicAppId(snapshot.AppId))
		{
			CancelTrackSkipArm();
		}
		else if (!string.IsNullOrWhiteSpace(snapshot.Title) && !string.IsNullOrWhiteSpace(displayedKey))
		{
			string a = BuildTrackKey(snapshot.Title, snapshot.Artist?.Trim() ?? string.Empty);
			if (!string.Equals(a, displayedKey, StringComparison.OrdinalIgnoreCase))
			{
				int value = _pendingTrackSkipDir.Value;
				string pendingTrackSkipSessionKey = _pendingTrackSkipSessionKey;
				_pendingTrackSkipDir = null;
				_pendingTrackSkipSessionKey = null;
				_pendingTrackSkipUntil = null;
				// Start searching lyrics for the new track immediately (before ApplyPrimary finishes).
				BeginEarlyLyricsFetchForSnapshot(snapshot, value);
				TrackSkipping?.Invoke(this, new TrackSkipEventArgs(value, pendingTrackSkipSessionKey));
			}
		}
	}

	/// <summary>As soon as SMTC reports a new title after skip, warm lyrics cache / start fetch.</summary>
	private void BeginEarlyLyricsFetchForSnapshot(MediaSessionSnapshot snapshot, int direction)
	{
		if (!_lyricsMode || snapshot.IsVideo
		    || MediaKindHelper.IsKnownVideoAppId(snapshot.AppId))
		{
			return;
		}
		string title = snapshot.Title?.Trim() ?? string.Empty;
		string artist = snapshot.Artist?.Trim() ?? string.Empty;
		if (IsPlaceholderTitle(title) || string.IsNullOrWhiteSpace(artist))
		{
			return;
		}
		string key = BuildTrackKey(title, artist);
		RememberTrackMeta(key, title, artist, snapshot.Duration);
		if (!string.IsNullOrWhiteSpace(_lyricsSkipFromKey))
		{
			RememberNavLink(_lyricsSkipFromKey, key, _lyricsSkipDir ?? direction);
		}
		EnsurePrefetch(key);
	}

	private static string BuildTrackKey(string title, string artist)
	{
		return title.Trim() + "\u001f" + artist.Trim();
	}

	private void BeginSeekAnimation(double deltaSeconds)
	{
		TimeSpan timeSpan = EstimatePosition();
		TimeSpan timeSpan2 = ClampPosition(timeSpan + TimeSpan.FromSeconds(deltaSeconds));
		_seekFrom = timeSpan;
		_seekTo = timeSpan2;
		_seekAnimStart = _clock.Elapsed.TotalSeconds;
		_seekAnimating = true;
		_seekGuardUntil = _seekAnimStart + 1.6;
		PublishTimeline(timeSpan);
		if (_lyricsMode && deltaSeconds < 0.0)
		{
			SnapLyricsToPosition(timeSpan2);
		}
	}

	private TimeSpan ClampPosition(TimeSpan position)
	{
		if (position < TimeSpan.Zero)
		{
			return TimeSpan.Zero;
		}
		if (_duration > TimeSpan.Zero && position > _duration)
		{
			return _duration;
		}
		return position;
	}

	private void SyncTimeline(TimeSpan reported, TimeSpan duration, bool playing)
	{
		// Keep last known duration when a sparse SMTC briefly reports 0 (Telegram flicker).
		if (duration > TimeSpan.Zero || !MediaKindHelper.UsesSparseSmtcTimeline(AppId))
		{
			_duration = duration;
		}
		double totalSeconds = _clock.Elapsed.TotalSeconds;
		if (totalSeconds < _seekGuardUntil)
		{
			TimeSpan timeSpan = EstimatePosition();
			if (Math.Abs((reported - timeSpan).TotalSeconds) <= 2.0)
			{
				_seekAnimating = false;
				SetTimelineAnchor(reported, playing);
				PublishTimeline(reported);
			}
			return;
		}
		if (!playing)
		{
			_seekAnimating = false;
			TimeSpan pausedAt = reported;
			// Sparse sources sometimes push Position=0 on pause/toggle — keep the clock.
			if (MediaKindHelper.UsesSparseSmtcTimeline(AppId)
			    && reported <= TimeSpan.FromMilliseconds(250)
			    && EstimatePosition() > TimeSpan.FromSeconds(1.5))
			{
				pausedAt = EstimatePosition();
			}
			SetTimelineAnchor(pausedAt, playing: false);
			PublishTimeline(pausedAt);
			return;
		}
		TimeSpan timeSpan2 = EstimatePosition();
		double totalSeconds2 = (reported - timeSpan2).TotalSeconds;
		// Live DVR: keep a local clock while behind. Chrome often re-sends the same
		// old Position every refresh — adopting that snaps estimate back and freezes -lag.
		// Only adopt: forward catch-up, widget seek-guard confirm, or a real SMTC rewind
		// (Position itself moved backward vs the previous report).
		if (_liveTimelineActive)
		{
			TimeSpan previousReport = _lastLiveSmtcPosition;
			_lastLiveSmtcPosition = reported;
			bool smtcRewound = previousReport > TimeSpan.Zero
			                   && (previousReport - reported).TotalSeconds >= 2.0;
			bool inSeekGuard = totalSeconds < _seekGuardUntil;
			if (totalSeconds2 >= 1.25 || smtcRewound || (inSeekGuard && Math.Abs(totalSeconds2) <= 2.0))
			{
				_seekAnimating = false;
				SetTimelineAnchor(reported, playing: true);
				PublishTimeline(reported);
			}
			return;
		}
		// Telegram-style stale Position looks like a huge rewind every refresh — ignore lag
		// behind the local clock; only adopt forward seeks / fresh anchors.
		if (MediaKindHelper.UsesSparseSmtcTimeline(AppId) && _playbackRate > 0.0
		    && timeSpan2 > TimeSpan.FromSeconds(0.5) && totalSeconds2 < -1.0)
		{
			_playbackRate = 1.0;
			return;
		}
		if (Math.Abs(totalSeconds2) >= 1.5 || _playbackRate <= 0.0)
		{
			_seekAnimating = false;
			SetTimelineAnchor(reported, playing: true);
			if (totalSeconds2 <= -1.5 && !MediaKindHelper.UsesSparseSmtcTimeline(AppId))
			{
				_seekGuardUntil = totalSeconds + 1.25;
			}
			PublishTimeline(reported);
		}
		else if (totalSeconds2 < 0.0)
		{
			_playbackRate = 1.0;
		}
		else if (totalSeconds2 > 0.4)
		{
			SetTimelineAnchor(reported, playing: true);
			PublishTimeline(reported);
		}
		else
		{
			_playbackRate = 1.0;
		}
	}

	private void SetTimelineAnchor(TimeSpan position, bool playing)
	{
		_anchorPosition = position;
		_anchorSeconds = _clock.Elapsed.TotalSeconds;
		_playbackRate = (playing ? 1 : 0);
	}

	private void TickProgress()
	{
		DateTimeOffset? emptySessionsGraceUntil = _emptySessionsGraceUntil;
		if (emptySessionsGraceUntil.HasValue && DateTimeOffset.UtcNow >= _emptySessionsGraceUntil.Value)
		{
			RefreshAsync(full: true);
		}
		foreach (SideSessionViewModel sideSession in SideSessions)
		{
			sideSession.TickTimelineClock();
		}
		if (!HasSession)
		{
			return;
		}
		long tickCount = Environment.TickCount64;
		if (tickCount - _lastPrimaryAliveCheckMs > 500)
		{
			_lastPrimaryAliveCheckMs = tickCount;
			if (!string.IsNullOrWhiteSpace(AppId) && !_volume.IsAppRunning(AppId))
			{
				RefreshAsync(full: true);
				return;
			}
		}
		TimeSpan position = EstimatePosition();
		PublishTimeline(position);
		if (_lyricsMode)
		{
			UpdateLyricsAt(position);
		}
	}

	private void QueueLyricsFetchIfNeeded()
	{
		if (!_lyricsMode || _disposed || !HasSession || IsVideo
		    || MediaKindHelper.IsKnownVideoAppId(AppId)
		    || IsPlaceholderTitle(Title) || string.IsNullOrWhiteSpace(Artist))
		{
			return;
		}
		string text = BuildTrackKey(Title, Artist);
		// Still armed on the previous title after skip — wait for fresh SMTC meta.
		if (_pendingTrackSkipDir.HasValue
		    && string.IsNullOrEmpty(_pendingTrackSkipSessionKey)
		    && !string.IsNullOrWhiteSpace(_lyricsSkipFromKey)
		    && string.Equals(text, _lyricsSkipFromKey, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		RememberTrackMeta(text, Title, Artist, _duration);
		if (_lyricsSkipDir.HasValue
		    && !string.IsNullOrWhiteSpace(_lyricsSkipFromKey)
		    && !string.Equals(text, _lyricsSkipFromKey, StringComparison.OrdinalIgnoreCase))
		{
			RememberNavLink(_lyricsSkipFromKey, text, _lyricsSkipDir.Value);
			_lyricsSkipFromKey = null;
			_lyricsSkipDir = null;
		}

		bool flag = string.Equals(text, _lyricsTrackKey, StringComparison.OrdinalIgnoreCase);
		bool flag2 = NeedsLyricsDurationRefetch();
		bool flag3 = flag && _lyricsFetchedWithDuration > TimeSpan.FromSeconds(5.0) && _duration > TimeSpan.FromSeconds(5.0) && Math.Abs((_duration - _lyricsFetchedWithDuration).TotalSeconds) >= 2.5;
		if (!flag || flag2 || flag3)
		{
			bool flag4 = _lyricsTrackKey != null && !flag;
			bool sameTrackRefetch = flag && (flag2 || flag3);

			// Instant path when cache matches; for duration refetch keep showing good cache
			// while a background search runs (don't flash "Текст не найден").
			if (_lyricsCache.TryGetValue(text, out LyricsCacheEntry? cached)
			    && CacheMatchesCurrentTrack(cached)
			    && IsGoodSyncedLyrics(cached.Result)
			    && (!CachedLyricsNeedsDurationRefetch(cached) || sameTrackRefetch))
			{
				CancelLyricsFetch();
				_lyricsTrackKey = text;
				if (!sameTrackRefetch || _lyricsLines.Count == 0 || IsLyricsStatus)
				{
					_lyricsFetchedWithDuration = _duration > TimeSpan.FromSeconds(5.0) ? _duration : cached.Duration;
					_lyricsLoading = false;
					_lyricsDeferDisplay = false;
					_pendingLyricsApply = null;
					_lyricsFreezeScrub = false;
					ApplyLyricsResult(cached.Result, position: EstimatePosition());
					TouchLyricsCache(text);
				}
				PrefetchNextAfter(text);
				if (flag4)
				{
					LyricsTrackRefreshing?.Invoke(this, EventArgs.Empty);
				}
				// Duration drift: still re-fetch in background without blanking the rail.
				if (!sameTrackRefetch || !CachedLyricsNeedsDurationRefetch(cached))
				{
					if (!flag2 && !flag3)
					{
						return;
					}
					if (!CachedLyricsNeedsDurationRefetch(cached) && !flag3)
					{
						return;
					}
				}
				if (!CachedLyricsNeedsDurationRefetch(cached) && !flag3 && !flag2)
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
			         && _lyricsCache.TryGetValue(text, out LyricsCacheEntry? softCached)
			         && IsGoodSyncedLyrics(softCached.Result))
			{
				// Title/artist whitespace drift — still trust a good cache hit by key.
				CancelLyricsFetch();
				_lyricsTrackKey = text;
				_lyricsFetchedWithDuration = _duration > TimeSpan.FromSeconds(5.0) ? _duration : softCached.Duration;
				_lyricsLoading = false;
				_lyricsDeferDisplay = false;
				_pendingLyricsApply = null;
				_lyricsFreezeScrub = false;
				ApplyLyricsResult(softCached.Result, position: EstimatePosition());
				TouchLyricsCache(text);
				PrefetchNextAfter(text);
				if (flag4)
				{
					LyricsTrackRefreshing?.Invoke(this, EventArgs.Empty);
				}
				return;
			}

			_lyricsTrackKey = text;
			_lyricsFetchedWithDuration = _duration;
			CancelLyricsFetch();
			TaskCompletionSource ready = (_lyricsReadyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
			_lyricsLoading = true;
			CancellationTokenSource cancellationTokenSource = (_lyricsCts = new CancellationTokenSource());
			_pendingLyricsApply = null;
			_lyricsFreezeScrub = false;
			_lyricsDeferDisplay = false;
			// Same-track duration refetch: keep current lines on screen until Apply.
			// Track change: clear so we don't show the previous song's text.
			if (!sameTrackRefetch)
			{
				_lyricsLines = Array.Empty<LyricLine>();
				_lyricsIndex = -1;
				_lyricsInGap = false;
				_lyricsLastPosition = TimeSpan.Zero;
				LyricsCurrentLine = string.Empty;
				LyricsNextLine = string.Empty;
				LyricsStatus = string.Empty;
			}
			if (flag4)
			{
				LyricsTrackRefreshing?.Invoke(this, EventArgs.Empty);
			}
			string title = Title;
			string artist = Artist;
			TimeSpan duration = _duration;
			FetchLyricsAsync(title, artist, duration, text, cancellationTokenSource.Token, ready);
		}
		else
		{
			// Same track key but empty/status after rapid skips — recover from a good cache entry.
			TryRecoverLyricsFromCache(text);
			PrefetchNextAfter(text);
		}
	}

	private bool TryRecoverLyricsFromCache(string trackKey)
	{
		if (_lyricsLines.Count > 0 && !IsLyricsStatus)
		{
			return false;
		}
		if (!_lyricsCache.TryGetValue(trackKey, out LyricsCacheEntry? recover)
		    || !IsGoodSyncedLyrics(recover.Result))
		{
			return false;
		}
		_lyricsFreezeScrub = false;
		_lyricsDeferDisplay = false;
		_lyricsLoading = false;
		ApplyLyricsResult(recover.Result, position: EstimatePosition());
		TouchLyricsCache(trackKey);
		return true;
	}

	private async Task FetchLyricsAsync(string title, string artist, TimeSpan duration, string trackKey, CancellationToken cancellationToken, TaskCompletionSource ready)
	{
		if (IsVideo || MediaKindHelper.IsKnownVideoAppId(AppId))
		{
			_lyricsLoading = false;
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
		Dispatcher dispatcher = ((current != null) ? ((DispatcherObject)current).Dispatcher : null);
		if (dispatcher == null)
		{
			ready.TrySetResult();
			return;
		}
		await dispatcher.InvokeAsync((Action)(() =>
		{
			try
			{
				if (!_disposed && !cancellationToken.IsCancellationRequested && string.Equals(trackKey, _lyricsTrackKey, StringComparison.OrdinalIgnoreCase))
				{
					_lyricsLoading = false;
					StoreLyricsCache(trackKey, title, artist, duration, result);
					RememberTrackMeta(trackKey, title, artist, duration);
					if (_lyricsDeferDisplay)
					{
						_pendingLyricsApply = () =>
						{
							ApplyLyricsResult(result, position: EstimatePosition());
							PrefetchNextAfter(trackKey);
						};
						_ = CommitDeferredLyricsSoonAsync(trackKey);
					}
					else
					{
						ApplyLyricsResult(result, position: EstimatePosition());
						PrefetchNextAfter(trackKey);
					}
				}
				else if (!_disposed && !cancellationToken.IsCancellationRequested)
				{
					// Fetch finished after we moved on — still keep for prev/next cache.
					StoreLyricsCache(trackKey, title, artist, duration, result);
					RememberTrackMeta(trackKey, title, artist, duration);
				}
			}
			finally
			{
				if (_lyricsReadyTcs == ready)
				{
					_lyricsReadyTcs = null;
				}
				ready.TrySetResult();
			}
		}));
	}

	private void ApplyLyricsResult(LyricsResult result, TimeSpan position)
	{
		if (!result.Found)
		{
			_lyricsLines = Array.Empty<LyricLine>();
			_lyricsIndex = -1;
			_lyricsInGap = false;
			LyricsStatus = "Текст не найден";
			LyricsCurrentLine = string.Empty;
			LyricsNextLine = string.Empty;
			return;
		}
		if (result.Instrumental)
		{
			_lyricsLines = Array.Empty<LyricLine>();
			_lyricsIndex = -1;
			_lyricsInGap = true;
			LyricsStatus = string.Empty;
			LyricsCurrentLine = "♪";
			LyricsNextLine = string.Empty;
			return;
		}
		_lyricsLines = result.Lines;
		_lyricsIndex = -1;
		_lyricsInGap = false;
		LyricsStatus = string.Empty;
		SnapLyricsToPosition(position);
	}

	private void StashCurrentLyricsToCache()
	{
		if (string.IsNullOrWhiteSpace(_lyricsTrackKey) || _lyricsLoading)
		{
			return;
		}
		TimeSpan duration = _lyricsFetchedWithDuration > TimeSpan.Zero ? _lyricsFetchedWithDuration : _duration;

		// Intro/gap also shows ♪ — that is NOT instrumental. Always prefer real timed lines.
		if (_lyricsLines.Count > 0)
		{
			StoreLyricsCache(
				_lyricsTrackKey,
				Title,
				Artist,
				duration,
				new LyricsResult
				{
					Lines = _lyricsLines,
					Instrumental = false,
					Found = true
				});
			return;
		}

		bool notFound = string.Equals(LyricsStatus, "Текст не найден", StringComparison.Ordinal);
		if (notFound)
		{
			StoreLyricsCache(
				_lyricsTrackKey,
				Title,
				Artist,
				duration,
				new LyricsResult
				{
					Lines = Array.Empty<LyricLine>(),
					Instrumental = false,
					Found = false
				});
			return;
		}

		// True instrumental: ♪ with no lines (ApplyLyricsResult Instrumental path).
		if (IsLyricsInstrumentalBlock)
		{
			StoreLyricsCache(
				_lyricsTrackKey,
				Title,
				Artist,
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

	private void StoreLyricsCache(string trackKey, string title, string artist, TimeSpan duration, LyricsResult result)
	{
		if (string.IsNullOrWhiteSpace(trackKey))
		{
			return;
		}
		// Never replace a good synced entry with instrumental/not-found/empty (rapid-skip races).
		if (_lyricsCache.TryGetValue(trackKey, out LyricsCacheEntry? existing)
		    && IsGoodSyncedLyrics(existing.Result)
		    && !IsGoodSyncedLyrics(result))
		{
			TouchLyricsCache(trackKey);
			return;
		}
		_lyricsCache[trackKey] = new LyricsCacheEntry
		{
			Title = title,
			Artist = artist,
			Duration = duration,
			Result = result
		};
		TouchLyricsCache(trackKey);
		while (_lyricsCacheLru.Count > LyricsCacheMax)
		{
			string? oldest = _lyricsCacheLru.Last?.Value;
			if (oldest == null)
			{
				break;
			}
			_lyricsCacheLru.RemoveLast();
			_lyricsCache.Remove(oldest);
		}
	}

	private static bool IsGoodSyncedLyrics(LyricsResult result) =>
		result.Found && !result.Instrumental && result.Lines.Count > 0;

	private void TouchLyricsCache(string trackKey)
	{
		LinkedListNode<string>? node = _lyricsCacheLru.Find(trackKey);
		if (node != null)
		{
			_lyricsCacheLru.Remove(node);
		}
		_lyricsCacheLru.AddFirst(trackKey);
	}

	private bool CacheMatchesCurrentTrack(LyricsCacheEntry cached)
	{
		return string.Equals(cached.Title.Trim(), Title.Trim(), StringComparison.OrdinalIgnoreCase)
			&& string.Equals(cached.Artist.Trim(), Artist.Trim(), StringComparison.OrdinalIgnoreCase);
	}

	private bool CachedLyricsNeedsDurationRefetch(LyricsCacheEntry cached)
	{
		if (_duration <= TimeSpan.FromSeconds(5.0))
		{
			return false;
		}
		// Any meaningful duration drift can mean LRC was aligned to the wrong length.
		return Math.Abs((_duration - cached.Duration).TotalSeconds) >= 2.5;
	}

	private void RememberTrackMeta(string trackKey, string title, string artist, TimeSpan duration)
	{
		if (string.IsNullOrWhiteSpace(trackKey) || IsPlaceholderTitle(title) || string.IsNullOrWhiteSpace(artist))
		{
			return;
		}
		_lyricsTrackMeta[trackKey] = (title, artist, duration);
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
			_lyricsLinkNext[fromKey] = toKey;
			_lyricsLinkPrev[toKey] = fromKey;
		}
		else
		{
			_lyricsLinkNext[toKey] = fromKey;
			_lyricsLinkPrev[fromKey] = toKey;
		}
	}

	/// <summary>
	/// If we already met the next track (skip history), warm its cached lyrics in the background.
	/// No album/queue discovery — only tracks we have seen before.
	/// </summary>
	private void PrefetchNextAfter(string currentKey)
	{
		if (!_lyricsMode || _disposed || string.IsNullOrWhiteSpace(currentKey))
		{
			return;
		}
		if (!_lyricsLinkNext.TryGetValue(currentKey, out string? nextKey) || string.IsNullOrWhiteSpace(nextKey))
		{
			return;
		}
		EnsurePrefetch(nextKey);
	}

	private void EnsurePrefetch(string trackKey)
	{
		if (!_lyricsMode || _disposed || string.IsNullOrWhiteSpace(trackKey))
		{
			return;
		}
		if (_lyricsCache.TryGetValue(trackKey, out LyricsCacheEntry? cached) && IsGoodSyncedLyrics(cached.Result))
		{
			return;
		}
		string title;
		string artist;
		TimeSpan duration;
		if (_lyricsTrackMeta.TryGetValue(trackKey, out (string Title, string Artist, TimeSpan Duration) meta))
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
		if (string.Equals(trackKey, _lyricsPrefetchKey, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		try
		{
			_lyricsPrefetchCts?.Cancel();
		}
		catch
		{
		}
		_lyricsPrefetchCts?.Dispose();
		CancellationTokenSource cts = (_lyricsPrefetchCts = new CancellationTokenSource());
		_lyricsPrefetchKey = trackKey;
		_ = PrefetchLyricsAsync(trackKey, title, artist, duration, cts.Token);
	}

	private async Task PrefetchLyricsAsync(string trackKey, string title, string artist, TimeSpan duration, CancellationToken cancellationToken)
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
			StoreLyricsCache(trackKey, title, artist, duration, result);
			RememberTrackMeta(trackKey, title, artist, duration);
			if (string.Equals(_lyricsPrefetchKey, trackKey, StringComparison.OrdinalIgnoreCase))
			{
				_lyricsPrefetchKey = null;
			}
		});
	}

	private void SnapLyricsToPosition(TimeSpan position)
	{
		_lyricsFreezeScrub = false;
		_lyricsLastPosition = position;
		if (!HasSession || _lyricsLoading || _lyricsDeferDisplay || _lyricsLines.Count == 0)
		{
			return;
		}
		ApplyLyricsDisplay(ResolveLyricsDisplay(position, leadMs: 0), animate: false);
	}

	private void UpdateLyricsAt(TimeSpan position)
	{
		if (!HasSession || _lyricsLoading || _lyricsDeferDisplay || _lyricsLines.Count == 0 || _lyricsFreezeScrub)
		{
			return;
		}
		if (_lyricsTrackKey != null)
		{
			string a = BuildTrackKey(Title, Artist);
			if (!string.Equals(a, _lyricsTrackKey, StringComparison.OrdinalIgnoreCase))
			{
				return;
			}
		}
		if (position + TimeSpan.FromMilliseconds(150.0) < _lyricsLastPosition)
		{
			if ((!IsPlaying && position <= TimeSpan.FromSeconds(1.5) && _lyricsLastPosition > TimeSpan.FromSeconds(2.5)) || (!string.IsNullOrWhiteSpace(AppId) && !_volume.IsAppRunning(AppId)))
			{
				_lyricsFreezeScrub = true;
			}
			else
			{
				SnapLyricsToPosition(position);
			}
			return;
		}
		_lyricsLastPosition = position;
		ApplyLyricsDisplay(ResolveLyricsDisplay(position), animate: true);
	}

	/// <summary>
	/// 540ms lead; ♪ for long intros (≥10s) and empty timed lines.
	/// </summary>
	private (string Current, string Preview, int Index, bool InGap) ResolveLyricsDisplay(TimeSpan position, int leadMs = 540)
	{
		if (_lyricsLines.Count == 0)
		{
			return (Current: string.Empty, Preview: string.Empty, Index: -1, InGap: false);
		}
		TimeSpan timeSpan = position + TimeSpan.FromMilliseconds(Math.Max(0, leadMs));
		int count = _lyricsLines.Count;
		if (timeSpan < _lyricsLines[0].Start)
		{
			TimeSpan start = _lyricsLines[0].Start;
			string first = _lyricsLines[0].Text;
			// Preview must be the *next* line — using the first line again made the
			// chorus opener show duplicated when the song starts without a long intro.
			string upcoming = FormatLyricPreview(first);
			string afterFirst = NextDistinctPreview(0, first);
			if (start >= LyricsGapThreshold)
			{
				return (Current: LyricsInstrumentalGlyph, Preview: upcoming, Index: -1, InGap: true);
			}
			return (Current: first, Preview: afterFirst, Index: -1, InGap: false);
		}
		int num = 0;
		for (int i = 0; i < count && _lyricsLines[i].Start <= timeSpan; i++)
		{
			num = i;
		}
		LyricLine lyricLine = _lyricsLines[num];
		string item2 = NextDistinctPreview(num, lyricLine.Text);
		if (string.IsNullOrWhiteSpace(lyricLine.Text))
		{
			return (Current: LyricsInstrumentalGlyph, Preview: item2, Index: num, InGap: true);
		}
		return (Current: lyricLine.Text, Preview: item2, Index: num, InGap: false);
	}

	/// <summary>Next line after <paramref name="index"/> whose text differs from <paramref name="current"/>.</summary>
	private string NextDistinctPreview(int index, string? current)
	{
		for (int i = index + 1; i < _lyricsLines.Count; i++)
		{
			string text = _lyricsLines[i].Text;
			if (string.IsNullOrWhiteSpace(text))
			{
				continue;
			}
			if (!string.Equals(text, current, StringComparison.OrdinalIgnoreCase))
			{
				return FormatLyricPreview(text);
			}
		}
		return string.Empty;
	}

	private void ApplyLyricsDisplay((string Current, string Preview, int Index, bool InGap) state, bool animate)
	{
		if (state.Index == _lyricsIndex
		    && state.InGap == _lyricsInGap
		    && string.Equals(state.Current, LyricsCurrentLine, StringComparison.Ordinal)
		    && string.Equals(state.Preview, LyricsNextLine, StringComparison.Ordinal))
		{
			return;
		}
		if (animate && !_suppressLyricsLineAnim)
		{
			LyricsLineChanging?.Invoke(this, EventArgs.Empty);
		}
		_lyricsIndex = state.Index;
		_lyricsInGap = state.InGap;
		LyricsCurrentLine = state.Current;
		LyricsNextLine = state.Preview;
	}

	private static string FormatLyricPreview(string? text)
	{
		return string.IsNullOrWhiteSpace(text) ? string.Empty : text;
	}

	private void CancelLyricsFetch()
	{
		try
		{
			_lyricsCts?.Cancel();
		}
		catch
		{
		}
		_lyricsCts?.Dispose();
		_lyricsCts = null;
		_lyricsLoading = false;
		TaskCompletionSource lyricsReadyTcs = _lyricsReadyTcs;
		_lyricsReadyTcs = null;
		lyricsReadyTcs?.TrySetResult();
	}

	private static bool LoadLyricsModePreference()
	{
		try
		{
			string path = LyricsSettingsPath();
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

	private static void SaveLyricsModePreference(bool enabled)
	{
		try
		{
			string directoryName = Path.GetDirectoryName(LyricsSettingsPath());
			if (!string.IsNullOrEmpty(directoryName))
			{
				Directory.CreateDirectory(directoryName);
			}
			File.WriteAllText(LyricsSettingsPath(), enabled ? "1" : "0");
		}
		catch
		{
		}
	}

	private static string LyricsSettingsPath()
	{
		return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoundTaskbar", "lyrics_mode");
	}

	private TimeSpan EstimatePosition()
	{
		if (_seekAnimating)
		{
			double num = (_clock.Elapsed.TotalSeconds - _seekAnimStart) / 0.3;
			if (num >= 1.0)
			{
				_seekAnimating = false;
				SetTimelineAnchor(_seekTo, IsPlaying);
				return _seekTo;
			}
			double num2 = 1.0 - Math.Pow(1.0 - Math.Clamp(num, 0.0, 1.0), 3.0);
			double value = (_seekTo - _seekFrom).TotalSeconds * num2;
			return ClampPosition(_seekFrom + TimeSpan.FromSeconds(value));
		}
		if (_playbackRate <= 0.0)
		{
			return _anchorPosition;
		}
		double num3 = _clock.Elapsed.TotalSeconds - _anchorSeconds;
		TimeSpan position = _anchorPosition + TimeSpan.FromSeconds(num3 * _playbackRate);
		return ClampPosition(position);
	}

	private void PublishTimeline(TimeSpan position)
	{
		string text;
		double num;
		if (_liveTimelineActive)
		{
			TimeSpan head = GetExtrapolatedLiveHead();
			(text, num) = LiveTimeline.Format(position, _duration, head);
		}
		else
		{
			text = Format(position) + " / " + Format(_duration);
			num = ((_duration.TotalSeconds <= 0.0) ? 0.0 : Math.Clamp(position.TotalSeconds / _duration.TotalSeconds, 0.0, 1.0));
		}
		double num2 = (_seekAnimating ? 0.0004 : 0.0025);
		if (!(text == TimeText) || !(Math.Abs(num - Progress) < num2))
		{
			TimeText = text;
			Progress = num;
		}
	}

	/// <summary>
	/// Live edge advances in real time even when SMTC is quiet. Position advances with
	/// playback — so at 1× behind live, lag stays ~flat; when paused, lag grows.
	/// </summary>
	private TimeSpan GetExtrapolatedLiveHead()
	{
		TimeSpan head = LiveTimeline.MaxHead(_liveHead, _duration, _liveSeenMaxEnd, _liveSeenMaxSeek);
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
		// Only raise the sticky head. Never let a quieter SMTC sample rewind the
		// wall-clock extrapolation (that used to freeze lag at a constant offset).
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
			// Commit wall-clock into sticky head so sample time stays fresh.
			_liveHead = extrapolated;
			_liveHeadSampledAt = DateTimeOffset.UtcNow;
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
			ClearLiveTimelineState();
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

		// YouTube Live often has no duration / Infinity → SMTC zero duration while playing.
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

		// Absolute End/MaxSeek advance even when seek-window length is stable (YouTube DVR).
		bool headMoved = false;
		if (timelineEnd > _liveSeenMaxEnd + TimeSpan.FromSeconds(1.5))
		{
			headMoved = true;
			_liveTimelineActive = true;
		}
		if (timelineEnd > _liveSeenMaxEnd)
		{
			_liveSeenMaxEnd = timelineEnd;
		}
		if (timelineMaxSeek > _liveSeenMaxSeek + TimeSpan.FromSeconds(1.5))
		{
			headMoved = true;
			_liveTimelineActive = true;
		}
		if (timelineMaxSeek > _liveSeenMaxSeek)
		{
			_liveSeenMaxSeek = timelineMaxSeek;
		}
		NoteLiveHead(LiveTimeline.MaxHead(duration, timelineEnd, timelineMaxSeek));
		if (headMoved)
		{
			_liveTimelineActive = true;
		}

		// Watching with the stream: position stays near the live head while playing.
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

	private void ClearLiveTimelineState()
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
	}

	private static string Format(TimeSpan value)
	{
		if (value.TotalHours >= 1.0)
		{
			return value.ToString("h\\:mm\\:ss");
		}
		return value.ToString("m\\:ss");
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
