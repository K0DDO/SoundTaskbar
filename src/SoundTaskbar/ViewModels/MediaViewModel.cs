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
using SoundTaskbar.Abstractions;
using SoundTaskbar.Abstractions.Timeline;
using SoundTaskbar.Controls;
using SoundTaskbar.Domain.Lyrics;
using SoundTaskbar.Domain.Timeline;
using SoundTaskbar.Domain.Volume;
using SoundTaskbar.Helpers;
using SoundTaskbar.Services;

namespace SoundTaskbar.ViewModels;

/// <summary>
/// Phase 5 façade: implements <see cref="IMediaOrchestrator"/> / <see cref="IWidgetStateSource"/> while
/// ApplyAll / SyncCollection / demote logic still live here (not yet moved into a domain orchestrator).
/// </summary>
public sealed class MediaViewModel : INotifyPropertyChanged, IChipPresenter, IMediaOrchestrator, IWidgetStateSource, IDisposable
{
	private readonly IMediaSessionGateway _media;

	private readonly IAppVolumeGateway _volume;

	private readonly IChipVolumePresenter _volumePresenter;

	private readonly DispatcherTimer _uiTicker;

	private readonly DispatcherTimer _volumeTicker;

	private readonly DispatcherTimer _parkedWatchdog;

	private readonly DispatcherTimer _demoteDelayTimer;

	private readonly SemaphoreSlim _refreshLock = new SemaphoreSlim(1, 1);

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

	private readonly IMediaTimelinePipeline _timelinePipeline = new MediaTimelinePipeline(MediaTimelineOptions.Primary);

	private TimeSpan _duration => _timelinePipeline.Duration;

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

	/// <summary>Hide a paused session from the widget after this idle; show again only on Play.</summary>
	private static readonly TimeSpan PausedHideAfter = TimeSpan.FromMinutes(1.0);

	private readonly Dictionary<string, DateTimeOffset> _pausedSince =
		new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);

	private readonly HashSet<string> _hiddenUntilPlay =
		new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, string> _sideTrackKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	private bool _refreshNeedsFull;

	/// <summary>
	/// Bumped on each track-skip arm. Full SMTC captures that started before the bump
	/// are discarded so rapid next/prev cannot paint a stale title/art over the newer track.
	/// </summary>
	private int _captureEpoch;

	private bool _staleVisuals;

	private BitmapImage? _appIcon;

	private readonly Dictionary<string, BitmapImage?> _iconCache = new Dictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);

	private string? _iconLoadAppId;

	private readonly Dictionary<string, BitmapImage?> _artworkCache = new Dictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, (string Title, string Artist)> _metaCache = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, bool> _kindCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

	private readonly ILyricsGateway _lyrics;

	private readonly ILyricsCoordinator _lyricsCoordinator;

	private bool _isVideo;

	public const string LyricsInstrumentalGlyph = LyricsCoordinator.InstrumentalGlyph;

	public const string LyricsVideoUnsupportedStatus = LyricsCoordinator.VideoUnsupportedStatus;

	private bool _freezeTransportChrome;

	private MediaSessionSnapshot? _pendingLyricsRestartPrimary;

	private bool _pendingLyricsRestartKeepArtwork;

	/// <summary>After progress seek / browser track change, ignore SMTC artwork reloads for this track only.</summary>
	private string? _stickyArtworkTrackKey;

	private long _stickyArtworkUntilMs;

	/// <summary>Browser often pushes favicon first, then real cover — skip the first frame.</summary>
	private string? _browserArtHoldTrackKey;

	private int _browserArtUpdatesForTrack;

	private readonly Dictionary<string, int> _sideBrowserArtUpdates = new(StringComparer.OrdinalIgnoreCase);

	private long _lastTimelineRefreshMs;

	private long _lastLyricsScrubPreviewMs;

	private TimeSpan _lastLyricsScrubPreviewPos = TimeSpan.MinValue;

	/// <summary>Ignore SMTC timeline storms briefly after a progress seek.</summary>
	private long _suppressTimelineRefreshUntilMs;

	/// <summary>Ignore MediaPropertiesChanged full refresh briefly after seek (artwork/audio glitch).</summary>
	private long _suppressMediaRefreshUntilMs;

	private bool _deferredMediaRefresh;

	public const double MeterHeight = 24.0;

	private const double SeekAnimSeconds = 0.3;

	private const int VolumeWriteGraceMs = 280;

	public RelayCommand PreviousCommand { get; }

	public RelayCommand PlayPauseCommand { get; }

	public RelayCommand NextCommand { get; }

	public RelayCommand ToggleMuteCommand { get; }

	public RelayCommand ToggleVolumeCommand { get; }

	/// <summary>Primary chip timeline pipeline (read-only access).</summary>
	public IMediaTimelinePipeline Timeline => _timelinePipeline;

	/// <summary>Primary chip volume presenter (read-only access).</summary>
	public IChipVolumePresenter VolumePresenter => _volumePresenter;

	string? IChipPresenter.SessionKey => string.IsNullOrEmpty(_displayedPrimaryKey) ? null : _displayedPrimaryKey;

	string? IChipPresenter.AppId => string.IsNullOrWhiteSpace(AppId) ? null : AppId;

	System.Windows.Input.ICommand? IChipPresenter.PlayPauseCommand => PlayPauseCommand;

	IMediaTimelinePipeline? IChipPresenter.Timeline => _timelinePipeline;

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
			// Force right=Playing during demote hold so SMTC flicker cannot flip geometry mid-snap.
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
				OnPropertyChanged(nameof(CanScrubProgress));
			}
		}
	}

	public bool IsLyricsMode
	{
		get
		{
			return _lyricsCoordinator.LyricsMode;
		}
		private set => _lyricsCoordinator.SetLyricsMode(value, persist: true);
	}

	/// <summary>Coordinator flipped the runtime lyrics mode: publish VM-level layout side effects.</summary>
	private void OnLyricsModeChanged()
	{
		bool enabled = _lyricsCoordinator.LyricsMode;
		OnPropertyChanged(nameof(IsLyricsMode));
		OnPropertyChanged(nameof(ShowPairAppIcon));
		OnPropertyChanged(nameof(PresentationState));
		if (!_lyricsCoordinator.ShellLocked)
		{
			DesiredWidgetWidth = enabled ? LyricsFullShellWidth : SoloWidgetWidth;
		}
	}

	private void OnLyricsCoordinatorPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(ILyricsCoordinator.LyricsMode))
		{
			OnLyricsModeChanged();
			return;
		}
		OnPropertyChanged(e.PropertyName);
	}

	public void CancelLyricsRestorePending() => _lyricsCoordinator.CancelRestorePending();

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
			if (_lyricsCoordinator.LyricsMode && !_lyricsCoordinator.ShellLocked)
			{
				DesiredWidgetWidth = LyricsShellWidth();
			}
		}
	}

	/// <summary>Same primary width as play+play (v0.2.0): solo − pause trim − play/play trim.</summary>
	public double LyricsPrimaryShellWidth => SoloWidgetWidth - PausePlayTrim - PlayPlayExtraTrim;

	/// <summary>lyrics+play shell matches play+play with a 200px text chip.</summary>
	public double LyricsFullShellWidth => ComputePlayPlayCompositeWidth(LyricsHostFixedWidth);

	public string LyricsCurrentLine => _lyricsCoordinator.LyricsCurrentLine;

	public string LyricsStatus => _lyricsCoordinator.LyricsStatus;

	public string LyricsDisplayCurrent => _lyricsCoordinator.LyricsDisplayCurrent;

	public string LyricsNextLine => _lyricsCoordinator.LyricsNextLine;

	public bool IsLyricsStatus => _lyricsCoordinator.IsLyricsStatus;

	public bool IsLyricsInstrumentalBlock => _lyricsCoordinator.IsLyricsInstrumentalBlock;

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
				OnPropertyChanged(nameof(CanScrubProgress));
			}
		}
	}

	/// <summary>Progress-bar drag/seek — disabled for live streams (DVR scrub is unreliable).</summary>
	public bool CanScrubProgress => HasSession && CanSeek && !_timelinePipeline.IsLiveActive;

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
			return _volumePresenter.VolumeLevel;
		}
		set
		{
			_volumePresenter.QueueVolume(AppId, value);
		}
	}

	public int VolumePercent => (int)Math.Round(Volume * 100f);

	public bool IsMuted => _volumePresenter.IsMuted;

	public bool CanControlVolume => _volumePresenter.CanControlVolume;

	public bool IsVolumeEditorOpen
	{
		get
		{
			return _volumePresenter.IsVolumeEditorOpen;
		}
		set
		{
			_volumePresenter.IsVolumeEditorOpen = value;
		}
	}

	public double PeakLevel => _volumePresenter.PeakLevel;

	private void OnVolumePresenterChanged(object? sender, PropertyChangedEventArgs e)
	{
		switch (e.PropertyName)
		{
			case nameof(IChipVolumePresenter.VolumeLevel):
				OnPropertyChanged("Volume");
				OnPropertyChanged("VolumePercent");
				OnPropertyChanged("VolumeGlyph");
				OnPropertyChanged("MuteGlyph");
				OnPropertyChanged("IsEffectivelyMuted");
				break;
			case nameof(IChipVolumePresenter.IsMuted):
				OnPropertyChanged("IsMuted");
				OnPropertyChanged("VolumeGlyph");
				OnPropertyChanged("MuteGlyph");
				OnPropertyChanged("IsEffectivelyMuted");
				break;
			case nameof(IChipVolumePresenter.CanControlVolume):
				OnPropertyChanged("CanControlVolume");
				CommandManager.InvalidateRequerySuggested();
				break;
			case nameof(IChipVolumePresenter.PeakLevel):
				OnPropertyChanged("PeakLevel");
				OnPropertyChanged("PeakCoverHeight");
				break;
			case nameof(IChipVolumePresenter.IsVolumeEditorOpen):
				OnPropertyChanged("IsVolumeEditorOpen");
				if (_volumePresenter.IsVolumeEditorOpen)
				{
					CloseSideVolumeEditors();
				}
				break;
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

	public event EventHandler<Abstractions.LyricsLineChangingEventArgs>? LyricsLineChanging;

	public event EventHandler? LyricsTrackRefreshing;

	public event EventHandler? LyricsSourceRestarting;

	/// <summary>Preference still on after yield; UI should wipe→enter lyrics (do not snap).</summary>
	public event EventHandler? LyricsRestoreRequested;

	public MediaViewModel(
		IMediaSessionGateway media,
		IAppVolumeGateway volume,
		ILyricsGateway lyrics,
		IDiscordVoiceGateway discordVoice)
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
		_media = media ?? throw new ArgumentNullException(nameof(media));
		_volume = volume ?? throw new ArgumentNullException(nameof(volume));
		_lyrics = lyrics ?? throw new ArgumentNullException(nameof(lyrics));
		_volumePresenter = new ChipVolumePresenter(_volume);
		_volumePresenter.PropertyChanged += OnVolumePresenterChanged;
		Discord = new DiscordViewModel(_volume, discordVoice);
		_lyricsCoordinator = new LyricsCoordinator(_lyrics);
		_lyricsCoordinator.Attach(new LyricsPlaybackContext(this));
		_lyricsCoordinator.PropertyChanged += OnLyricsCoordinatorPropertyChanged;
		_lyricsCoordinator.LyricsLineChanging += (object? _, Abstractions.LyricsLineChangingEventArgs e) => LyricsLineChanging?.Invoke(this, e);
		_lyricsCoordinator.LyricsTrackRefreshing += (object? _, EventArgs e) => LyricsTrackRefreshing?.Invoke(this, e);
		_lyricsCoordinator.LyricsSourceRestarting += (object? _, EventArgs e) => LyricsSourceRestarting?.Invoke(this, e);
		_lyricsCoordinator.LyricsRestoreRequested += (object? _, EventArgs e) => LyricsRestoreRequested?.Invoke(this, e);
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
			if (!_lyricsCoordinator.ShellLocked)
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
			foreach (SideSessionViewModel removed in SideSessions)
			{
				removed.Dispose();
			}
			SideSessions.Clear();
			UpdateParkedWatchdog();
		}
	}

	public void LockLyricsShell(bool locked, bool applyWidth = true)
	{
		_lyricsCoordinator.ShellLocked = locked;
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

	public async Task SetLyricsModeAsync(bool enabled)
	{
		if (IsLyricsMode == enabled)
		{
			return;
		}
		IsLyricsMode = enabled;
		// Disabling keeps the last line on screen so it can slide into the divider frozen.
		_lyricsCoordinator.ResetSession(clearDisplay: enabled);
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
				_lyricsCoordinator.ShowVideoNoLyricsStatus();
			}
			return;
		}
		if (!_lyricsCoordinator.ShellLocked)
		{
			DesiredWidgetWidth = 310.0;
		}
		await RefreshAsync(full: true);
	}

	public void RequestLyricsFetch()
	{
		_lyricsCoordinator.EnsureForTrack();
	}

	public void CommitDeferredLyricsDisplay()
	{
		_lyricsCoordinator.CommitDeferredDisplay();
	}

	public Task WaitForLyricsReadyAsync()
	{
		return _lyricsCoordinator.WaitForReadyAsync();
	}

	public void ShowVideoNoLyricsStatus()
	{
		_lyricsCoordinator.ShowVideoNoLyricsStatus();
	}

	private double LyricsShellWidth()
	{
		// Lyrics / video-notice rail always needs the full play+play composite (text chip + divider).
		double result = _lyricsCoordinator.LyricsMode ? LyricsFullShellWidth : 310.0;
		return result;
	}

	public void ToggleMute()
	{
		if (_volumePresenter.ToggleMute(AppId))
		{
			RefreshSideVolumes();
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
		if (_disposed)
		{
			return;
		}
		_volumePresenter.Refresh(AppId);
		if (_volumePresenter.CanControlVolume)
		{
			RefreshSideVolumes();
		}
	}

	private void RefreshSideVolumes()
	{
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
			_parkedWatchdog.Stop();
			CancelDemoteDelay();
			_lyricsCoordinator.PropertyChanged -= OnLyricsCoordinatorPropertyChanged;
			_lyricsCoordinator.Dispose();
			_media.Changed -= OnMediaChanged;
			_media.TimelineChanged -= OnTimelineChanged;
			Discord.Dispose();
			_volumePresenter.PropertyChanged -= OnVolumePresenterChanged;
			_volumePresenter.Dispose();
			// Gateways are owned by AppComposition.
			_refreshLock.Dispose();
		}
	}

	private void OnMediaChanged(object? sender, EventArgs e)
	{
		long now = Environment.TickCount64;
		if (now < _suppressMediaRefreshUntilMs || _timelinePipeline.IsScrubbing)
		{
			_deferredMediaRefresh = true;
			return;
		}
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
		if (_timelinePipeline.IsScrubbing)
		{
			return;
		}
		long now = Environment.TickCount64;
		if (now < _suppressTimelineRefreshUntilMs)
		{
			return;
		}
		// SMTC can fire dozens of TimelineChanged after a seek — coalesce.
		if (now - _lastTimelineRefreshMs < 120)
		{
			return;
		}
		_lastTimelineRefreshMs = now;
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

	Task IMediaOrchestrator.RefreshAsync(bool full) => RefreshAsync(full, waitForLock: false);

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
				int epochAtStart = _captureEpoch;
				IReadOnlyList<MediaSessionSnapshot> readOnlyList = ((!useFull) ? _media.CaptureAll() : (await _media.CaptureAllFullAsync()));
				if (_disposed)
				{
					break;
				}
				// Artwork/title fetch is slow; another skip may have armed meanwhile.
				if (useFull && epochAtStart != _captureEpoch)
				{
					_refreshNeedsFull = true;
					full = true;
					continue;
				}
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
		NotePlaybackActivity(list);
		list.RemoveAll(s => IsHiddenUntilPlay(s.SessionKey));
		if (list.Count == 0)
		{
			MediaSessionSnapshot mediaSessionSnapshot = TryHoldStickyMediaSession();
			if (mediaSessionSnapshot == null || IsHiddenUntilPlay(mediaSessionSnapshot.SessionKey))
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
		// Pair geometry needs the SMTC playing set. When the parked rail is already open
		// with only one SMTC-playing session, also fold in the visible side if it is
		// playing — otherwise paused+play → play+play never reaches ApplyPairPlan when
		// PickPrimary / focus briefly disagrees with list2 membership.
		List<MediaSessionSnapshot> list3;
		if (list2.Count >= 2 || IsPlayPlay)
		{
			list3 = list2;
		}
		else if (ShowParkedRail)
		{
			list3 = BuildPairPlayingSet(list, list2);
		}
		else
		{
			list3 = list.Where(IsEffectivelyPlaying).ToList();
		}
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
		_lyricsCoordinator.EvaluateRestore(playingMusic);
		if (_lyricsCoordinator.LyricsMode)
		{
			// Yield only when we were already on music lyrics and music stopped while
			// something else plays. Enabling lyrics on a video primary must stay in
			// lyrics mode so UI can collapse the pause chip → "no text" → restore.
			bool previousPrimaryWasMusic = HasSession && !IsVideo;
			if (!playingMusic && list2.Count > 0 && previousPrimaryWasMusic)
			{
				_lyricsCoordinator.ResetSession(clearDisplay: true);
				_lyricsCoordinator.SetLyricsMode(enabled: false, persist: false);
				CancelDemoteDelay();
				_demoteCommitPending = false;
				_forcePrimaryKey = null;
				_forceParkedSideKey = null;
				if (!_lyricsCoordinator.ShellLocked)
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
				if (_lyricsCoordinator.SourceRestartPending)
				{
					_pendingLyricsRestartPrimary = mediaSessionSnapshot3;
					_pendingLyricsRestartKeepArtwork = keepArtwork;
					return;
				}
				if (flag)
				{
					_pendingLyricsRestartPrimary = mediaSessionSnapshot3;
					_pendingLyricsRestartKeepArtwork = keepArtwork;
					_lyricsCoordinator.BeginSourceRestart();
					return;
				}
				RaiseSwapIfNeeded(mediaSessionSnapshot3.SessionKey);
				if (!_lyricsCoordinator.ShellLocked)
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
				_lyricsCoordinator.OnPrimaryApplied(sameLyricsPrimary);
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
			// PickParkedSideKey clears force when rail is open; clear leftover if it was not.
			_forceParkedSideKey = null;
			RaiseSwapIfNeeded(plan.Primary.SessionKey);
			mediaSessionSnapshot3 = ApplyPairPlan(plan, list);
		}
		else
		{
			bool flag2 = IsPlayPlay || _demoteDelayArmed;
			// Side chip for paused+play and paused+paused (same PausedPlay geometry).
			// Previously skipped when primary was paused → forced everything to Single.
			List<MediaSessionSnapshot> list4 = BuildSideList(list, mediaSessionSnapshot3.SessionKey, null);
			if (list4.Count > 0)
			{
				if (flag2)
				{
					HoldPlayPlayDuringDemoteDelay(list, mediaSessionSnapshot3, list4, keepArtwork);
					return;
				}
				RaiseSwapIfNeeded(mediaSessionSnapshot3.SessionKey);
				_parkedDismissPending = false;
				// Both chips playing but list3 missed the pair (3+ sessions / focus race):
				// expand immediately — do not leave paused+play geometry with two ❚❚.
				bool promotePlayPlay = mediaSessionSnapshot3.IsPlaying && list4[0].IsPlaying;
				SyncCollection(
					SideSessions,
					list4,
					freezeTransportIcons: true,
					promotePlayPlay ? list4[0].SessionKey : null);
				if (promotePlayPlay)
				{
					SealPlayPlaySideExpand();
				}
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
					// Trust SMTC play/pause. Overriding pause with WASAPI "audible" left the
					// GUI stuck on ❚❚ while the player was actually paused.
					list.Add(snapshot);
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
		if (!_lyricsCoordinator.SourceRestartPending || _pendingLyricsRestartPrimary == null)
		{
			_lyricsCoordinator.ClearSourceRestart();
			_pendingLyricsRestartPrimary = null;
			return;
		}
		MediaSessionSnapshot pendingLyricsRestartPrimary = _pendingLyricsRestartPrimary;
		bool pendingLyricsRestartKeepArtwork = _pendingLyricsRestartKeepArtwork;
		_lyricsCoordinator.ClearSourceRestart();
		_pendingLyricsRestartPrimary = null;
		CancelDemoteDelay();
		_demoteCommitPending = false;
		_forcePrimaryKey = null;
		_forceParkedSideKey = null;
		RequestParkedDismiss();
		CompleteParkedDismiss();
		if (pendingLyricsRestartPrimary.IsVideo)
		{
			_lyricsCoordinator.SuppressForVideo();
		}
		else
		{
			_lyricsCoordinator.ResetSession(clearDisplay: true);
		}
		if (!_lyricsCoordinator.ShellLocked)
		{
			DesiredWidgetWidth = LyricsShellWidth();
		}
		_primarySessionKey = pendingLyricsRestartPrimary.SessionKey;
		_media.Focus(pendingLyricsRestartPrimary.SessionKey);
		ApplyPrimary(pendingLyricsRestartPrimary, pendingLyricsRestartKeepArtwork);
		if (_lyricsCoordinator.LyricsMode && !pendingLyricsRestartPrimary.IsVideo)
		{
			_lyricsCoordinator.EnsureForTrack();
		}
	}

	private List<MediaSessionSnapshot> BuildSideList(List<MediaSessionSnapshot> enriched, string primaryKey, MediaSessionSnapshot? expanded)
	{
		MediaSessionSnapshot? side = WidgetStatePlanner.SelectSide(
			enriched.Where(s =>
				!IsHiddenUntilPlay(s.SessionKey)
				&& (s.IsPlaying || _volume.IsAppRunning(s.AppId))),
			primaryKey,
			expanded);
		return side == null || IsHiddenUntilPlay(side.SessionKey)
			? new List<MediaSessionSnapshot>()
			: new List<MediaSessionSnapshot> { side };
	}

	/// <summary>
	/// Playing set for an open parked rail when SMTC reports only one Playing session.
	/// Keeps list2, and adds the visible side chip when that session is also Playing so
	/// paused+play → play+play is not missed with a third paused source in the pool.
	/// </summary>
	private List<MediaSessionSnapshot> BuildPairPlayingSet(
		List<MediaSessionSnapshot> enriched,
		List<MediaSessionSnapshot> smtcPlaying)
	{
		if (smtcPlaying.Count >= 2 || SideSessions.Count == 0)
		{
			return smtcPlaying;
		}

		string? sideKey = SideSessions[0].SessionKey;
		if (string.IsNullOrWhiteSpace(sideKey)
			|| smtcPlaying.Any(s => string.Equals(s.SessionKey, sideKey, StringComparison.Ordinal)))
		{
			return smtcPlaying;
		}

		MediaSessionSnapshot? sideSnap = enriched.FirstOrDefault(s =>
			string.Equals(s.SessionKey, sideKey, StringComparison.Ordinal) && s.IsPlaying);
		if (sideSnap == null)
		{
			return smtcPlaying;
		}

		var merged = new List<MediaSessionSnapshot>(smtcPlaying.Count + 1);
		merged.AddRange(smtcPlaying);
		merged.Add(sideSnap);
		return merged;
	}

	/// <summary>
	/// Pin left-chip expand immediately after SyncCollection. Waiting only on
	/// TransitionCoordinator left play+play stuck compact when from==to skipped SnapState.
	/// </summary>
	private void SealPlayPlaySideExpand()
	{
		foreach (SideSessionViewModel side in SideSessions)
		{
			if (!side.ShowExpandedMeta)
			{
				continue;
			}
			side.ExpandProgress = 1.0;
			side.MetaRailWidth = Math.Max(side.MeasuredMetaRailWidth, PlayPlayMetaWidth);
		}
	}

	private void NotePlaybackActivity(IReadOnlyList<MediaSessionSnapshot> sessions)
	{
		DateTimeOffset now = DateTimeOffset.UtcNow;
		foreach (MediaSessionSnapshot session in sessions)
		{
			if (!session.HasSession || string.IsNullOrWhiteSpace(session.SessionKey))
			{
				continue;
			}
			string key = session.SessionKey;
			if (session.IsPlaying)
			{
				_pausedSince.Remove(key);
				_hiddenUntilPlay.Remove(key);
				continue;
			}
			if (_hiddenUntilPlay.Contains(key))
			{
				continue;
			}
			if (!_pausedSince.TryGetValue(key, out DateTimeOffset since))
			{
				_pausedSince[key] = now;
			}
			else if (now - since >= PausedHideAfter)
			{
				_hiddenUntilPlay.Add(key);
				_pausedSince.Remove(key);
			}
		}
	}

	private bool IsHiddenUntilPlay(string? sessionKey) =>
		!string.IsNullOrWhiteSpace(sessionKey) && _hiddenUntilPlay.Contains(sessionKey);

	private bool HasPendingPauseHide()
	{
		if (_pausedSince.Count == 0)
		{
			return false;
		}
		DateTimeOffset now = DateTimeOffset.UtcNow;
		foreach (KeyValuePair<string, DateTimeOffset> pair in _pausedSince)
		{
			if (!_hiddenUntilPlay.Contains(pair.Key) && now - pair.Value >= PausedHideAfter)
			{
				return true;
			}
		}
		return false;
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
		if (_lyricsCoordinator.LyricsMode || _lyricsCoordinator.ShellLocked)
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
			SealPlayPlaySideExpand();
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
				_sideBrowserArtUpdates.Remove(target[i].SessionKey);
				target[i].Dispose();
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
			_sideTrackKeys.TryGetValue(snap.SessionKey, out string? previousSideKey);
			string incomingSideKey = BuildTrackKey(snap.Title, snap.Artist?.Trim() ?? string.Empty);
			bool sideTrackChanged = !string.IsNullOrWhiteSpace(snap.Title)
				&& !string.IsNullOrWhiteSpace(previousSideKey)
				&& !string.Equals(incomingSideKey, previousSideKey, StringComparison.OrdinalIgnoreCase);
			// play+play / parked chip: same cube+slide as primary for music (not video).
			if (sideTrackChanged && ShouldSwipeTrackChange(snap) && !_pendingTrackSkipDir.HasValue)
			{
				ArmTrackSkip(1, snap.SessionKey);
			}
			if (sideTrackChanged && MediaKindHelper.IsBrowserAppId(snap.AppId) && sideSessionViewModel2.Artwork != null)
			{
				_sideBrowserArtUpdates[snap.SessionKey] = 0;
			}
			TryRaiseSideTrackSkip(sideSessionViewModel2, snap);
			ApplySideArtwork(sideSessionViewModel2, snap);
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
			// Collapsing expand without resetting progress left ExpandedChrome visible at
			// meta width 0 (looked like paused+play while Mode was still PlayPlay).
			if (!flag && sideSessionViewModel2.ExpandProgress > 0.0)
			{
				sideSessionViewModel2.ExpandProgress = 0.0;
				sideSessionViewModel2.MetaRailWidth = 0.0;
			}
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
		// Do not steal _primarySessionKey: play on the parked chip must promote
		// paused+play → play+play in place. Stealing primary forced a role swap and
		// often left the left chip compact (paused+play geometry) with two ❚❚.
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
			_lyricsCoordinator.Clear();
			_kindCache.Clear();
			CancelDemoteDelay();
			_demoteCommitPending = false;
			_pendingDemotePrimary = null;
			_pendingDemoteParked = null;
			_pendingLyricsRestartPrimary = null;
			_stickyMediaAppId = null;
			_stickyMediaSessionKey = null;
			_stickyMediaUntil = DateTimeOffset.MinValue;
			_stickyMediaWasPlaying = false;
			_timelinePipeline.ResetLive();
			_emptySessionsGraceUntil = null;
			_primarySessionKey = string.Empty;
			_displayedPrimaryKey = string.Empty;
			_displayedTrackKey = string.Empty;
			_pendingTrackSkipDir = null;
			_pendingTrackSkipSessionKey = null;
			_pendingTrackSkipUntil = null;
			_sideTrackKeys.Clear();
			_sideBrowserArtUpdates.Clear();
			_staleVisuals = true;
			_stickyArtworkTrackKey = null;
			_stickyArtworkUntilMs = 0;
			_browserArtHoldTrackKey = null;
			_browserArtUpdatesForTrack = 0;
			_deferredMediaRefresh = false;
			_freezeTransportChrome = true;
			_timelinePipeline.Freeze();
			IsVolumeEditorOpen = false;
			_volumePresenter.ClearPeak();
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
			_lyricsCoordinator.UnfreezeScrub();
		}
		if (staleVisuals)
		{
			_lyricsCoordinator.OnStaleVisuals();
		}
		_primarySessionKey = snapshot.SessionKey;
		_displayedPrimaryKey = snapshot.SessionKey;
		string incomingTrackKey = BuildTrackKey(snapshot.Title, snapshot.Artist?.Trim() ?? string.Empty);
		bool trackChanged = HasSession
			&& !string.IsNullOrWhiteSpace(snapshot.Title)
			&& !string.IsNullOrWhiteSpace(_displayedTrackKey)
			&& !string.Equals(incomingTrackKey, _displayedTrackKey, StringComparison.OrdinalIgnoreCase);
		// Browser / external next: same cube+slide as Spotify when the track key changes.
		if (trackChanged && ShouldSwipeTrackChange(snapshot) && !_pendingTrackSkipDir.HasValue)
		{
			ArmTrackSkip(1, null);
		}
		if (trackChanged)
		{
			// New song: never keep the previous track's sticky cover (rapid-skip race).
			if (!MediaKindHelper.IsBrowserAppId(snapshot.AppId)
			    || string.IsNullOrWhiteSpace(_stickyArtworkTrackKey)
			    || !string.Equals(incomingTrackKey, _stickyArtworkTrackKey, StringComparison.OrdinalIgnoreCase))
			{
				_stickyArtworkTrackKey = null;
				_stickyArtworkUntilMs = 0;
			}
			if (MediaKindHelper.IsBrowserAppId(snapshot.AppId) && Artwork != null)
			{
				// Hold previous cover through Chrome favicon flash on the new track.
				_stickyArtworkTrackKey = incomingTrackKey;
				_stickyArtworkUntilMs = Environment.TickCount64 + 1200;
				_browserArtHoldTrackKey = incomingTrackKey;
				_browserArtUpdatesForTrack = 0;
			}
			else
			{
				_browserArtHoldTrackKey = null;
				_browserArtUpdatesForTrack = 0;
			}
		}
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
		if (flag)
		{
			_stickyArtworkTrackKey = null;
			_stickyArtworkUntilMs = 0;
			_browserArtHoldTrackKey = null;
			_browserArtUpdatesForTrack = 0;
		}
		AppId = snapshot.AppId;
		IsVideo = snapshot.IsVideo;
		_lastPrimaryWasVideo = snapshot.IsVideo;
		if (IsVideo)
		{
			_lyricsCoordinator.SuppressForVideo();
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
		_timelinePipeline.OnSample(
			new TimelineSample(
				snapshot.SessionKey,
				snapshot.AppId,
				snapshot.Title,
				snapshot.Artist ?? string.Empty,
				snapshot.Position,
				snapshot.Duration,
				snapshot.TimelineEnd,
				snapshot.TimelineMaxSeek,
				snapshot.IsPlaying,
				snapshot.IsVideo,
				snapshot.CanSeek),
			_freezeTransportChrome ? IsPlaying : snapshot.IsPlaying);
		PublishTimeline();
		BitmapImage value;
		if (snapshot.Artwork != null)
		{
			string incomingTrack = BuildTrackKey(snapshot.Title, snapshot.Artist);
			long nowArt = Environment.TickCount64;
			bool stickyWindow = nowArt < _stickyArtworkUntilMs;
			bool sameTrack = string.IsNullOrWhiteSpace(snapshot.Title)
				|| (!string.IsNullOrWhiteSpace(_stickyArtworkTrackKey)
				    && string.Equals(incomingTrack, _stickyArtworkTrackKey, StringComparison.OrdinalIgnoreCase));
			bool browserHold = Artwork != null
				&& MediaKindHelper.IsBrowserAppId(snapshot.AppId)
				&& !string.IsNullOrWhiteSpace(_browserArtHoldTrackKey)
				&& string.Equals(incomingTrack, _browserArtHoldTrackKey, StringComparison.OrdinalIgnoreCase);
			if (browserHold)
			{
				_browserArtUpdatesForTrack++;
				_artworkCache[snapshot.SessionKey] = snapshot.Artwork;
				// 1st frame is often the Chrome/site icon; wait for a 2nd update or timeout.
				if (_browserArtUpdatesForTrack < 2 && stickyWindow)
				{
					// keep previous Artwork
				}
				else
				{
					_stickyArtworkTrackKey = null;
					_stickyArtworkUntilMs = 0;
					_browserArtHoldTrackKey = null;
					_browserArtUpdatesForTrack = 0;
					Artwork = snapshot.Artwork;
				}
			}
			else if (Artwork != null && stickyWindow && sameTrack)
			{
				// Post-seek settle: keep the visible cover.
				_artworkCache[snapshot.SessionKey] = snapshot.Artwork;
			}
			else
			{
				_stickyArtworkTrackKey = null;
				_stickyArtworkUntilMs = 0;
				_browserArtHoldTrackKey = null;
				_browserArtUpdatesForTrack = 0;
				Artwork = snapshot.Artwork;
			}
		}
		else if ((staleVisuals || !keepArtwork) && Artwork == null && _artworkCache.TryGetValue(snapshot.SessionKey, out value))
		{
			Artwork = value;
		}
		HasSession = true;
		if (_lyricsCoordinator.LyricsMode && !IsVideo)
		{
			_lyricsCoordinator.EnsureForTrack();
		}
		CommandManager.InvalidateRequerySuggested();
	}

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
				if (_lyricsCoordinator.LyricsMode && _lyricsCoordinator.HasTimedLines && !_lyricsCoordinator.IsDisplayDeferred)
				{
					_timelinePipeline.JumpTo(TimeSpan.Zero, IsPlaying, 1.25);
					PublishTimeline();
					_lyricsCoordinator.SnapToPosition(TimeSpan.Zero);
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
		_captureEpoch++;
		_pendingTrackSkipDir = direction;
		_pendingTrackSkipSessionKey = sessionKey;
		_pendingTrackSkipUntil = DateTimeOffset.UtcNow.AddMilliseconds(3500.0);
		if (_lyricsCoordinator.LyricsMode && string.IsNullOrEmpty(sessionKey))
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
		_lyricsCoordinator.PrepareForPrimarySkip(direction);
		if (!string.IsNullOrEmpty(_primarySessionKey))
		{
			_metaCache.Remove(_primarySessionKey);
		}
		_ = RefreshAsync(full: true);
	}

	private void CancelTrackSkipArm()
	{
		int? pendingTrackSkipDir = _pendingTrackSkipDir;
		if (pendingTrackSkipDir.HasValue)
		{
			_pendingTrackSkipDir = null;
			_pendingTrackSkipSessionKey = null;
			_pendingTrackSkipUntil = null;
			_lyricsCoordinator.UnfreezeScrub();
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
		if (pendingTrackSkipDir.HasValue
		    && !string.IsNullOrEmpty(_pendingTrackSkipSessionKey)
		    && string.Equals(_pendingTrackSkipSessionKey, snap.SessionKey, StringComparison.OrdinalIgnoreCase))
		{
			_sideTrackKeys.TryGetValue(snap.SessionKey, out string? value);
			TryCommitTrackSkip(snap, value ?? string.Empty);
		}
	}

	private void ApplySideArtwork(SideSessionViewModel side, MediaSessionSnapshot snap)
	{
		if (snap.Artwork == null)
		{
			return;
		}
		if (MediaKindHelper.IsBrowserAppId(snap.AppId)
		    && side.Artwork != null
		    && _sideBrowserArtUpdates.TryGetValue(snap.SessionKey, out int updates)
		    && updates < 1)
		{
			_sideBrowserArtUpdates[snap.SessionKey] = updates + 1;
			_artworkCache[snap.SessionKey] = snap.Artwork;
			return;
		}
		_sideBrowserArtUpdates.Remove(snap.SessionKey);
		side.Artwork = snap.Artwork;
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
		if (snapshot.IsVideo && !ShouldSwipeTrackChange(snapshot))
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
				// Keep browser cover sticky through favicon; clear only for non-browser.
				if (!MediaKindHelper.IsBrowserAppId(snapshot.AppId))
				{
					_stickyArtworkTrackKey = null;
					_stickyArtworkUntilMs = 0;
					_browserArtHoldTrackKey = null;
					_browserArtUpdatesForTrack = 0;
				}
				// Start searching lyrics for the new track immediately (before ApplyPrimary finishes).
				_lyricsCoordinator.OnTrackChanged(snapshot.Title, snapshot.Artist ?? string.Empty, snapshot.Duration, snapshot.IsVideo, snapshot.AppId, value);
				TrackSkipping?.Invoke(this, new TrackSkipEventArgs(value, pendingTrackSkipSessionKey));
			}
		}
	}

	/// <summary>Music apps and browser music get the cube/slide track-skip; pure video does not.</summary>
	private static bool ShouldSwipeTrackChange(MediaSessionSnapshot snap)
	{
		if (MediaKindHelper.IsKnownMusicAppId(snap.AppId))
		{
			return true;
		}
		if (MediaKindHelper.LooksLikeMusicWebSession(snap.AppId, snap.Title, snap.Artist))
		{
			return true;
		}
		if (MediaKindHelper.IsBrowserAppId(snap.AppId))
		{
			// Browser music / YouTube Music style — swipe even if SMTC briefly marks Video.
			return !snap.IsVideo || snap.CanSkipNext || snap.CanSkipPrevious;
		}
		return !snap.IsVideo;
	}

	private static string BuildTrackKey(string title, string artist)
	{
		return LyricsCoordinator.BuildTrackKey(title, artist);
	}

	/// <summary>Click/scrub on the primary progress bar (0..1 of the seekable span).</summary>
	public async Task SeekToProgressAsync(double progress)
	{
		await ScrubToProgressAsync(progress, commitToPlayer: true);
	}

	/// <summary>Start primary progress scrub — freezes bar/time and lyric morphs.</summary>
	public void BeginPrimaryProgressScrub()
	{
		if (!CanScrubProgress)
		{
			return;
		}
		_lastLyricsScrubPreviewMs = 0;
		_lastLyricsScrubPreviewPos = TimeSpan.MinValue;
		if (!_timelinePipeline.IsScrubbing)
		{
			_timelinePipeline.BeginScrub(_timelinePipeline.EstimatePosition());
		}
		if (_lyricsCoordinator.LyricsMode)
		{
			_lyricsCoordinator.FreezeScrub();
		}
	}

	/// <summary>Release primary scrub freeze after mouse-up seek.</summary>
	public void EndPrimaryProgressScrub()
	{
		_timelinePipeline.EndScrub();
		if (_lyricsCoordinator.LyricsMode)
		{
			_lyricsCoordinator.UnfreezeScrub();
		}
	}

	/// <summary>
	/// Scrub primary timeline. Preview freezes UI only; commit seeks SMTC once on release.
	/// </summary>
	public async Task ScrubToProgressAsync(double progress, bool commitToPlayer)
	{
		if (!CanScrubProgress)
		{
			return;
		}
		TimeSpan span = SeekableSpan(_timelinePipeline);
		if (span <= TimeSpan.Zero)
		{
			return;
		}
		double ratio = Math.Clamp(progress, 0.0, 1.0);
		TimeSpan target = TimeSpan.FromSeconds(span.TotalSeconds * ratio);
		if (!commitToPlayer)
		{
			if (_timelinePipeline.IsScrubbing)
			{
				_timelinePipeline.UpdateScrub(target);
			}
			else
			{
				_timelinePipeline.BeginScrub(target);
			}
			PublishTimeline();
			if (_lyricsCoordinator.LyricsMode)
			{
				PreviewLyricsWhileScrubbing(target);
			}
			return;
		}
		_timelinePipeline.EndScrub();
		await SeekPrimaryToAsync(target);
		if (_lyricsCoordinator.LyricsMode)
		{
			_lyricsCoordinator.UnfreezeScrub();
		}
	}

	private void PreviewLyricsWhileScrubbing(TimeSpan target)
	{
		long now = Environment.TickCount64;
		// Snap immediately when the sung line would change a lot; otherwise throttle UI churn.
		bool jumped = _lastLyricsScrubPreviewPos == TimeSpan.MinValue
			|| Math.Abs((target - _lastLyricsScrubPreviewPos).TotalSeconds) >= 1.0;
		if (!jumped && now - _lastLyricsScrubPreviewMs < 50)
		{
			return;
		}
		_lastLyricsScrubPreviewMs = now;
		_lastLyricsScrubPreviewPos = target;
		_lyricsCoordinator.PreviewScrubToPosition(target);
	}

	/// <summary>Click/scrub on a parked chip progress bar.</summary>
	public async Task SeekSideToProgressAsync(string sessionKey, double progress)
	{
		await ScrubSideToProgressAsync(sessionKey, progress, commitToPlayer: true);
	}

	public void BeginSideProgressScrub(string sessionKey)
	{
		SideSessionViewModel? side = SideSessions.FirstOrDefault(s =>
			string.Equals(s.SessionKey, sessionKey, StringComparison.OrdinalIgnoreCase));
		side?.BeginProgressScrub();
	}

	public void EndSideProgressScrub(string sessionKey)
	{
		SideSessionViewModel? side = SideSessions.FirstOrDefault(s =>
			string.Equals(s.SessionKey, sessionKey, StringComparison.OrdinalIgnoreCase));
		side?.EndProgressScrub();
	}

	/// <summary>
	/// Scrub a side chip timeline. Preview locally; optionally commit SMTC seek.
	/// </summary>
	public async Task ScrubSideToProgressAsync(string sessionKey, double progress, bool commitToPlayer)
	{
		if (string.IsNullOrWhiteSpace(sessionKey))
		{
			return;
		}
		SideSessionViewModel? side = SideSessions.FirstOrDefault(s =>
			string.Equals(s.SessionKey, sessionKey, StringComparison.OrdinalIgnoreCase));
		if (side == null || !side.CanScrubProgress)
		{
			return;
		}
		MediaSessionSnapshot snap = _media.Capture(sessionKey);
		if (!snap.HasSession || !snap.CanSeek)
		{
			return;
		}
		IMediaTimelinePipeline pipeline = side.Timeline;
		TimeSpan span = SeekableSpan(pipeline);
		if (span <= TimeSpan.Zero)
		{
			span = snap.Duration > TimeSpan.Zero ? snap.Duration : snap.TimelineMaxSeek;
		}
		if (span <= TimeSpan.Zero)
		{
			return;
		}
		double ratio = Math.Clamp(progress, 0.0, 1.0);
		TimeSpan target = TimeSpan.FromSeconds(span.TotalSeconds * ratio);
		if (!commitToPlayer)
		{
			side.PreviewJump(target);
			return;
		}
		pipeline.EndScrub();
		if (await _media.SeekToAsync(target, sessionKey))
		{
			pipeline.JumpTo(target, side.IsPlaying, 1.25);
			side.ApplyTimeline(target, span, snap.TimelineEnd, snap.TimelineMaxSeek);
		}
	}

	private async Task SeekPrimaryToAsync(TimeSpan target)
	{
		if (target < TimeSpan.Zero)
		{
			target = TimeSpan.Zero;
		}
		if (await _media.SeekToAsync(target, _primarySessionKey))
		{
			long now = Environment.TickCount64;
			// SMTC often re-pushes thumbnail (sometimes the app glyph) right after seek.
			_stickyArtworkTrackKey = _displayedTrackKey;
			_stickyArtworkUntilMs = now + 1600;
			// Hold local clock / skip MediaProperties storms that chirp audio and flash art.
			_suppressTimelineRefreshUntilMs = now + 700;
			_suppressMediaRefreshUntilMs = now + 900;
			_timelinePipeline.JumpTo(target, IsPlaying, 2.4);
			PublishTimeline();
			if (_lyricsCoordinator.LyricsMode)
			{
				_lyricsCoordinator.SnapToPosition(target);
			}
		}
	}

	private static TimeSpan SeekableSpan(IMediaTimelinePipeline pipeline)
	{
		TimeSpan span = pipeline.Duration;
		if (pipeline.IsLiveActive && pipeline.Current.Position > span)
		{
			span = pipeline.Current.Position;
		}
		// Prefer UI duration; live head may exceed SMTC duration window.
		if (pipeline.IsLiveActive)
		{
			TimeSpan headGuess = pipeline.Duration;
			if (headGuess > span)
			{
				span = headGuess;
			}
		}
		return span;
	}

	private void BeginSeekAnimation(double deltaSeconds)
	{
		TimeSpan target = EstimatePosition() + TimeSpan.FromSeconds(deltaSeconds);
		if (target < TimeSpan.Zero)
		{
			target = TimeSpan.Zero;
		}
		_timelinePipeline.BeginSeekAnimation(deltaSeconds);
		PublishTimeline();
		if (_lyricsCoordinator.LyricsMode && deltaSeconds < 0.0)
		{
			_lyricsCoordinator.SnapToPosition(target);
		}
	}

	private void TickProgress()
	{
		long nowTick = Environment.TickCount64;
		if (_deferredMediaRefresh
		    && nowTick >= _suppressMediaRefreshUntilMs
		    && !_timelinePipeline.IsScrubbing)
		{
			_deferredMediaRefresh = false;
			RefreshAsync(full: true);
		}
		DateTimeOffset? emptySessionsGraceUntil = _emptySessionsGraceUntil;
		if (emptySessionsGraceUntil.HasValue && DateTimeOffset.UtcNow >= _emptySessionsGraceUntil.Value)
		{
			RefreshAsync(full: true);
		}
		else if (HasPendingPauseHide())
		{
			RefreshAsync(full: false);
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
		_timelinePipeline.OnUiTick();
		PublishTimeline();
		if (_timelinePipeline.IsScrubbing)
		{
			return;
		}
		TimeSpan position = _timelinePipeline.Current.Position;
		if (_lyricsCoordinator.LyricsMode)
		{
			_lyricsCoordinator.SyncToPosition(position);
		}
	}

	private TimeSpan EstimatePosition()
	{
		return _timelinePipeline.EstimatePosition();
	}

	/// <summary>Live playback view handed to <see cref="ILyricsCoordinator"/>.</summary>
	private sealed class LyricsPlaybackContext : ILyricsPlaybackContext
	{
		private readonly MediaViewModel _owner;

		public LyricsPlaybackContext(MediaViewModel owner)
		{
			_owner = owner;
		}

		public bool HasSession => _owner.HasSession;

		public bool IsVideo => _owner.IsVideo;

		public bool IsPlaying => _owner.IsPlaying;

		public string Title => _owner.Title;

		public string Artist => _owner.Artist;

		public string AppId => _owner.AppId;

		public TimeSpan Duration => _owner._duration;

		public bool IsPrimaryTrackSkipPending =>
			_owner._pendingTrackSkipDir.HasValue && string.IsNullOrEmpty(_owner._pendingTrackSkipSessionKey);

		public TimeSpan EstimatePosition() => _owner.EstimatePosition();

		public bool IsAppRunning(string appId) => _owner._volume.IsAppRunning(appId);
	}

	/// <summary>Pushes the pipeline's current UI state into TimeText / Progress (with change hysteresis).</summary>
	private void PublishTimeline()
	{
		TimelineUiState state = _timelinePipeline.Current;
		double threshold = _timelinePipeline.SeekAnimating ? 0.0004 : 0.0025;
		if (!(state.TimeText == TimeText) || !(Math.Abs(state.Progress - Progress) < threshold))
		{
			TimeText = state.TimeText;
			Progress = state.Progress;
		}
		OnPropertyChanged(nameof(CanScrubProgress));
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
