using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SoundTaskbar.Controls;
using SoundTaskbar.Helpers;
using SoundTaskbar.Services;

namespace SoundTaskbar.ViewModels;

/// <summary>Old primary becomes a side chip, the side chip <see cref="ToKey"/> becomes primary.</summary>
public sealed class PrimarySwapEventArgs(string fromKey, string toKey) : EventArgs
{
    public string FromKey { get; } = fromKey;
    public string ToKey { get; } = toKey;
}

/// <summary>
/// Audio track skip on primary or a side chip.
/// <see cref="Direction"/> +1 = next, -1 = previous.
/// <see cref="SessionKey"/> null/empty = primary; otherwise the side chip session.
/// </summary>
public sealed class TrackSkipEventArgs(int direction, string? sessionKey = null) : EventArgs
{
    /// <summary>+1 next, -1 previous.</summary>
    public int Direction { get; } = direction;

    /// <summary>Null/empty = primary rail; otherwise parked side chip key.</summary>
    public string? SessionKey { get; } = sessionKey;

    public bool IsPrimary => string.IsNullOrEmpty(SessionKey);
}

/// <summary>
/// play+play → pause+play (2+ side chips ok). <see cref="PrimaryChanged"/> false = chip shrink;
/// true = hide/settle/show restart. <see cref="FromExpandedKey"/> is the play chip that collapses.
/// </summary>
public sealed class PlayPlayDemoteEventArgs(
    string fromPrimaryKey,
    string toPrimaryKey,
    string? fromExpandedKey) : EventArgs
{
    public string FromPrimaryKey { get; } = fromPrimaryKey;
    public string ToPrimaryKey { get; } = toPrimaryKey;
    public string? FromExpandedKey { get; } = fromExpandedKey;

    public bool PrimaryChanged =>
        !string.Equals(FromPrimaryKey, ToPrimaryKey, StringComparison.Ordinal);
}

public sealed class MediaViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly MediaSessionService _media;
    private readonly AppVolumeService _volume;
    private readonly DispatcherTimer _uiTicker;
    private readonly DispatcherTimer _volumeTicker;
    private readonly DispatcherTimer _volumeHideTimer;
    private readonly DispatcherTimer _parkedWatchdog;
    private readonly DispatcherTimer _demoteDelayTimer;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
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
    /// <summary>Frozen solo baseline width — do not change for pause+play composition.</summary>
    public const double SoloWidgetWidth = 310;

    /// <summary>Play zone is slightly narrower than solo when a pause chip sits beside it.</summary>
    public const double PausePlayTrim = 28;

    /// <summary>Extra primary trim in play+play (name→icon + tighter meta). Frozen pause+play keeps PausePlayTrim only.</summary>
    public const double PlayPlayExtraTrim = 32;

    /// <summary>Fixed left meta width in play+play (matches typical primary meta; no live reflow).</summary>
    public const double PlayPlayMetaWidth = 96;

    /// <summary>ParkedDivider width 2.5 + margins 8+6.</summary>
    public const double PausePlayDividerChrome = 16.5;

    /// <summary>Default / min host width for the left lyrics chip.</summary>
    public const double LyricsHostMinWidth = 80;

    /// <summary>Cap so a long line cannot steal the whole taskbar.</summary>
    public const double LyricsHostMaxWidth = 420;

    private double _desiredWidgetWidth = SoloWidgetWidth;
    /// <summary>Next plan should keep this key on the side (divider swap).</summary>
    private string? _forceParkedSideKey;
    /// <summary>Next plan should use this primary even if paused (divider swap).</summary>
    private string? _forcePrimaryKey;
    private DateTimeOffset? _emptySessionsGraceUntil;
    private long _lastPrimaryAliveCheckMs;
    /// <summary>Brief hold for Win+D SMTC blips; tab/app close still collapses after this.</summary>
    private const int EmptySessionsGraceMs = 900;
    /// <summary>Side rail cap: expanded play chip + small paused chips, separated by dividers.</summary>
    private const int MaxSideChips = 5;
    /// <summary>Layout restart hide in flight — pause+play data waits for <see cref="CommitDemoteLayout"/>.</summary>
    private bool _demoteCommitPending;
    private MediaSessionSnapshot? _pendingDemotePrimary;
    private List<MediaSessionSnapshot>? _pendingDemoteParked;
    private bool _pendingDemoteKeepArtwork;
    /// <summary>Waiting 1s after pause before demote animation; cancelled if play resumes.</summary>
    private bool _demoteDelayArmed;
    private string? _demoteDelayFromPrimary;
    private string? _demoteDelayFromExpanded;
    private const int DemoteDelayMs = 1000;
    private string _displayedPrimaryKey = string.Empty;
    /// <summary>Title|Artist fingerprint of what primary UI currently shows.</summary>
    private string _displayedTrackKey = string.Empty;
    /// <summary>+1 / -1 while waiting for SMTC to report a new track after skip; null = idle.</summary>
    private int? _pendingTrackSkipDir;
    private string? _pendingTrackSkipSessionKey;
    private DateTimeOffset? _pendingTrackSkipUntil;
    private const int TrackSkipWaitMs = 3500;
    /// <summary>Last shown Title|Artist per side chip (for skip-cube detection).</summary>
    private readonly Dictionary<string, string> _sideTrackKeys = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Set when RefreshAsync is busy so the in-flight pass re-runs full after.</summary>
    private bool _refreshNeedsFull;
    private bool _staleVisuals;
    private BitmapImage? _appIcon;
    private readonly Dictionary<string, BitmapImage?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private string? _iconLoadAppId;
    private readonly Dictionary<string, BitmapImage?> _artworkCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Title, string Artist)> _metaCache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _kindCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LyricsService _lyrics = new();
    private bool _lyricsMode;
    private string _lyricsPrev = string.Empty;
    private string _lyricsCurrent = string.Empty;
    private string _lyricsNext = string.Empty;
    private string _lyricsStatus = string.Empty;
    private IReadOnlyList<LyricLine> _lyricsLines = Array.Empty<LyricLine>();
    private int _lyricsIndex = -1;
    private string? _lyricsTrackKey;
    private CancellationTokenSource? _lyricsCts;
    private bool _lyricsLoading;
    private double _lyricsHostWidth = 160;

    public const double MeterHeight = 24;
    private const double SeekAnimSeconds = 0.3;
    private const int VolumeWriteGraceMs = 280;

    public MediaViewModel()
    {
        _media = new MediaSessionService();
        _volume = new AppVolumeService();
        _lyricsMode = LoadLyricsModePreference();
        _media.Changed += OnMediaChanged;
        _media.TimelineChanged += OnTimelineChanged;

        PreviousCommand = new RelayCommand(
            async _ => await GoPreviousAsync(),
            _ => CanGoPrevious);
        PlayPauseCommand = new RelayCommand(
            async _ =>
            {
                if (IsVolumeEditorOpen)
                {
                    IsVolumeEditorOpen = false;
                }

                CloseSideVolumeEditors();
                await _media.TogglePlayPauseAsync(_primarySessionKey);
            },
            _ => CanTogglePlayback);
        NextCommand = new RelayCommand(
            async _ => await GoNextAsync(),
            _ => CanGoNext);
        ToggleMuteCommand = new RelayCommand(
            _ =>
            {
                CloseSideVolumeEditors();
                ToggleMute();
            },
            _ => CanControlVolume);
        ToggleVolumeCommand = new RelayCommand(
            _ =>
            {
                RefreshVolume();
                if (!CanControlVolume)
                {
                    return;
                }

                IsVolumeEditorOpen = !IsVolumeEditorOpen;
            },
            _ => CanControlVolume);

        // SMTC position updates sparsely — interpolate locally for a smooth progress bar.
        _uiTicker = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _uiTicker.Tick += (_, _) => TickProgress();

        // Peak meter + live volume sync with the app mixer.
        _volumeTicker = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _volumeTicker.Tick += (_, _) => RefreshVolume();

        _volumeHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _volumeHideTimer.Tick += (_, _) =>
        {
            _volumeHideTimer.Stop();
            IsVolumeEditorOpen = false;
        };

        // SMTC can keep a zombie paused session after quit — poll + process check.
        // 400ms is enough with cached IsAppRunning; 100ms was pure process-scan churn.
        _parkedWatchdog = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _parkedWatchdog.Tick += (_, _) => OnParkedWatchdog();

        _demoteDelayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(DemoteDelayMs) };
        _demoteDelayTimer.Tick += (_, _) => OnDemoteDelayElapsed();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? ParkedLayoutChanged;

    /// <summary>
    /// Raised right before a side session takes over the primary slot (roles swap).
    /// UI snapshots the old frame here, before any bound property changes.
    /// </summary>
    public event EventHandler<PrimarySwapEventArgs>? PrimarySwapping;

    /// <summary>
    /// play+play → pause+play: UI restarts layout (hide → commit → show like cold start).
    /// </summary>
    public event EventHandler<PlayPlayDemoteEventArgs>? PlayPlayDemoting;

    /// <summary>
    /// Fired on the UI thread before TrySkip* — snapshot old art/title for the cube.
    /// </summary>
    public event EventHandler<TrackSkipEventArgs>? TrackSkipPreparing;

    /// <summary>
    /// Audio next/prev changed the track — start horizontal cube before new meta binds.
    /// </summary>
    public event EventHandler<TrackSkipEventArgs>? TrackSkipping;

    /// <summary>Armed skip expired without a title change — discard prepared ghosts.</summary>
    public event EventHandler? TrackSkipCancelled;

    public RelayCommand PreviousCommand { get; }
    public RelayCommand PlayPauseCommand { get; }
    public RelayCommand NextCommand { get; }
    public RelayCommand ToggleMuteCommand { get; }
    public RelayCommand ToggleVolumeCommand { get; }

    public ObservableCollection<SideSessionViewModel> SideSessions { get; } = new();

    public int SeekSeconds => MediaSessionService.SeekStepSeconds;

    /// <summary>Two playing sources: side chip expanded (play+play).</summary>
    public bool IsPlayPlay =>
        ShowParkedRail && SideSessions.Any(s => s.ShowExpandedMeta);

    /// <summary>play+play → icon only (name width animated in UI); solo/pause+play → icon + name.</summary>
    public bool ShowPairAppIcon => IsPlayPlay;

    public Visibility AppIconVisibility =>
        AppIcon is not null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Name stays in tree; MainWindow collapses width for play+play / volume.</summary>
    public Visibility SourceLabelVisibility => Visibility.Visible;

    public double DesiredWidgetWidth
    {
        get => _desiredWidgetWidth;
        private set => SetField(ref _desiredWidgetWidth, value);
    }

    /// <summary>pause+play shell width, or solo when parked is absent.</summary>
    public double ComputeParkedCompositeWidth(double? parkedMeasuredWidth)
    {
        if (parkedMeasuredWidth is null || parkedMeasuredWidth < 1)
        {
            return SoloWidgetWidth;
        }

        return SoloWidgetWidth - PausePlayTrim + parkedMeasuredWidth.Value + PausePlayDividerChrome;
    }

    /// <summary>play+play: tighter primary + measured expanded chip + divider.</summary>
    public double ComputePlayPlayCompositeWidth(double parkedMeasuredWidth) =>
        SoloWidgetWidth - PausePlayTrim - PlayPlayExtraTrim + parkedMeasuredWidth + PausePlayDividerChrome;

    /// <summary>
    /// pause+play only. play+play width is driven by MainWindow morph (measured).
    /// </summary>
    public void ApplyParkedCompositeWidth(double? parkedMeasuredWidth)
    {
        if (IsPlayPlay)
        {
            return;
        }

        if (parkedMeasuredWidth is null || parkedMeasuredWidth < 1 || !ShowParkedRail)
        {
            DesiredWidgetWidth = _lyricsMode
                ? SoloWidgetWidth + LyricsRailWidth
                : SoloWidgetWidth;
            return;
        }

        DesiredWidgetWidth = ComputeParkedCompositeWidth(parkedMeasuredWidth);
    }

    public void ApplyPlayPlayCompositeWidth(double parkedMeasuredWidth)
    {
        if (parkedMeasuredWidth < 1)
        {
            return;
        }

        DesiredWidgetWidth = ComputePlayPlayCompositeWidth(parkedMeasuredWidth);
    }

    /// <summary>
    /// Drives parked-rail slide. Stays true until UI finishes shrink animation, then clears chips.
    /// </summary>
    public bool ShowParkedRail
    {
        get => _showParkedRail;
        private set
        {
            if (SetField(ref _showParkedRail, value))
            {
                NotifySourceSlotChanged();
            }
        }
    }

    private void NotifySourceSlotChanged()
    {
        OnPropertyChanged(nameof(IsPlayPlay));
        OnPropertyChanged(nameof(ShowPairAppIcon));
        OnPropertyChanged(nameof(AppIconVisibility));
        OnPropertyChanged(nameof(SourceLabelVisibility));
    }

    public void CompleteParkedDismiss()
    {
        if (!_parkedDismissPending && SideSessions.Count == 0)
        {
            return;
        }

        _parkedDismissPending = false;
        SideSessions.Clear();
        UpdateParkedWatchdog();
    }

    public string Title
    {
        get => _title;
        private set => SetField(ref _title, value);
    }

    public string Artist
    {
        get => _artist;
        private set => SetField(ref _artist, value);
    }

    public string AppId
    {
        get => _appId;
        private set
        {
            if (SetField(ref _appId, value))
            {
                OnPropertyChanged(nameof(SourceName));
            }
        }
    }

    public string SourceName => MediaSourceFormatter.Format(AppId);

    public string TimeText
    {
        get => _timeText;
        private set => SetField(ref _timeText, value);
    }

    public double Progress
    {
        get => _progress;
        private set => SetField(ref _progress, value);
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (SetField(ref _isPlaying, value))
            {
                OnPropertyChanged(nameof(PlayPauseLabel));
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
        get => _hasSession;
        private set => SetField(ref _hasSession, value);
    }

    /// <summary>Solo music + synced lyrics panel; side chips are suppressed.</summary>
    public bool IsLyricsMode
    {
        get => _lyricsMode;
        private set
        {
            if (!SetField(ref _lyricsMode, value))
            {
                return;
            }

            OnPropertyChanged(nameof(LyricsPanelVisibility));
            SaveLyricsModePreference(value);
        }
    }

    public Visibility LyricsPanelVisibility =>
        IsLyricsMode ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Width of the text block (grows with the longest visible line).</summary>
    public double LyricsHostWidth
    {
        get => _lyricsHostWidth;
        private set
        {
            if (SetField(ref _lyricsHostWidth, value))
            {
                OnPropertyChanged(nameof(LyricsRailWidth));
                if (_lyricsMode)
                {
                    DesiredWidgetWidth = SoloWidgetWidth + LyricsRailWidth;
                }
            }
        }
    }

    /// <summary>Lyrics host + divider chrome — left rail like a pause+play chip.</summary>
    public double LyricsRailWidth => LyricsHostWidth + PausePlayDividerChrome;

    public string LyricsPrevLine
    {
        get => _lyricsPrev;
        private set
        {
            if (SetField(ref _lyricsPrev, value))
            {
                RefreshLyricsHostWidth();
            }
        }
    }

    public string LyricsCurrentLine
    {
        get => _lyricsCurrent;
        private set
        {
            if (SetField(ref _lyricsCurrent, value))
            {
                OnPropertyChanged(nameof(LyricsDisplayCurrent));
                RefreshLyricsHostWidth();
            }
        }
    }

    public string LyricsNextLine
    {
        get => _lyricsNext;
        private set
        {
            if (SetField(ref _lyricsNext, value))
            {
                RefreshLyricsHostWidth();
            }
        }
    }

    /// <summary>Shown as current line while loading / missing / instrumental.</summary>
    public string LyricsStatus
    {
        get => _lyricsStatus;
        private set
        {
            if (SetField(ref _lyricsStatus, value))
            {
                OnPropertyChanged(nameof(LyricsDisplayCurrent));
                RefreshLyricsHostWidth();
            }
        }
    }

    /// <summary>Current lyric, or status placeholder when empty.</summary>
    public string LyricsDisplayCurrent =>
        string.IsNullOrEmpty(LyricsCurrentLine) ? LyricsStatus : LyricsCurrentLine;

    public void SetLyricsMode(bool enabled)
    {
        if (IsLyricsMode == enabled)
        {
            return;
        }

        IsLyricsMode = enabled;
        if (enabled)
        {
            CancelDemoteDelay();
            _demoteCommitPending = false;
            RequestParkedDismiss();
            RefreshLyricsHostWidth();
            DesiredWidgetWidth = SoloWidgetWidth + LyricsRailWidth;
            _lyricsTrackKey = null;
            _ = RefreshAsync(full: true);
        }
        else
        {
            CancelLyricsFetch();
            _lyricsLines = Array.Empty<LyricLine>();
            _lyricsIndex = -1;
            LyricsPrevLine = string.Empty;
            LyricsCurrentLine = string.Empty;
            LyricsNextLine = string.Empty;
            LyricsStatus = string.Empty;
            DesiredWidgetWidth = SoloWidgetWidth;
            _ = RefreshAsync(full: true);
        }
    }

    private void RefreshLyricsHostWidth()
    {
        if (!_lyricsMode)
        {
            return;
        }

        var prev = TextMeasure.Width(LyricsPrevLine, fontSize: 8, FontWeights.Normal);
        var cur = TextMeasure.Width(LyricsDisplayCurrent, fontSize: 11, FontWeights.SemiBold);
        var next = TextMeasure.Width(LyricsNextLine, fontSize: 8, FontWeights.Normal);
        LyricsHostWidth = Math.Clamp(
            Math.Ceiling(Math.Max(prev, Math.Max(cur, next))) + 6,
            LyricsHostMinWidth,
            LyricsHostMaxWidth);
    }

    public bool CanSkipNext
    {
        get => _canSkipNext;
        private set
        {
            if (SetField(ref _canSkipNext, value))
            {
                OnPropertyChanged(nameof(CanGoNext));
                // Both icons share one family — refresh the pair together.
                OnPropertyChanged(nameof(NextIconKind));
                OnPropertyChanged(nameof(PreviousIconKind));
            }
        }
    }

    public bool CanSkipPrevious
    {
        get => _canSkipPrevious;
        private set
        {
            if (SetField(ref _canSkipPrevious, value))
            {
                OnPropertyChanged(nameof(CanGoPrevious));
                OnPropertyChanged(nameof(NextIconKind));
                OnPropertyChanged(nameof(PreviousIconKind));
            }
        }
    }

    public bool CanSeek
    {
        get => _canSeek;
        private set
        {
            if (SetField(ref _canSeek, value))
            {
                OnPropertyChanged(nameof(CanGoNext));
                OnPropertyChanged(nameof(CanGoPrevious));
                OnPropertyChanged(nameof(NextIconKind));
                OnPropertyChanged(nameof(PreviousIconKind));
            }
        }
    }

    public bool CanGoNext => CanSkipNext || CanSeek;

    public bool CanGoPrevious => CanSkipPrevious || CanSeek;

    public TransportIconKind NextIconKind =>
        CanSkipNext || CanSkipPrevious
            ? TransportIconKind.SkipNext
            : TransportIconKind.SeekForward;

    public TransportIconKind PreviousIconKind =>
        CanSkipPrevious || CanSkipNext
            ? TransportIconKind.SkipPrevious
            : TransportIconKind.SeekBack;

    public bool CanTogglePlayback
    {
        get => _canTogglePlayback;
        private set => SetField(ref _canTogglePlayback, value);
    }

    public BitmapImage? Artwork
    {
        get => _artwork;
        private set => SetField(ref _artwork, value);
    }

    public BitmapImage? AppIcon
    {
        get => _appIcon;
        private set
        {
            if (SetField(ref _appIcon, value))
            {
                NotifySourceSlotChanged();
            }
        }
    }

    public float Volume
    {
        get => _volumeLevel;
        set
        {
            var clamped = Math.Clamp(value, 0f, 1f);
            if (Math.Abs(_volumeLevel - clamped) < 0.0005f)
            {
                return;
            }

            if (!_suppressVolumeWrite && CanControlVolume && !string.IsNullOrWhiteSpace(AppId))
            {
                if (_volume.TrySetVolume(AppId, clamped))
                {
                    _volumeWriteTicks = Environment.TickCount64;
                }
            }

            _volumeLevel = clamped;
            if (_volumeLevel > 0.001f)
            {
                IsMuted = false;
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(VolumePercent));
            OnPropertyChanged(nameof(VolumeGlyph));
            OnPropertyChanged(nameof(MuteGlyph));
            OnPropertyChanged(nameof(IsEffectivelyMuted));

            if (!_suppressVolumeWrite && IsVolumeEditorOpen)
            {
                BounceVolumeHideTimer();
            }
        }
    }

    public int VolumePercent => (int)Math.Round(Volume * 100);

    public bool IsMuted
    {
        get => _isMuted;
        private set
        {
            if (SetField(ref _isMuted, value))
            {
                OnPropertyChanged(nameof(VolumeGlyph));
                OnPropertyChanged(nameof(MuteGlyph));
                OnPropertyChanged(nameof(IsEffectivelyMuted));
            }
        }
    }

    public bool CanControlVolume
    {
        get => _canControlVolume;
        private set
        {
            if (SetField(ref _canControlVolume, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsVolumeEditorOpen
    {
        get => _isVolumeEditorOpen;
        set
        {
            if (!SetField(ref _isVolumeEditorOpen, value))
            {
                return;
            }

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

    public double PeakLevel
    {
        get => _peakLevel;
        private set
        {
            if (SetField(ref _peakLevel, value))
            {
                OnPropertyChanged(nameof(PeakCoverHeight));
            }
        }
    }

    public double PeakCoverHeight => Math.Clamp((1.0 - PeakLevel) * MeterHeight, 0, MeterHeight);

    // Segoe MDL2 — same metrics as mute/transport so the glyph centers with Path icons.
    public string VolumeGlyph =>
        !CanControlVolume ? "\uE767" :
        IsMuted || Volume <= 0.001f ? "\uE74F" :
        Volume < 0.35f ? "\uE993" : "\uE994";

    public bool IsEffectivelyMuted => IsMuted || Volume <= 0.001f;

    // Segoe MDL2: Mute / Volume — monochrome so muted can turn red.
    public string MuteGlyph => IsEffectivelyMuted ? "\uE74F" : "\uE767";

    public void ToggleMute()
    {
        if (!CanControlVolume || string.IsNullOrWhiteSpace(AppId))
        {
            return;
        }

        if (_volume.TryToggleMute(AppId))
        {
            _volumeWriteTicks = Environment.TickCount64;
            RefreshVolume();
            if (IsVolumeEditorOpen)
            {
                BounceVolumeHideTimer();
            }
        }
    }

    public async Task InitializeAsync()
    {
        await _media.StartAsync();
        await RefreshAsync(full: true);
        _uiTicker.Start();
        _volumeTicker.Start();
    }

    public void RefreshVolume()
    {
        if (_disposed || string.IsNullOrWhiteSpace(AppId))
        {
            CanControlVolume = false;
            PeakLevel = 0;
            return;
        }

        var state = _volume.GetState(AppId);
        CanControlVolume = state.Found;
        if (!state.Found)
        {
            PeakLevel = 0;
            if (IsVolumeEditorOpen)
            {
                IsVolumeEditorOpen = false;
            }

            return;
        }

        // Always mirror Core Audio except right after our own write (avoid fighting the thumb).
        var recentlyWrote = Environment.TickCount64 - _volumeWriteTicks < VolumeWriteGraceMs;
        if (!recentlyWrote && Math.Abs(state.Volume - _volumeLevel) > 0.004f)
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
        // Peak scaled by session volume so the meter tracks the real mixer level.
        PeakLevel = state.IsMuted
            ? 0
            : Math.Clamp(state.Peak * (0.2f + 0.8f * state.Volume), 0f, 1f);

        foreach (var side in SideSessions)
        {
            side.RefreshVolume();
        }
    }

    private void CloseSideVolumeEditors()
    {
        foreach (var side in SideSessions)
        {
            side.CloseVolumeEditor();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _uiTicker.Stop();
        _volumeTicker.Stop();
        _volumeHideTimer.Stop();
        _parkedWatchdog.Stop();
        CancelDemoteDelay();
        CancelLyricsFetch();
        _media.Changed -= OnMediaChanged;
        _media.TimelineChanged -= OnTimelineChanged;
        _media.Dispose();
        _volume.Dispose();
        _lyrics.Dispose();
        _refreshLock.Dispose();
    }

    private void BounceVolumeHideTimer()
    {
        _volumeHideTimer.Stop();
        _volumeHideTimer.Start();
    }

    private void OnMediaChanged(object? sender, EventArgs e)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        _ = dispatcher.InvokeAsync(async () => await RefreshAsync(full: true));
    }

    private void OnTimelineChanged(object? sender, EventArgs e)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        _ = dispatcher.InvokeAsync(async () => await RefreshAsync(full: false));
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
        else if (!await _refreshLock.WaitAsync(0))
        {
            // Coalesce: another capture is in flight — ask it to run a full pass after
            // (track-skip needs the post-skip MediaProperties, not a dropped tick).
            if (full || _pendingTrackSkipDir is not null)
            {
                _refreshNeedsFull = true;
            }

            return;
        }

        try
        {
            do
            {
                var useFull = full || _refreshNeedsFull;
                _refreshNeedsFull = false;
                var snapshots = useFull
                    ? await _media.CaptureAllFullAsync()
                    : _media.CaptureAll();
                // Capture may resume on a thread-pool thread after await — ApplyAll (and the
                // track-skip cube) must run on the WPF dispatcher or the animation is a no-op.
                await ApplyAllOnUiAsync(snapshots, keepArtwork: !useFull);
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
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            ApplyAll(snapshots, keepArtwork);
            return Task.CompletedTask;
        }

        return dispatcher.InvokeAsync(() => ApplyAll(snapshots, keepArtwork)).Task;
    }

    private void ApplyAll(IReadOnlyList<MediaSessionSnapshot> snapshots, bool keepArtwork)
    {
        if (snapshots.Count == 0)
        {
            // Win+D / minimize-all can briefly empty SMTC — do not nuke UI.
            if (ShouldHoldEmptySessions())
            {
                return;
            }

            ClearAllSessions();
            return;
        }

        foreach (var snap in snapshots)
        {
            if (snap.Artwork is not null)
            {
                _artworkCache[snap.SessionKey] = snap.Artwork;
            }

            if (!string.IsNullOrWhiteSpace(snap.Title) || !string.IsNullOrWhiteSpace(snap.Artist))
            {
                _metaCache[snap.SessionKey] = (snap.Title, snap.Artist);
            }
        }

        // Stopped/Closed SMTC leftovers (tab closed) are not parkable — treat as gone.
        var enriched = snapshots
            .Select(Enrich)
            .Where(s => s.HasSession && s.IsParkable)
            .ToList();

        if (enriched.Count == 0)
        {
            if (ShouldHoldEmptySessions())
            {
                return;
            }

            ClearAllSessions();
            return;
        }

        _emptySessionsGraceUntil = null;

        // Pair modes trust SMTC only — peak must not delay demote or re-promote after pause.
        // Peak from solo can still discover a second audible source → play+play.
        var smtcPlaying = enriched.Where(s => s.IsPlaying).ToList();
        var playing = smtcPlaying.Count >= 2 || IsPlayPlay || ShowParkedRail
            ? smtcPlaying
            : enriched.Where(IsEffectivelyPlaying).ToList();

        // Hide wipe owns UI — refresh only the pending pause+play target, keep old bindings.
        if (_demoteCommitPending)
        {
            if (playing.Count >= 2)
            {
                // Unpaused during wipe — drop pending demote; fall through to play+play.
                CancelDemoteDelay();
                _demoteCommitPending = false;
                _pendingDemotePrimary = null;
                _pendingDemoteParked = null;
            }
            else
            {
                var pendingPrimary = PickPrimary(enriched, playing, _media.FocusedKey);
                if (pendingPrimary is null)
                {
                    return;
                }

                _pendingDemotePrimary = pendingPrimary;
                _pendingDemoteParked = BuildSideList(enriched, pendingPrimary.SessionKey, expanded: null);
                _pendingDemoteKeepArtwork = keepArtwork;
                return;
            }
        }

        var focusedKey = _media.FocusedKey;
        var primary = PickPrimary(enriched, playing, focusedKey);
        if (primary is null)
        {
            CancelDemoteDelay();
            if (ShouldHoldEmptySessions())
            {
                return;
            }

            ClearAllSessions();
            return;
        }

        // Lyrics mode: ignore side chips — solo primary + lyrics panel width.
        if (_lyricsMode)
        {
            CancelDemoteDelay();
            _demoteCommitPending = false;
            _forcePrimaryKey = null;
            _forceParkedSideKey = null;
            RaiseSwapIfNeeded(primary.SessionKey);
            // Keep full solo primary (art + title) — lyrics only add a left chip rail.
            DesiredWidgetWidth = SoloWidgetWidth + LyricsRailWidth;
            RequestParkedDismiss();
            _primarySessionKey = primary.SessionKey;
            _media.Focus(primary.SessionKey);
            ApplyPrimary(primary, keepArtwork);
            QueueLyricsFetchIfNeeded();
            return;
        }

        if (playing.Count >= 2)
        {
            // Unpaused (or still dual play) — never demote.
            CancelDemoteDelay();

            // Keep the chip that started playing on the side so pause+play → play+play morphs in place.
            var forceSticky = !string.IsNullOrEmpty(_forcePrimaryKey) ||
                             !string.IsNullOrEmpty(_forceParkedSideKey);
            var parkedSideKey = ShowParkedRail ? PickParkedSideKey(playing) : null;
            var plan = PairLayoutPlanner.Plan(
                playing,
                _primarySessionKey,
                parkedSideKey,
                forceStickyPrimary: forceSticky);
            _forcePrimaryKey = null;
            RaiseSwapIfNeeded(plan.Primary.SessionKey);
            primary = ApplyPairPlan(plan, enriched);
        }
        else
        {
            var demotingPlayPlay = IsPlayPlay || _demoteDelayArmed;
            var parked = BuildSideList(enriched, primary.SessionKey, expanded: null);

            if (parked.Count > 0)
            {
                if (demotingPlayPlay)
                {
                    // Hold play+play chrome for 1s; unpause cancels. Then fire demote animation.
                    HoldPlayPlayDuringDemoteDelay(enriched, primary, parked, keepArtwork);
                    return;
                }

                RaiseSwapIfNeeded(primary.SessionKey);

                _parkedDismissPending = false;
                SyncCollection(SideSessions, parked, freezeTransportIcons: true, expandedKey: null);
                ShowParkedRail = true;
                UpdateParkedWatchdog();
                // Widget width: MainWindow ApplyParkedCompositeWidth after chip measure (not Solo clamp).
            }
            else
            {
                CancelDemoteDelay();
                if (!demotingPlayPlay)
                {
                    RaiseSwapIfNeeded(primary.SessionKey);
                }

                DesiredWidgetWidth = SoloWidgetWidth;
                RequestParkedDismiss();
            }
        }

        _primarySessionKey = primary.SessionKey;
        _media.Focus(primary.SessionKey);
        ApplyPrimary(primary, keepArtwork);
    }

    /// <summary>
    /// Keep expanded play chip visible while waiting; start/reset 1s timer once.
    /// </summary>
    private void HoldPlayPlayDuringDemoteDelay(
        List<MediaSessionSnapshot> enriched,
        MediaSessionSnapshot primary,
        List<MediaSessionSnapshot> parked,
        bool keepArtwork)
    {
        if (!_demoteDelayArmed)
        {
            _demoteDelayArmed = true;
            _demoteDelayFromPrimary = _displayedPrimaryKey;
            _demoteDelayFromExpanded = SideSessions.FirstOrDefault(s => s.ShowExpandedMeta)?.SessionKey;
            _demoteDelayTimer.Stop();
            _demoteDelayTimer.Start();
        }

        // Target after animation (may differ from on-screen primary during the wait).
        _pendingDemotePrimary = primary;
        _pendingDemoteParked = parked;
        _pendingDemoteKeepArtwork = keepArtwork;

        // Visual hold: keep the same primary + expanded chip until the timer fires.
        var holdPrimaryKey = _demoteDelayFromPrimary ?? _displayedPrimaryKey;
        var holdPrimary = (!string.IsNullOrEmpty(holdPrimaryKey)
                              ? enriched.FirstOrDefault(s => s.SessionKey == holdPrimaryKey)
                              : null)
                          ?? primary;
        var holdExpandedKey = _demoteDelayFromExpanded
                              ?? SideSessions.FirstOrDefault(s => s.ShowExpandedMeta)?.SessionKey;
        var holdExpanded = holdExpandedKey is null
            ? null
            : enriched.FirstOrDefault(s => s.SessionKey == holdExpandedKey);

        _parkedDismissPending = false;
        SyncCollection(
            SideSessions,
            BuildSideList(enriched, holdPrimary.SessionKey, holdExpanded),
            freezeTransportIcons: true,
            expandedKey: holdExpanded?.SessionKey);
        ShowParkedRail = true;
        UpdateParkedWatchdog();
        _primarySessionKey = holdPrimary.SessionKey;
        _media.Focus(holdPrimary.SessionKey);
        ApplyPrimary(holdPrimary, keepArtwork);
    }

    private void OnDemoteDelayElapsed()
    {
        _demoteDelayTimer.Stop();
        if (_disposed || !_demoteDelayArmed)
        {
            return;
        }

        _demoteDelayArmed = false;
        if (_pendingDemotePrimary is null || _pendingDemoteParked is null)
        {
            CancelDemoteDelay();
            return;
        }

        _demoteCommitPending = true;
        PlayPlayDemoting?.Invoke(
            this,
            new PlayPlayDemoteEventArgs(
                _demoteDelayFromPrimary ?? _displayedPrimaryKey,
                _pendingDemotePrimary.SessionKey,
                _demoteDelayFromExpanded));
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

    /// <summary>
    /// Apply deferred pause+play bindings after the hide wipe (old play+play still on screen until then).
    /// </summary>
    public void CommitDemoteLayout()
    {
        if (!_demoteCommitPending ||
            _pendingDemotePrimary is null ||
            _pendingDemoteParked is null)
        {
            _demoteCommitPending = false;
            _pendingDemotePrimary = null;
            _pendingDemoteParked = null;
            return;
        }

        var primary = _pendingDemotePrimary;
        var parked = _pendingDemoteParked;
        var keepArtwork = _pendingDemoteKeepArtwork;
        _demoteCommitPending = false;
        _pendingDemotePrimary = null;
        _pendingDemoteParked = null;

        _parkedDismissPending = false;
        SyncCollection(SideSessions, parked, freezeTransportIcons: true, expandedKey: null);
        ShowParkedRail = true;
        UpdateParkedWatchdog();
        _primarySessionKey = primary.SessionKey;
        _media.Focus(primary.SessionKey);
        ApplyPrimary(primary, keepArtwork);
    }

    private bool ShouldHoldEmptySessions()
    {
        if (!HasSession && SideSessions.Count == 0)
        {
            return false;
        }

        _emptySessionsGraceUntil ??= DateTimeOffset.UtcNow.AddMilliseconds(EmptySessionsGraceMs);
        return DateTimeOffset.UtcNow < _emptySessionsGraceUntil.Value;
    }

    /// <summary>Extra sources as small chips (left), the expanded play chip last (next to primary).</summary>
    private List<MediaSessionSnapshot> BuildSideList(
        List<MediaSessionSnapshot> enriched,
        string primaryKey,
        MediaSessionSnapshot? expanded)
    {
        var slots = MaxSideChips - (expanded is null ? 0 : 1);
        var list = enriched
            .Where(s => s.SessionKey != primaryKey &&
                        s.SessionKey != expanded?.SessionKey &&
                        s.IsParkable &&
                        (s.IsPlaying || _volume.IsAppRunning(s.AppId)))
            .OrderByDescending(s => s.Artwork is not null)
            .Take(slots)
            .ToList();
        if (expanded is not null)
        {
            list.Add(expanded);
        }

        return list;
    }

    private string? PickParkedSideKey(List<MediaSessionSnapshot> playing)
    {
        if (!string.IsNullOrEmpty(_forceParkedSideKey))
        {
            var forced = _forceParkedSideKey;
            _forceParkedSideKey = null;
            if (playing.Any(s => s.SessionKey == forced))
            {
                return forced;
            }
        }

        var expanded = SideSessions.FirstOrDefault(s => s.ShowExpandedMeta);
        if (expanded is not null)
        {
            return expanded.SessionKey;
        }

        return SideSessions.FirstOrDefault(s => playing.Any(p => p.SessionKey == s.SessionKey))?.SessionKey;
    }

    /// <summary>
    /// Swap primary with the divider-adjacent side chip. Only same playback state
    /// (play↔play or pause↔pause) — never play with pause.
    /// </summary>
    public void SwapPrimaryAndSide()
    {
        if (!ShowParkedRail || SideSessions.Count == 0 || string.IsNullOrWhiteSpace(_primarySessionKey))
        {
            return;
        }

        var side = SideSessions.LastOrDefault(s => s.ShowExpandedMeta) ?? SideSessions[^1];
        if (string.Equals(side.SessionKey, _primarySessionKey, StringComparison.Ordinal))
        {
            return;
        }

        // play↔play or pause↔pause only.
        if (side.IsPlaying != IsPlaying)
        {
            return;
        }

        CloseSideVolumeEditors();
        if (IsVolumeEditorOpen)
        {
            IsVolumeEditorOpen = false;
        }

        _forceParkedSideKey = _primarySessionKey;
        _forcePrimaryKey = side.SessionKey;
        _media.Focus(side.SessionKey);
        _primarySessionKey = side.SessionKey;
        _ = RefreshAsync(full: true);
    }

    private void RaiseSwapIfNeeded(string nextPrimaryKey)
    {
        if (!HasSession ||
            string.IsNullOrEmpty(_displayedPrimaryKey) ||
            string.Equals(nextPrimaryKey, _displayedPrimaryKey, StringComparison.Ordinal) ||
            SideSessions.All(s => s.SessionKey != nextPrimaryKey))
        {
            return;
        }

        PrimarySwapping?.Invoke(this, new PrimarySwapEventArgs(_displayedPrimaryKey, nextPrimaryKey));
    }

    private MediaSessionSnapshot ApplyPairPlan(PairPlan plan, List<MediaSessionSnapshot> enriched)
    {
        switch (plan.Kind)
        {
            case PairKind.PlayPlay:
                // SingleHost + expanded side chip; shell width from MainWindow measure.
                _parkedDismissPending = false;
                var expanded = plan.SideSessions.Count > 0 ? plan.SideSessions[0] : null;
                SyncCollection(
                    SideSessions,
                    BuildSideList(enriched, plan.Primary.SessionKey, expanded),
                    freezeTransportIcons: true,
                    expandedKey: expanded?.SessionKey);
                ShowParkedRail = true;
                UpdateParkedWatchdog();
                return plan.Primary;

            default:
                DesiredWidgetWidth = SoloWidgetWidth;
                RequestParkedDismiss();
                return plan.Primary;
        }
    }

    /// <summary>
    /// Prefer a playing session; if nothing plays, keep the previous primary so
    /// paused video/music do not swap places when the other also pauses.
    /// Returns null when nothing alive remains (tab/app closed).
    /// </summary>
    private MediaSessionSnapshot? PickPrimary(
        List<MediaSessionSnapshot> enriched,
        List<MediaSessionSnapshot> playing,
        string? focusedKey)
    {
        if (!string.IsNullOrEmpty(_forcePrimaryKey))
        {
            var forcedKey = _forcePrimaryKey;
            // Cleared after Plan in play+play; clear here for pause+play path.
            var forced = enriched.FirstOrDefault(s =>
                s.SessionKey == forcedKey && s.IsParkable && _volume.IsAppRunning(s.AppId));
            if (forced is not null)
            {
                if (playing.Count < 2)
                {
                    _forcePrimaryKey = null;
                }

                return forced;
            }

            _forcePrimaryKey = null;
        }

        if (playing.Count > 0)
        {
            // Explicit focus (e.g. resume from parked chip) wins among playing.
            return playing.FirstOrDefault(s => s.SessionKey == focusedKey)
                   ?? playing.FirstOrDefault(s => s.SessionKey == _primarySessionKey)
                   ?? playing[0];
        }

        if (!string.IsNullOrEmpty(_primarySessionKey))
        {
            var sticky = enriched.FirstOrDefault(s =>
                s.SessionKey == _primarySessionKey &&
                _volume.IsAppRunning(s.AppId));
            if (sticky is not null)
            {
                return sticky;
            }
        }

        // Only parkable + running apps — never keep a dead Stopped SMTC zombie as primary.
        return enriched.FirstOrDefault(s =>
                   s.SessionKey == focusedKey && _volume.IsAppRunning(s.AppId))
               ?? enriched.FirstOrDefault(s => _volume.IsAppRunning(s.AppId));
    }

    /// <summary>
    /// SMTC Playing, or parkable session still producing audible peak (SMTC pause blip / dual play).
    /// </summary>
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

        var state = _volume.GetState(snap.AppId);
        return state.Found &&
               !state.IsMuted &&
               state.Volume > 0.001f &&
               state.Peak > 0.02f;
    }

    private MediaSessionSnapshot Enrich(MediaSessionSnapshot snap)
    {
        _artworkCache.TryGetValue(snap.SessionKey, out var art);
            _metaCache.TryGetValue(snap.SessionKey, out var meta);

        var title = !string.IsNullOrWhiteSpace(snap.Title)
            ? snap.Title
            : meta.Title ?? string.Empty;
        var artist = !string.IsNullOrWhiteSpace(snap.Artist)
            ? snap.Artist
            : meta.Artist ?? string.Empty;

        // Sticky kind: known apps win; once video, stay video unless known music.
        bool isVideo;
        if (MediaKindHelper.IsKnownMusicAppId(snap.AppId))
        {
            isVideo = false;
        }
        else if (MediaKindHelper.IsKnownVideoAppId(snap.AppId) || snap.IsVideo)
        {
            isVideo = true;
        }
        else if (_kindCache.TryGetValue(snap.SessionKey, out var cached))
        {
            isVideo = cached;
        }
        else
        {
            isVideo = false;
        }

        _kindCache[snap.SessionKey] = isVideo;

        return new MediaSessionSnapshot
        {
            HasSession = snap.HasSession,
            SessionKey = snap.SessionKey,
            Title = title ?? string.Empty,
            Artist = artist ?? string.Empty,
            AppId = snap.AppId,
            IsPlaying = snap.IsPlaying,
            IsParkable = snap.IsParkable,
            CanPlay = snap.CanPlay,
            CanPause = snap.CanPause,
            CanSkipNext = snap.CanSkipNext,
            CanSkipPrevious = snap.CanSkipPrevious,
            CanSeek = snap.CanSeek,
            IsVideo = isVideo,
            Position = snap.Position,
            Duration = snap.Duration,
            Artwork = snap.Artwork ?? art
        };
    }

    private void SyncCollection(
        ObservableCollection<SideSessionViewModel> target,
        List<MediaSessionSnapshot> source,
        bool freezeTransportIcons,
        string? expandedKey = null)
    {
        // Primary↔side swap: retarget the expanded chip VM in place so its container
        // (and ChipExpandedPlay) survives — same as primary PlayPauseTransportButton.
        if (!string.IsNullOrEmpty(expandedKey) &&
            target.All(t => t.SessionKey != expandedKey) &&
            source.Any(s => s.SessionKey == expandedKey))
        {
            var oldExpanded = target.FirstOrDefault(s => s.ShowExpandedMeta);
            if (oldExpanded is not null &&
                !string.Equals(oldExpanded.SessionKey, expandedKey, StringComparison.Ordinal))
            {
                oldExpanded.RetargetSessionKey(expandedKey);
            }
        }

        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (source.All(s => s.SessionKey != target[i].SessionKey))
            {
                _sideTrackKeys.Remove(target[i].SessionKey);
                target.RemoveAt(i);
            }
        }

        for (var index = 0; index < source.Count; index++)
        {
            var snap = source[index];
            var existing = target.FirstOrDefault(s => s.SessionKey == snap.SessionKey);
            if (existing is null)
            {
                existing = new SideSessionViewModel(
                    snap.SessionKey,
                    _volume,
                    onVolumeEditorOpened: () =>
                    {
                        if (IsVolumeEditorOpen)
                        {
                            IsVolumeEditorOpen = false;
                        }
                    },
                    onChipLayoutChanged: () => ParkedLayoutChanged?.Invoke(this, EventArgs.Empty),
                    ToggleSideSessionAsync,
                    PreviousSideSessionAsync,
                    NextSideSessionAsync);
                target.Add(existing);
            }

            // Retarget unlocks transport; locked chips no-op inside SetTransportMode.
            // freezeTransportIcons still locks after the first successful apply.
            existing.SetTransportMode(
                snap.CanSkipPrevious,
                snap.CanSkipNext,
                snap.CanSeek,
                lockMode: freezeTransportIcons);

            var expandedMeta = string.Equals(snap.SessionKey, expandedKey, StringComparison.Ordinal);
            existing.AppId = snap.AppId;

            // Side track-skip cube: raise while old Title/Artwork still bound.
            TryRaiseSideTrackSkip(existing, snap);

            existing.Artwork = snap.Artwork ?? existing.Artwork;
            existing.Title = string.IsNullOrWhiteSpace(snap.Title) ? existing.Title : snap.Title;
            if (string.IsNullOrWhiteSpace(existing.Title))
            {
                existing.Title = "Без названия";
            }

            if (!string.IsNullOrWhiteSpace(snap.Artist) || !expandedMeta)
            {
                existing.Artist = snap.Artist?.Trim() ?? string.Empty;
            }

            existing.SourceName = MediaSourceFormatter.Format(snap.AppId);
            existing.IsPlaying = snap.IsPlaying;
            existing.IsVideo = snap.IsVideo;
            existing.CanToggle = snap.IsPlaying ? snap.CanPause : snap.CanPlay;
            existing.ShowExpandedMeta = expandedMeta;

            existing.ApplyTimeline(snap.Position, snap.Duration);
            existing.RefreshVolume();
            if (_iconCache.TryGetValue(snap.AppId, out var cachedIcon))
            {
                existing.AppIcon = cachedIcon;
            }
            else if (existing.AppIcon is null && !string.IsNullOrWhiteSpace(snap.AppId))
            {
                _ = LoadSideAppIconAsync(existing, snap.AppId);
            }

            _sideTrackKeys[snap.SessionKey] = BuildTrackKey(existing.Title, existing.Artist);
        }

        NotifySourceSlotChanged();

        // Keep visual order matching source.
        for (var i = 0; i < source.Count; i++)
        {
            var key = source[i].SessionKey;
            var currentIndex = -1;
            for (var j = 0; j < target.Count; j++)
            {
                if (target[j].SessionKey == key)
                {
                    currentIndex = j;
                    break;
                }
            }

            if (currentIndex >= 0 && currentIndex != i && i < target.Count)
            {
                target.Move(currentIndex, i);
            }
        }

        for (var i = 0; i < target.Count; i++)
        {
            target[i].ShowDivider = i < target.Count - 1;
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
        var snap = _media.Capture(sessionKey);
        if (snap.CanSkipPrevious)
        {
            ArmTrackSkip(direction: -1, sessionKey);
        }
        else if (snap.CanSeek)
        {
            await _media.PreviousOrSeekBackAsync(sessionKey);
            await RefreshAsync(full: false);
            return;
        }

        await _media.PreviousOrSeekBackAsync(sessionKey);
        await PollTrackSkipAsync();
    }

    private async Task NextSideSessionAsync(string sessionKey)
    {
        _media.Focus(sessionKey);
        var snap = _media.Capture(sessionKey);
        if (snap.CanSkipNext)
        {
            ArmTrackSkip(direction: 1, sessionKey);
        }
        else if (snap.CanSeek)
        {
            await _media.NextOrSeekForwardAsync(sessionKey);
            await RefreshAsync(full: false);
            return;
        }

        await _media.NextOrSeekForwardAsync(sessionKey);
        await PollTrackSkipAsync();
    }

    private void RequestParkedDismiss()
    {
        if (ShowParkedRail || SideSessions.Count > 0)
        {
            _parkedDismissPending = true;
            ShowParkedRail = false;
            // Keep SideSessions until CompleteParkedDismiss after slide-out.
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

        // Process quit → slide rail away (chips stay visible during animation).
        var deadCount = SideSessions.Count(s => !_volume.IsAppRunning(s.AppId));
        if (deadCount == SideSessions.Count)
        {
            RequestParkedDismiss();
            return;
        }

        if (deadCount > 0)
        {
            _ = RefreshAsync(full: false);
            return;
        }

        if (_media.PollSessions())
        {
            _ = RefreshAsync(full: false);
        }
    }

    /// <summary>
    /// No source left: UI collapses and hides the widget. Last title/art stay on screen
    /// during the collapse and are replaced on the next session (<see cref="_staleVisuals"/>).
    /// </summary>
    private void ClearAllSessions()
    {
        if (!HasSession && SideSessions.Count == 0)
        {
            return;
        }

        DesiredWidgetWidth = _lyricsMode ? SoloWidgetWidth + LyricsRailWidth : SoloWidgetWidth;
        RequestParkedDismiss();
        CancelLyricsFetch();
        _lyricsLines = Array.Empty<LyricLine>();
        _lyricsTrackKey = null;
        LyricsPrevLine = string.Empty;
        LyricsCurrentLine = string.Empty;
        LyricsNextLine = string.Empty;
        LyricsStatus = string.Empty;
        _kindCache.Clear();
        CancelDemoteDelay();
        _demoteCommitPending = false;
        _pendingDemotePrimary = null;
        _pendingDemoteParked = null;
        _emptySessionsGraceUntil = null;
        _primarySessionKey = string.Empty;
        _displayedPrimaryKey = string.Empty;
        _displayedTrackKey = string.Empty;
        _pendingTrackSkipDir = null;
        _pendingTrackSkipSessionKey = null;
        _pendingTrackSkipUntil = null;
        _sideTrackKeys.Clear();
        _staleVisuals = true;
        SetTimelineAnchor(_anchorPosition, playing: false);
        IsPlaying = false;
        CanSkipNext = false;
        CanSkipPrevious = false;
        CanSeek = false;
        CanTogglePlayback = false;
        IsVolumeEditorOpen = false;
        PeakLevel = 0;
        HasSession = false;
    }

    private async Task LoadAppIconAsync(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
        {
            AppIcon = null;
            return;
        }

        if (_iconCache.TryGetValue(appId, out var cached))
        {
            AppIcon = cached;
            return;
        }

        _iconLoadAppId = appId;
        var icon = await AppIconLoader.TryLoadAsync(appId);
        if (_disposed || !string.Equals(_iconLoadAppId, appId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _iconCache[appId] = icon;
        AppIcon = icon;

        foreach (var side in SideSessions)
        {
            if (string.Equals(side.AppId, appId, StringComparison.OrdinalIgnoreCase))
            {
                side.AppIcon = icon;
            }
        }
    }

    private async Task LoadSideAppIconAsync(SideSessionViewModel side, string appId)
    {
        if (_iconCache.TryGetValue(appId, out var cached))
        {
            side.AppIcon = cached;
            return;
        }

        var icon = await AppIconLoader.TryLoadAsync(appId);
        if (_disposed)
        {
            return;
        }

        _iconCache[appId] = icon;
        if (string.Equals(side.AppId, appId, StringComparison.OrdinalIgnoreCase))
        {
            side.AppIcon = icon;
        }
    }

    private void ApplyPrimary(MediaSessionSnapshot snapshot, bool keepArtwork)
    {
        var fresh = _staleVisuals;
        _staleVisuals = false;
        _primarySessionKey = snapshot.SessionKey;
        _displayedPrimaryKey = snapshot.SessionKey;

        TryRaiseTrackSkip(snapshot);

        if (!keepArtwork || fresh || !string.IsNullOrWhiteSpace(snapshot.Title))
        {
            Title = string.IsNullOrWhiteSpace(snapshot.Title) ? "Без названия" : snapshot.Title;
        }

        if (!keepArtwork || fresh || !string.IsNullOrWhiteSpace(snapshot.Artist))
        {
            Artist = snapshot.Artist?.Trim() ?? string.Empty;
        }

        _displayedTrackKey = BuildTrackKey(Title, Artist);

        var appChanged = !string.Equals(AppId, snapshot.AppId, StringComparison.OrdinalIgnoreCase);
        AppId = snapshot.AppId;
        CanSkipNext = snapshot.CanSkipNext;
        CanSkipPrevious = snapshot.CanSkipPrevious;
        CanSeek = snapshot.CanSeek;
        CanTogglePlayback = snapshot.IsPlaying ? snapshot.CanPause : snapshot.CanPlay;

        if (appChanged && IsVolumeEditorOpen)
        {
            IsVolumeEditorOpen = false;
        }

        if (appChanged || !CanControlVolume)
        {
            RefreshVolume();
        }

        if (appChanged || AppIcon is null)
        {
            _ = LoadAppIconAsync(snapshot.AppId);
        }

        var duration = snapshot.Duration < TimeSpan.Zero ? TimeSpan.Zero : snapshot.Duration;
        var position = snapshot.Position < TimeSpan.Zero ? TimeSpan.Zero : snapshot.Position;
        if (duration > TimeSpan.Zero && position > duration)
        {
            position = duration;
        }

        SyncTimeline(position, duration, snapshot.IsPlaying);
        IsPlaying = snapshot.IsPlaying;

        // Never assign null artwork (pause/demote SMTC often omits bitmap briefly).
        if (snapshot.Artwork is not null)
        {
            Artwork = snapshot.Artwork;
        }
        else if ((fresh || !keepArtwork) &&
                 Artwork is null &&
                 _artworkCache.TryGetValue(snapshot.SessionKey, out var cachedArt))
        {
            Artwork = cachedArt;
        }

        // Last, so the reveal starts with the new frame already bound.
        HasSession = true;
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task GoPreviousAsync()
    {
        if (!CanSkipPrevious && CanSeek)
        {
            BeginSeekAnimation(-SeekSeconds);
            await _media.PreviousOrSeekBackAsync(_primarySessionKey);
            return;
        }

        if (CanSkipPrevious)
        {
            ArmTrackSkip(direction: -1, sessionKey: null);
        }
        else
        {
            // No skip control — seek path (no cube).
            await _media.PreviousOrSeekBackAsync(_primarySessionKey);
            return;
        }

        await _media.PreviousOrSeekBackAsync(_primarySessionKey);
        await PollTrackSkipAsync();
    }

    private async Task GoNextAsync()
    {
        if (!CanSkipNext && CanSeek)
        {
            BeginSeekAnimation(SeekSeconds);
            await _media.NextOrSeekForwardAsync(_primarySessionKey);
            return;
        }

        if (CanSkipNext)
        {
            ArmTrackSkip(direction: 1, sessionKey: null);
        }
        else
        {
            await _media.NextOrSeekForwardAsync(_primarySessionKey);
            return;
        }

        await _media.NextOrSeekForwardAsync(_primarySessionKey);
        await PollTrackSkipAsync();
    }

    /// <summary>
    /// Spotify (and others) often lag MediaProperties after TrySkip* — poll until the
    /// track key changes and the cube fires, or the arm window expires.
    /// </summary>
    private async Task PollTrackSkipAsync()
    {
        if (_pendingTrackSkipDir is null)
        {
            return;
        }

        for (var i = 0; i < 12 && !_disposed && _pendingTrackSkipDir is not null; i++)
        {
            await Task.Delay(100);
            if (_disposed || _pendingTrackSkipDir is null)
            {
                return;
            }

            await RefreshAsync(full: true, waitForLock: true);
        }
    }

    private void ArmTrackSkip(int direction, string? sessionKey)
    {
        _pendingTrackSkipDir = direction;
        _pendingTrackSkipSessionKey = sessionKey;
        _pendingTrackSkipUntil = DateTimeOffset.UtcNow.AddMilliseconds(TrackSkipWaitMs);
        // Still on the button's UI thread (before the first await in GoNext/GoPrevious).
        TrackSkipPreparing?.Invoke(this, new TrackSkipEventArgs(direction, sessionKey));
    }

    private void CancelTrackSkipArm()
    {
        if (_pendingTrackSkipDir is null)
        {
            return;
        }

        _pendingTrackSkipDir = null;
        _pendingTrackSkipSessionKey = null;
        _pendingTrackSkipUntil = null;
        TrackSkipCancelled?.Invoke(this, EventArgs.Empty);
    }

    private void TryRaiseTrackSkip(MediaSessionSnapshot snapshot)
    {
        // Primary path only.
        if (_pendingTrackSkipDir is null || !string.IsNullOrEmpty(_pendingTrackSkipSessionKey))
        {
            return;
        }

        TryCommitTrackSkip(snapshot, _displayedTrackKey);
    }

    private void TryRaiseSideTrackSkip(SideSessionViewModel existing, MediaSessionSnapshot snap)
    {
        if (_pendingTrackSkipDir is null ||
            string.IsNullOrEmpty(_pendingTrackSkipSessionKey) ||
            !string.Equals(_pendingTrackSkipSessionKey, snap.SessionKey, StringComparison.Ordinal))
        {
            return;
        }

        _sideTrackKeys.TryGetValue(snap.SessionKey, out var displayed);
        TryCommitTrackSkip(snap, displayed ?? string.Empty);
    }

    private void TryCommitTrackSkip(MediaSessionSnapshot snapshot, string displayedKey)
    {
        if (_pendingTrackSkipDir is null)
        {
            return;
        }

        if (_pendingTrackSkipUntil is { } until && DateTimeOffset.UtcNow > until)
        {
            CancelTrackSkipArm();
            return;
        }

        // Video keeps seek glyph morph. Known music apps (Spotify etc.) always get the cube
        // even if SMTC PlaybackType flaps to video.
        if (snapshot.IsVideo && !MediaKindHelper.IsKnownMusicAppId(snapshot.AppId))
        {
            CancelTrackSkipArm();
            return;
        }

        // Spotify briefly reports empty props mid-skip — wait for a real title.
        if (string.IsNullOrWhiteSpace(snapshot.Title))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(displayedKey))
        {
            return;
        }

        var nextKey = BuildTrackKey(snapshot.Title, snapshot.Artist?.Trim() ?? string.Empty);
        if (string.Equals(nextKey, displayedKey, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var dir = _pendingTrackSkipDir.Value;
        var key = _pendingTrackSkipSessionKey;
        _pendingTrackSkipDir = null;
        _pendingTrackSkipSessionKey = null;
        _pendingTrackSkipUntil = null;
        TrackSkipping?.Invoke(this, new TrackSkipEventArgs(dir, key));
    }

    private static string BuildTrackKey(string title, string artist) =>
        $"{title.Trim()}\u001f{artist.Trim()}";

    private void BeginSeekAnimation(double deltaSeconds)
    {
        var from = EstimatePosition();
        var to = ClampPosition(from + TimeSpan.FromSeconds(deltaSeconds));
        _seekFrom = from;
        _seekTo = to;
        _seekAnimStart = _clock.Elapsed.TotalSeconds;
        _seekAnimating = true;
        _seekGuardUntil = _seekAnimStart + 1.6;
        PublishTimeline(from);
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

    /// <summary>
    /// SMTC often re-reports a stale Position. Never jump backwards while playing unless it looks like a seek.
    /// </summary>
    private void SyncTimeline(TimeSpan reported, TimeSpan duration, bool playing)
    {
        _duration = duration;
        var now = _clock.Elapsed.TotalSeconds;

        // Right after local ±N seek: ignore stale SMTC that would teleport the bar back.
        if (now < _seekGuardUntil)
        {
            var estimated = EstimatePosition();
            if (Math.Abs((reported - estimated).TotalSeconds) <= 2.0)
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
            SetTimelineAnchor(reported, playing: false);
            PublishTimeline(reported);
            return;
        }

        var current = EstimatePosition();
        var deltaSeconds = (reported - current).TotalSeconds;

        // Large jump either way = external seek / track change.
        if (Math.Abs(deltaSeconds) >= 1.5 || _playbackRate <= 0)
        {
            _seekAnimating = false;
            SetTimelineAnchor(reported, playing: true);
            PublishTimeline(reported);
            return;
        }

        // Stale SMTC behind our clock — keep extrapolating, do not rewind.
        if (deltaSeconds < 0)
        {
            _playbackRate = 1;
            return;
        }

        // Source is a bit ahead — rebase gently.
        if (deltaSeconds > 0.4)
        {
            SetTimelineAnchor(reported, playing: true);
            PublishTimeline(reported);
        }
        else
        {
            _playbackRate = 1;
        }
    }

    private void SetTimelineAnchor(TimeSpan position, bool playing)
    {
        _anchorPosition = position;
        _anchorSeconds = _clock.Elapsed.TotalSeconds;
        _playbackRate = playing ? 1 : 0;
    }

    private void TickProgress()
    {
        // Empty-session grace used to expire with no follow-up refresh → widget stuck forever.
        if (_emptySessionsGraceUntil is not null &&
            DateTimeOffset.UtcNow >= _emptySessionsGraceUntil.Value)
        {
            _ = RefreshAsync(full: true);
        }

        foreach (var side in SideSessions)
        {
            side.TickTimelineClock();
        }

        if (!HasSession)
        {
            return;
        }

        // Primary app quit while SMTC still holds a zombie — collapse.
        var nowMs = Environment.TickCount64;
        if (nowMs - _lastPrimaryAliveCheckMs > 500)
        {
            _lastPrimaryAliveCheckMs = nowMs;
            if (!string.IsNullOrWhiteSpace(AppId) && !_volume.IsAppRunning(AppId))
            {
                _ = RefreshAsync(full: true);
                return;
            }
        }

        var position = EstimatePosition();
        PublishTimeline(position);
        if (_lyricsMode)
        {
            UpdateLyricsAt(position);
        }
    }

    private void QueueLyricsFetchIfNeeded()
    {
        if (!_lyricsMode || _disposed)
        {
            return;
        }

        var key = BuildTrackKey(Title, Artist);
        if (string.IsNullOrWhiteSpace(Title) ||
            string.Equals(key, _lyricsTrackKey, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _lyricsTrackKey = key;
        _lyricsLines = Array.Empty<LyricLine>();
        _lyricsIndex = -1;
        LyricsPrevLine = string.Empty;
        LyricsNextLine = string.Empty;
        LyricsCurrentLine = string.Empty;
        LyricsStatus = "Ищем текст…";
        _lyricsLoading = true;

        CancelLyricsFetch();
        var cts = new CancellationTokenSource();
        _lyricsCts = cts;
        var title = Title;
        var artist = Artist;
        var duration = _duration;
        _ = FetchLyricsAsync(title, artist, duration, key, cts.Token);
    }

    private async Task FetchLyricsAsync(
        string title,
        string artist,
        TimeSpan duration,
        string trackKey,
        CancellationToken cancellationToken)
    {
        LyricsResult result;
        try
        {
            result = await _lyrics.FetchAsync(title, artist, duration, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch
        {
            result = new LyricsResult { Found = false, Lines = Array.Empty<LyricLine>() };
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        await dispatcher.InvokeAsync(() =>
        {
            if (_disposed || cancellationToken.IsCancellationRequested ||
                !string.Equals(trackKey, _lyricsTrackKey, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _lyricsLoading = false;
            if (!result.Found)
            {
                _lyricsLines = Array.Empty<LyricLine>();
                LyricsStatus = "Текст не найден";
                LyricsCurrentLine = string.Empty;
                LyricsPrevLine = string.Empty;
                LyricsNextLine = string.Empty;
                return;
            }

            if (result.Instrumental)
            {
                _lyricsLines = Array.Empty<LyricLine>();
                LyricsStatus = "♪ instrumental";
                LyricsCurrentLine = string.Empty;
                LyricsPrevLine = string.Empty;
                LyricsNextLine = string.Empty;
                return;
            }

            _lyricsLines = result.Lines;
            LyricsStatus = string.Empty;
            UpdateLyricsAt(EstimatePosition());
        });
    }

    private void UpdateLyricsAt(TimeSpan position)
    {
        if (_lyricsLoading || _lyricsLines.Count == 0)
        {
            return;
        }

        var index = FindLyricIndex(position);
        if (index == _lyricsIndex)
        {
            return;
        }

        _lyricsIndex = index;
        LyricsPrevLine = index > 0 ? _lyricsLines[index - 1].Text : string.Empty;
        LyricsCurrentLine = index >= 0 ? _lyricsLines[index].Text : (_lyricsLines[0].Text);
        LyricsNextLine = index >= 0 && index + 1 < _lyricsLines.Count
            ? _lyricsLines[index + 1].Text
            : string.Empty;

        if (index < 0)
        {
            LyricsPrevLine = string.Empty;
            LyricsCurrentLine = _lyricsLines[0].Text;
            LyricsNextLine = _lyricsLines.Count > 1 ? _lyricsLines[1].Text : string.Empty;
        }
    }

    private int FindLyricIndex(TimeSpan position)
    {
        // Small lead so the line flips slightly before the beat feels late.
        var t = position + TimeSpan.FromMilliseconds(80);
        var best = -1;
        for (var i = 0; i < _lyricsLines.Count; i++)
        {
            if (_lyricsLines[i].Start <= t)
            {
                best = i;
            }
            else
            {
                break;
            }
        }

        return best;
    }

    private void CancelLyricsFetch()
    {
        try
        {
            _lyricsCts?.Cancel();
        }
        catch
        {
            // ignore
        }

        _lyricsCts?.Dispose();
        _lyricsCts = null;
        _lyricsLoading = false;
    }

    private static bool LoadLyricsModePreference()
    {
        try
        {
            var path = LyricsSettingsPath();
            if (!File.Exists(path))
            {
                return false;
            }

            return string.Equals(
                File.ReadAllText(path).Trim(),
                "1",
                StringComparison.Ordinal);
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
            var dir = Path.GetDirectoryName(LyricsSettingsPath());
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(LyricsSettingsPath(), enabled ? "1" : "0");
        }
        catch
        {
            // ignore
        }
    }

    private static string LyricsSettingsPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SoundTaskbar",
            "lyrics_mode");

    private TimeSpan EstimatePosition()
    {
        if (_seekAnimating)
        {
            var t = (_clock.Elapsed.TotalSeconds - _seekAnimStart) / SeekAnimSeconds;
            if (t >= 1)
            {
                _seekAnimating = false;
                SetTimelineAnchor(_seekTo, IsPlaying);
                return _seekTo;
            }

            var eased = 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);
            var delta = (_seekTo - _seekFrom).TotalSeconds * eased;
            return ClampPosition(_seekFrom + TimeSpan.FromSeconds(delta));
        }

        if (_playbackRate <= 0)
        {
            return _anchorPosition;
        }

        var elapsed = _clock.Elapsed.TotalSeconds - _anchorSeconds;
        var estimated = _anchorPosition + TimeSpan.FromSeconds(elapsed * _playbackRate);
        return ClampPosition(estimated);
    }

    private void PublishTimeline(TimeSpan position)
    {
        var nextText = $"{Format(position)} / {Format(_duration)}";
        var nextProgress = _duration.TotalSeconds <= 0
            ? 0
            : Math.Clamp(position.TotalSeconds / _duration.TotalSeconds, 0, 1);

        // Skip tiny progress repaints that force layered-window redraws.
        var minDelta = _seekAnimating ? 0.0004 : 0.0025;
        if (nextText == TimeText && Math.Abs(nextProgress - Progress) < minDelta)
        {
            return;
        }

        TimeText = nextText;
        Progress = nextProgress;
    }

    private static string Format(TimeSpan value)
    {
        if (value.TotalHours >= 1)
        {
            return value.ToString(@"h\:mm\:ss");
        }

        return value.ToString(@"m\:ss");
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

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
