using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SoundTaskbar.Abstractions;
using SoundTaskbar.Abstractions.Timeline;
using SoundTaskbar.Controls;
using SoundTaskbar.Domain.Timeline;
using SoundTaskbar.Domain.Volume;
using SoundTaskbar.Helpers;
using SoundTaskbar.Services;

namespace SoundTaskbar.ViewModels;

public sealed class SideSessionViewModel : INotifyPropertyChanged, IChipPresenter, IDisposable
{
	public const double MeterHeight = 22.0;

	private readonly IChipVolumePresenter _volumePresenter;

	private readonly Action _onVolumeEditorOpened;

	private readonly Action? _onChipLayoutChanged;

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

	private readonly IMediaTimelinePipeline _timelinePipeline = new MediaTimelinePipeline(MediaTimelineOptions.Side);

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

	/// <summary>Parked chip timeline pipeline (read-only access).</summary>
	public IMediaTimelinePipeline Timeline => _timelinePipeline;

	/// <summary>Parked chip volume presenter (read-only access).</summary>
	public IChipVolumePresenter VolumePresenter => _volumePresenter;

	string? IChipPresenter.SessionKey => string.IsNullOrEmpty(SessionKey) ? null : SessionKey;

	string? IChipPresenter.AppId => string.IsNullOrWhiteSpace(AppId) ? null : AppId;

	ICommand? IChipPresenter.PlayPauseCommand => ToggleCommand;

	IMediaTimelinePipeline? IChipPresenter.Timeline => _timelinePipeline;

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
			return _volumePresenter.VolumeLevel;
		}
		set
		{
			_volumePresenter.QueueVolume(AppId, value);
		}
	}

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

	private void OnVolumePresenterChanged(object? sender, PropertyChangedEventArgs e)
	{
		switch (e.PropertyName)
		{
			case nameof(IChipVolumePresenter.VolumeLevel):
				OnPropertyChanged("Volume");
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
					_onVolumeEditorOpened();
				}
				OnPropertyChanged("EffectiveMetaRailWidth");
				break;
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
			return _volumePresenter.PeakLevel;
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

	/// <summary>Progress-bar drag/seek — off while this chip is in live mode.</summary>
	public bool CanScrubProgress => _canSeek && !_timelinePipeline.IsLiveActive;

	public TransportIconKind PreviousIconKind => (!_usesSkipIcons) ? TransportIconKind.SeekBack : TransportIconKind.SkipPrevious;

	public TransportIconKind NextIconKind => _usesSkipIcons ? TransportIconKind.SkipNext : TransportIconKind.SeekForward;

	public string OverlayGlyph => IsPlaying ? "❚❚" : "▶";

	public event PropertyChangedEventHandler? PropertyChanged;

	public SideSessionViewModel(string sessionKey, IAppVolumeGateway volume, Action onVolumeEditorOpened, Action? onChipLayoutChanged, Func<string, Task> toggleAsync, Func<string, Task> previousAsync, Func<string, Task> nextAsync)
	{
		//IL_015a: Unknown result type (might be due to invalid IL or missing references)
		//IL_015f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0179: Expected Obj, but got Unknown
		SideSessionViewModel sideSessionViewModel = this;
		SessionKey = sessionKey;
		_volumePresenter = new ChipVolumePresenter(volume ?? throw new ArgumentNullException(nameof(volume)));
		_volumePresenter.PropertyChanged += OnVolumePresenterChanged;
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
	}

	public void Dispose()
	{
		_volumePresenter.PropertyChanged -= OnVolumePresenterChanged;
		_volumePresenter.Dispose();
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
		_timelinePipeline.OnSample(new TimelineSample(
			SessionKey,
			AppId,
			Title,
			Artist,
			position,
			duration,
			timelineEnd,
			timelineMaxSeek,
			IsPlaying,
			IsVideo,
			_canSeek));
		if (_timelinePipeline.Duration > TimeSpan.Zero)
		{
			DurationText = FormatTime(_timelinePipeline.Duration);
		}
		PublishTime();
	}

	/// <summary>Local scrub preview without waiting for an SMTC sample.</summary>
	public void PreviewJump(TimeSpan position)
	{
		if (!CanScrubProgress)
		{
			return;
		}
		if (_timelinePipeline.IsScrubbing)
		{
			_timelinePipeline.UpdateScrub(position);
		}
		else
		{
			_timelinePipeline.BeginScrub(position);
		}
		PublishTime();
	}

	public void BeginProgressScrub()
	{
		if (!CanScrubProgress)
		{
			return;
		}
		if (!_timelinePipeline.IsScrubbing)
		{
			_timelinePipeline.BeginScrub(_timelinePipeline.EstimatePosition());
			PublishTime();
		}
	}

	public void EndProgressScrub()
	{
		_timelinePipeline.EndScrub();
	}

	public void TickTimelineClock()
	{
		_timelinePipeline.OnUiTick();
		PublishTime();
	}

	private void PublishTime()
	{
		TimelineUiState state = _timelinePipeline.Current;
		if (state.TimeText != TimeText)
		{
			TimeText = state.TimeText;
		}
		if (!(Math.Abs(state.Progress - Progress) < 0.0025))
		{
			Progress = state.Progress;
		}
		OnPropertyChanged(nameof(CanScrubProgress));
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
			double val3 = TextMeasure.Width(_timelinePipeline.IsLiveActive ? "-0:00" : "0:00 / 0:00", 8.0, FontWeights.Normal);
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
		OnPropertyChanged(nameof(CanScrubProgress));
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
		_volumePresenter.Refresh(AppId);
	}

	public void CloseVolumeEditor()
	{
		_volumePresenter.CloseEditor();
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
		_volumePresenter.ToggleMute(AppId);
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
