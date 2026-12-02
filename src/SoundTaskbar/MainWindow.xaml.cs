using System;
using System.CodeDom.Compiler;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SoundTaskbar.Abstractions;
using SoundTaskbar.Controls;
using SoundTaskbar.Motion;
using SoundTaskbar.Services;
using SoundTaskbar.ViewModels;

namespace SoundTaskbar;

public partial class MainWindow : Window
{
	private enum SwapFaceKind
	{
		Cube,
		CubeHorizontal,
		Seek
	}

	private enum TrackSkipFaceKind
	{
		Cube,
		Slide
	}

	private sealed class AnimationClockHolder : Animatable
	{
		public static readonly DependencyProperty ValueProperty = DependencyProperty.Register("Value", typeof(double), typeof(AnimationClockHolder), new PropertyMetadata((object)0.0, (PropertyChangedCallback)((DependencyObject d, DependencyPropertyChangedEventArgs e) =>
		{
			((AnimationClockHolder)(object)d).ProgressChanged?.Invoke((double)e.NewValue);
		})));

		public Action<double>? ProgressChanged;

		private bool _cancelled;

		public double Value
		{
			get
			{
				return (double)((DependencyObject)this).GetValue(ValueProperty);
			}
			set
			{
				((DependencyObject)this).SetValue(ValueProperty, (object)value);
			}
		}

		protected override Freezable CreateInstanceCore()
		{
			return (Freezable)(object)new AnimationClockHolder();
		}

		public void Cancel()
		{
			_cancelled = true;
			ProgressChanged = null;
			BeginAnimation(ValueProperty, null);
		}

		public void Start(double from, double to, Duration duration, IEasingFunction? ease, Action? onDone)
		{
			_cancelled = false;
			BeginAnimation(ValueProperty, null);
			Value = from;
			DoubleAnimation doubleAnimation = new DoubleAnimation
			{
				From = from,
				To = to,
				Duration = duration,
				EasingFunction = ease,
				FillBehavior = FillBehavior.HoldEnd
			};
			doubleAnimation.Completed += (object? _, EventArgs _) =>
			{
				if (_cancelled)
				{
					return;
				}
				// Clearing the animation reverts to the pre-anim local value (from).
				// Mute ProgressChanged so that revert doesn't flash a teleport frame.
				Action<double>? progress = ProgressChanged;
				ProgressChanged = null;
				BeginAnimation(ValueProperty, null);
				Value = to;
				ProgressChanged = progress;
				progress?.Invoke(to);
				onDone?.Invoke();
			};
			BeginAnimation(ValueProperty, doubleAnimation);
		}

		static AnimationClockHolder()
		{
			//IL_0032: Unknown result type (might be due to invalid IL or missing references)
			//IL_003c: Expected Obj, but got Unknown
			//IL_0037: Unknown result type (might be due to invalid IL or missing references)
			//IL_0041: Expected Obj, but got Unknown
		}
	}

	private const double VolumeClosedWidth = 16.0;

	private const double VolumeOpenWidth = 74.0;

	private const double VolumeButtonWidth = 16.0;

	private const double PrimaryArtFullWidth = 28.0;

	private const double PlayTransportFullWidth = 30.0;

	private const double NextTransportFullWidth = 16.0;

	private static readonly DependencyProperty ParkedRevealProperty = DependencyProperty.Register("ParkedReveal", typeof(double), typeof(MainWindow), new PropertyMetadata((object)0.0, (PropertyChangedCallback)OnParkedRevealChanged));

	private readonly MediaViewModel _viewModel;

	/// <summary>Orchestration seam over the same instance as <see cref="_viewModel"/> (events, lifecycle).</summary>
	private readonly IMediaOrchestrator _media;

	private readonly EventHandler<TaskbarAppearance> _appearanceHandler;

	private readonly EventHandler<TaskbarLayout> _layoutHandler;

	private readonly SolidColorBrush _titleBrush = new SolidColorBrush(Color.FromRgb(245, 245, 245));

	private readonly SolidColorBrush _mutedBrush = new SolidColorBrush(Color.FromRgb(184, 192, 204));

	private readonly SolidColorBrush _lyricsNextBrush = new SolidColorBrush(Color.FromRgb(122, 130, 142));

	private readonly SolidColorBrush _progressTrackBrush = new SolidColorBrush(Color.FromArgb(85, byte.MaxValue, byte.MaxValue, byte.MaxValue));

	private readonly SolidColorBrush _progressFillBrush = new SolidColorBrush(Color.FromRgb(158, 197, byte.MaxValue));

	private readonly SolidColorBrush _discordMicBrush = new SolidColorBrush(Color.FromRgb(0xF2, 0xF4, 0xF7));

	private Abstractions.ITaskbarHost? _taskbarHost;

	private Abstractions.ITaskbarAppearanceSource? _appearance;

	private bool _parkedOpen;

	private bool _playPlayOpen;

	private bool _pairNameCollapsed;

	private bool _layoutReady;

	private double _parkedChipTarget;

	private AnimationClockHolder? _playPlayClock;

	private AnimationClockHolder? _swapClock;

	private int _volumeChromeAnimId;

	private int _volumeEditorAnimId;

	private int _discordVolumeAnimId;

	private bool _pausePlayVolumeChromeCollapsed;

	private FrameworkElement? _swapChip;

	private readonly List<FrameworkElement> _swapLiveFaces = new List<FrameworkElement>();

	private bool _primarySwapAnimating;
	private PrimarySwapEventArgs? _pendingPrimarySwap;

	private readonly List<(FrameworkElement GhostRoot, Transform GhostTransform, FrameworkElement Live, Transform LiveTransform, TrackSkipFaceKind Kind, double Width)> _trackSkipFaces = new List<(FrameworkElement, Transform, FrameworkElement, Transform, TrackSkipFaceKind, double)>();

	private readonly List<FrameworkElement> _trackSkipClipParents = new List<FrameworkElement>();

	private int _trackSkipDirection;

	private DispatcherTimer? _trackSkipTimer;

	private DateTime _trackSkipAnimStart;

	private bool _trackSkipTimelineActive;

	private string _trackSkipTimeFrom = string.Empty;

	private string _trackSkipTimeTo = string.Empty;

	private double _trackSkipTimeWidthFrom = 1.0;

	private double _trackSkipTimeWidthTo = 1.0;

	private double _trackSkipSlashWidth = 8.0;

	private double _trackSkipRowWidth = 1.0;

	private double _trackSkipOrangeFromPx;

	private double _trackSkipOrangeToPx;

	private ProgressBar? _trackSkipProgressBar;

	private FrameworkElement? _trackSkipTimeHost;

	private TextBlock? _trackSkipTimeText;

	private string? _trackSkipTimelineSessionKey;

	private bool _widgetShown;

	private bool _widgetVisibilityBusy;

	private bool _revealAnimating;

	private bool _morphAfterClock;

	private bool _morphScheduled;

	private bool _appearanceIsLight;

	private Color? _traySample;

	private readonly TranslateTransform _widgetShift = new TranslateTransform();

	private readonly TranslateTransform _primaryArtShift = new TranslateTransform();

	private readonly TranslateTransform _primaryMetaShift = new TranslateTransform();

	private const double ChipVolumeClosedWidth = 14.0;

	private const double ChipVolumeOpenWidth = 64.0;

	private const int PlayPlayMorphMs = 520;

	private const int WidgetRevealMs = 480;

	private const double WidgetRevealShift = 10.0;

	private const int PrimarySwapMs = 560;

	private const int LyricsAdvanceMs = 480;

	private const int LyricsSequencePhaseMs = 320;

	private const int LyricsTrackRefreshRailMs = 480;

	/// <summary>Slower paced phases for pause+play → video "no lyrics" → restore.</summary>
	private const int LyricsVideoPhaseMs = 480;

	private const int LyricsVideoGapMs = 180;

	private FrameworkElement? _lyricsCubeGhost;

	private TranslateTransform? _lyricsCubeGhostSlide;

	private TranslateTransform? _lyricsCurrentSlide;

	private FrameworkElement? _lyricsNextGhost;

	private TranslateTransform? _lyricsNextGhostSlide;

	private TranslateTransform? _lyricsNextSlide;

	private double _lyricsRiseFrom = 12.0;

	private double _lyricsNextRiseFrom = 6.0;

	private AnimationClockHolder? _lyricsAdvanceClock;

	private bool _lyricsLineAdvancing;

	private bool _lyricsSequenceBusy;

	private bool _lyricsPrimaryReady;

	/// <summary>Canvas X of widget right edge; pinned while a lyrics morph runs.</summary>
	private double _lyricsLayoutAnchorRight = double.NaN;

	private bool _suppressParkedReveal;

	private double _lyricsRailReveal;

	private const double LyricsRailWidthDip = 216.5;

	private const double SoloShellWidthDip = 310.0;

	private AnimationClockHolder? _lyricsSequenceClock;

	private TaskCompletionSource? _lyricsAnimTcs;

	private const int LyricsVideoNoticeHoldMs = 2200;

	private int _videoNoticeEpoch;

	private static double ParkedDividerWidth => 16.5;

	private double ParkedReveal
	{
		get
		{
			return (double)((DependencyObject)this).GetValue(ParkedRevealProperty);
		}
		set
		{
			((DependencyObject)this).SetValue(ParkedRevealProperty, (object)value);
		}
	}

	private static void OnParkedRevealChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
	{
		var window = (MainWindow)(object)d;
		if (window._suppressParkedReveal)
		{
			return;
		}
		window.ApplyParkedReveal((double)e.NewValue);
	}

	public MainWindow(MediaViewModel viewModel)
	{
		_viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
		_media = viewModel;
		InitializeComponent();
		DataContext = _viewModel;
		_appearanceHandler = (object? _, TaskbarAppearance appearance) =>
		{
			ApplyAppearance(appearance);
		};
		_layoutHandler = (object? _, TaskbarLayout layout) =>
		{
			ApplyLayout(layout);
		};
		_media.PropertyChanged += OnViewModelPropertyChanged;
		_viewModel.SideSessions.CollectionChanged += OnSideSessionsChanged;
		_media.ParkedLayoutChanged += OnParkedLayoutChanged;
		_media.PrimarySwapping += OnPrimarySwapping;
		_media.PlayPlayDemoting += OnPlayPlayDemoting;
		_media.TrackSkipPreparing += OnTrackSkipPreparing;
		_media.TrackSkipping += OnTrackSkipping;
		_media.TrackSkipCancelled += OnTrackSkipCancelled;
		_media.LyricsLineChanging += OnLyricsLineChanging;
		_media.LyricsTrackRefreshing += OnLyricsTrackRefreshing;
		_media.LyricsSourceRestarting += OnLyricsSourceRestarting;
		_media.LyricsRestoreRequested += OnLyricsRestoreRequested;
		_viewModel.Discord.VisibilityChanged += OnDiscordChromeChanged;
		_viewModel.Discord.PropertyChanged += OnDiscordPropertyChanged;
		foreach (SideSessionViewModel sideSession in _viewModel.SideSessions)
		{
			sideSession.PropertyChanged += OnSideSessionPropertyChanged;
		}
		WidgetRoot.RenderTransform = _widgetShift;
		WidgetRoot.Opacity = 0.0;
		PrimaryArtHost.RenderTransform = _primaryArtShift;
		PrimaryMetaHost.RenderTransform = _primaryMetaShift;
		TitleMarquee.Foreground = _titleBrush;
		ArtistText.Foreground = _mutedBrush;
		TimeText.Foreground = _mutedBrush;
		ArtworkPlaceholder.Foreground = _mutedBrush;
		ProgressBar.Background = _progressTrackBrush;
		ProgressBar.Foreground = _progressFillBrush;
		VolumeHost.Width = 16.0;
		VolumeSlider.Opacity = 0.0;
		VolumeSlider.IsHitTestVisible = false;
		DiscordMicHost.Width = DiscordViewModel.MicHostWidth;
		DiscordDeafenHost.Width = DiscordViewModel.DeafenHostWidth;
		DiscordVolumeHost.Width = DiscordViewModel.VolumeClosedWidth;
		DiscordVolumeSlider.Opacity = 0.0;
		DiscordVolumeSlider.IsHitTestVisible = false;
		DiscordMicButton.Foreground = _discordMicBrush;
		SnapDiscordMicColor();
		SingleHost.Opacity = 1.0;
		SingleHost.IsHitTestVisible = true;
		ParkedHost.Width = 0.0;
		ParkedHost.Opacity = 0.0;
		ParkedDivider.Width = 0.0;
		ParkedDivider.Opacity = 0.0;
		ParkedDivider.Margin = new Thickness(0.0);
		_parkedChipTarget = 0.0;
		ParkedReveal = 0.0;
		_playPlayOpen = false;
	}

	private async void OnLoaded(object sender, RoutedEventArgs e)
	{
		_taskbarHost = new TaskbarHostService(this);
		_taskbarHost.LayoutChanged += _layoutHandler;
		_taskbarHost.RevealFraction = 0.0;
		_taskbarHost.Start();
		_appearance = new TaskbarAppearanceService(this);
		_appearance.Changed += _appearanceHandler;
		_appearance.Start();
		ApplyAppearance(_appearance.Current);
		await _media.InitializeAsync();
		await ((DispatcherObject)this).Dispatcher.InvokeAsync((Action)(() =>
		{
		}), (DispatcherPriority)6);
		SettleColdStartLayout();
		await ((DispatcherObject)this).Dispatcher.InvokeAsync((Action)(() =>
		{
		}), (DispatcherPriority)6);
		SettleColdStartLayout();
		_layoutReady = true;
		_ = RequestPresentationStateAsync(TransitionIntent.ColdStart, animate: true);
	}

	private void SettleColdStartLayout()
	{
		bool isPlayPlay = _viewModel.IsPlayPlay;
		SyncParkedListAlignment(isPlayPlay);
		_playPlayOpen = isPlayPlay;
		if (_viewModel.IsLyricsMode)
		{
			_parkedOpen = false;
			_parkedChipTarget = 0.0;
			SealParkedReveal(0.0);
			_viewModel.ApplyParkedCompositeWidth(null);
			_lyricsPrimaryReady = true;
			// Lyrics uses Play+Play shell (primary trim + left rail).
			double playPlayShell = _viewModel.LyricsFullShellWidth;
			_viewModel.PublishWidgetWidth(playPlayShell);
			SnapLyricsRail(1.0);
			ApplyLyricsPrimaryChrome(lyricsChrome: true);
			SyncLyricsTextBrush();
			SnapPrimaryVolumeEditorChrome();
			if (_taskbarHost != null)
			{
				PushTaskbarShellWidth(playPlayShell, flush: true);
			}
			return;
		}

		// Leaving lyrics (or any stale rail) must fully clear the text chip before pair/solo chrome.
		_lyricsPrimaryReady = false;
		CloseLyricsRailVisual();
		ApplyLyricsPrimaryChrome(lyricsChrome: false, collapseParked: false);
		SyncLyricsTextBrush();

		if (!_viewModel.ShowParkedRail || ParkedList.Items.Count == 0)
		{
			_parkedOpen = false;
			_parkedChipTarget = 0.0;
			SealParkedReveal(0.0);
			SnapPrimaryVolumeEditorChrome();
			_viewModel.PublishWidgetWidth(MediaViewModel.SoloWidgetWidth);
			WidgetRoot.Width = MediaViewModel.SoloWidgetWidth;
			if (_taskbarHost != null)
			{
				PushTaskbarShellWidth(MediaViewModel.SoloWidgetWidth, flush: true);
			}
			return;
		}

		foreach (object item in (IEnumerable)ParkedList.Items)
		{
			if (item is SideSessionViewModel sideSessionViewModel)
			{
				sideSessionViewModel.ExpandProgress = sideSessionViewModel.ShowExpandedMeta ? 1.0 : 0.0;
				sideSessionViewModel.MetaRailWidth = sideSessionViewModel.ShowExpandedMeta
					? sideSessionViewModel.MeasuredMetaRailWidth
					: 0.0;
			}
		}

		// play+play keeps chip on the left of its slot; pause+play must hug the divider (right).
		SyncParkedListAlignment(isPlayPlay);
		SnapParkedChipAgainstDivider(isPlayPlay);
		if (isPlayPlay)
		{
			_viewModel.ApplyPlayPlayCompositeWidth(_parkedChipTarget);
		}
		else
		{
			_viewModel.ApplyParkedCompositeWidth(_parkedChipTarget);
		}
		SnapPausePlayVolumeChrome(collapsed: false);
		SnapPrimaryVolumeEditorChrome();
		if (_taskbarHost != null)
		{
			PushTaskbarShellWidth(_viewModel.DesiredWidgetWidth, flush: true);
		}
		ApplyChipMarqueeScrims();
	}

	private double DiscordChrome => _viewModel.Discord.Chrome;

	private bool _taskbarSplitCentered;

	/// <summary>XAML DiscordDivider: Width 16.5 + Margin.Left 4. Hidden in centered split (far from media).</summary>
	private const double DiscordDividerChrome = 20.5;

	private double DiscordStripWidth(bool splitCentered)
	{
		if (!_viewModel.Discord.IsVisible)
		{
			return 0.0;
		}
		// Combined (left-aligned) keeps the divider; centered split does not need it.
		double strip = DiscordChrome;
		if (splitCentered)
		{
			strip = Math.Max(1.0, DiscordChrome - DiscordDividerChrome);
		}
		return strip;
	}

	private void PushTaskbarShellWidth(double mediaShell, bool flush = false)
	{
		if (_taskbarHost == null)
		{
			return;
		}
		double media = mediaShell > 0.5 ? LayoutShellMath.ClampShell(mediaShell) : 0.0;
		_taskbarHost.DesiredMediaWidthDip = media;
		_taskbarHost.DesiredDiscordWidthDip = DiscordStripWidth(_taskbarSplitCentered);
		if (flush)
		{
			_taskbarHost.FlushRegion();
		}
	}

	private void SetMediaChromeVisible(bool visible)
	{
		Visibility v = visible ? Visibility.Visible : Visibility.Collapsed;
		SingleHost.Visibility = v;
		VuHost.Visibility = v;
		VolumeHost.Visibility = v;
		TransportHost.Visibility = v;
		SyncDiscordDividerVisibility(visible);
	}

	private void SyncDiscordDividerVisibility(bool mediaVisible)
	{
		DiscordDivider.Visibility = mediaVisible && !_taskbarSplitCentered
			? Visibility.Visible
			: Visibility.Collapsed;
	}

	/// <summary>Keep Discord strip when preference+process are on but no SMTC sessions.</summary>
	private void ApplyDiscordOnlyLayout()
	{
		CancelVideoNoticeDismiss();
		_parkedOpen = false;
		_parkedChipTarget = 0.0;
		_playPlayOpen = false;
		SealParkedReveal(0.0);
		CloseLyricsRailVisual();
		SnapLyricsRail(0.0);
		SetMediaChromeVisible(false);
		SnapDiscordVolumeChrome();
		double strip = Math.Max(1.0, DiscordChrome - DiscordDividerChrome);
		WidgetRoot.Width = 1.0;
		WidgetRoot.Opacity = 0.0;
		DiscordRoot.Width = strip;
		DiscordRoot.Opacity = 1.0;
		_viewModel.PublishWidgetWidth(0.0);
		if (_taskbarHost != null)
		{
			_taskbarHost.DesiredMediaWidthDip = 0.0;
			_taskbarHost.DesiredDiscordWidthDip = strip;
			_taskbarHost.RevealFraction = 1.0;
			_taskbarHost.FlushRegion();
		}
		_widgetShown = true;
		_widgetShift.X = 0.0;
	}

	private void OnDiscordChromeChanged(object? sender, EventArgs e)
	{
		if (!_layoutReady || _lyricsSequenceBusy || LayoutMotionBusy || _transitionApplying)
		{
			return;
		}
		if (_viewModel.Discord.IsVisible)
		{
			SnapDiscordVolumeChrome();
		}
		if (!_viewModel.HasSession)
		{
			if (_viewModel.Discord.IsVisible)
			{
				ApplyDiscordOnlyLayout();
			}
			else
			{
				SnapBlockLayout(WidgetState.Hidden);
			}
			return;
		}
		double media = _viewModel.DesiredWidgetWidth > 1.0
			? _viewModel.DesiredWidgetWidth
			: MediaViewModel.SoloWidgetWidth;
		WidgetRoot.Width = media;
		WidgetRoot.Opacity = 1.0;
		PushTaskbarShellWidth(media, flush: true);
	}

	private void OnDiscordPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(DiscordViewModel.IsVolumeEditorOpen))
		{
			ContentAnimator.AnimateDiscordVolumeEditor(_viewModel.Discord.IsVolumeEditorOpen);
			return;
		}
		if (e.PropertyName is nameof(DiscordViewModel.MuteColor)
			or nameof(DiscordViewModel.IsMuted)
			or nameof(DiscordViewModel.IsDeafened)
			or nameof(DiscordViewModel.IsSpeaking))
		{
			AnimateDiscordMicColor();
		}
	}

	private void SnapDiscordMicColor()
	{
		Color current = _discordMicBrush.Color;
		_discordMicBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
		_discordMicBrush.Color = _viewModel.Discord.MuteColor;
		_ = current;
	}

	private void AnimateDiscordMicColor()
	{
		Color target = _viewModel.Discord.MuteColor;
		// Freeze displayed (animated) color into the local value before clearing the
		// clock — BeginAnimation(null) otherwise snaps to a stale base (white blink).
		Color current = _discordMicBrush.Color;
		_discordMicBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
		_discordMicBrush.Color = current;
		if (current == target)
		{
			return;
		}

		bool targetDanger = target.R > 0xE0 && target.G < 0x60;
		bool currentDanger = current.R > 0xE0 && current.G < 0x60;
		// Red stays red / leave red without a fade-through-white animation.
		if (targetDanger || currentDanger)
		{
			_discordMicBrush.Color = target;
			return;
		}

		_discordMicBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation
		{
			From = current,
			To = target,
			Duration = TimeSpan.FromMilliseconds(120.0),
			EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
			FillBehavior = FillBehavior.Stop
		});
		_discordMicBrush.Color = target;
	}

	private void SnapDiscordVolumeChrome()
	{
		_discordVolumeAnimId++;
		// Layout snaps must never leave mic/deafen at width 0 / non-hittable. Close the
		// volume steal if it was stuck open from a previous HoldEnd animation.
		if (_viewModel.Discord.IsVolumeEditorOpen
		    && (DiscordMicHost.Width < 1.0 || !DiscordMicHost.IsHitTestVisible))
		{
			_viewModel.Discord.IsVolumeEditorOpen = false;
		}
		bool open = _viewModel.Discord.IsVolumeEditorOpen;
		DiscordMicHost.BeginAnimation(FrameworkElement.WidthProperty, null);
		DiscordDeafenHost.BeginAnimation(FrameworkElement.WidthProperty, null);
		DiscordVolumeHost.BeginAnimation(FrameworkElement.WidthProperty, null);
		DiscordVolumeSlider.BeginAnimation(UIElement.OpacityProperty, null);
		DiscordMicHost.Width = open ? 0.0 : DiscordViewModel.MicHostWidth;
		DiscordDeafenHost.Width = open ? 0.0 : DiscordViewModel.DeafenHostWidth;
		DiscordVolumeHost.Width = open ? DiscordViewModel.VolumeOpenWidth : DiscordViewModel.VolumeClosedWidth;
		DiscordVolumeSlider.Opacity = open ? 1.0 : 0.0;
		DiscordVolumeSlider.IsHitTestVisible = open;
		DiscordMicHost.IsHitTestVisible = !open;
		DiscordDeafenHost.IsHitTestVisible = !open;
		DiscordMicButton.IsHitTestVisible = !open;
		DiscordDeafenButton.IsHitTestVisible = !open;
		DiscordVolumeButton.Width = DiscordViewModel.VolumeClosedWidth;
		DiscordVolumeButton.Opacity = 1.0;
		DiscordVolumeButton.IsHitTestVisible = true;
		DiscordMicButton.IsEnabled = true;
		DiscordDeafenButton.IsEnabled = true;
		DiscordVolumeButton.IsEnabled = true;
	}

	private void AnimateDiscordVolumeEditor(bool open)
	{
		// Same motion as primary VolumeHost: width + opacity together so the slider
		// slides out of / back into the pinned speaker (ClipToBounds + Right align).
		TimeSpan duration = TimeSpan.FromMilliseconds(260.0);
		CubicEase ease = new CubicEase
		{
			EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn
		};
		int animId = ++_discordVolumeAnimId;
		DiscordMicHost.IsHitTestVisible = !open;
		DiscordDeafenHost.IsHitTestVisible = !open;
		DiscordMicButton.IsHitTestVisible = !open;
		DiscordDeafenButton.IsHitTestVisible = !open;
		DiscordVolumeSlider.IsHitTestVisible = open;
		DiscordVolumeButton.Width = DiscordViewModel.VolumeClosedWidth;
		DiscordVolumeButton.Opacity = 1.0;
		DiscordVolumeButton.IsHitTestVisible = true;

		double micTo = open ? 0.0 : DiscordViewModel.MicHostWidth;
		double deafTo = open ? 0.0 : DiscordViewModel.DeafenHostWidth;
		double volTo = open ? DiscordViewModel.VolumeOpenWidth : DiscordViewModel.VolumeClosedWidth;
		AnimateDiscordHostWidth(DiscordMicHost, micTo, open ? DiscordViewModel.MicHostWidth : 0.0, duration, ease, animId);
		AnimateDiscordHostWidth(DiscordDeafenHost, deafTo, open ? DiscordViewModel.DeafenHostWidth : 0.0, duration, ease, animId);
		AnimateDiscordHostWidth(DiscordVolumeHost, volTo, open ? DiscordViewModel.VolumeClosedWidth : DiscordViewModel.VolumeOpenWidth, duration, ease, animId);

		double opacityFrom = open ? 0.0 : (DiscordVolumeSlider.Opacity > 0.05 ? DiscordVolumeSlider.Opacity : 1.0);
		DiscordVolumeSlider.BeginAnimation(UIElement.OpacityProperty, null);
		DiscordVolumeSlider.Opacity = opacityFrom;
		DiscordVolumeSlider.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
		{
			From = opacityFrom,
			To = open ? 1.0 : 0.0,
			Duration = duration,
			EasingFunction = ease,
			FillBehavior = FillBehavior.HoldEnd
		});
	}

	private void AnimateDiscordHostWidth(
		FrameworkElement host,
		double to,
		double fallbackFrom,
		Duration duration,
		IEasingFunction ease,
		int animId)
	{
		// Capture before clearing HoldEnd so close/open doesn't jump to the XAML base.
		double from = host.ActualWidth > 0.5 ? host.ActualWidth : fallbackFrom;
		host.BeginAnimation(FrameworkElement.WidthProperty, null);
		host.Width = from;
		DoubleAnimation anim = new DoubleAnimation
		{
			From = from,
			To = to,
			Duration = duration,
			EasingFunction = ease,
			FillBehavior = FillBehavior.HoldEnd
		};
		anim.Completed += (_, _) =>
		{
			if (animId != _discordVolumeAnimId)
			{
				return;
			}
			host.BeginAnimation(FrameworkElement.WidthProperty, null);
			host.Width = to;
		};
		host.BeginAnimation(FrameworkElement.WidthProperty, anim);
	}

	/// <summary>
	/// Collapse/expand left chip to its mode size and pin it to the divider.
	/// pause+play = Right align + compact width; play+play = Left align + expanded width.
	/// </summary>
	private void SnapParkedChipAgainstDivider(bool playPlay)
	{
		ParkedHost.IsHitTestVisible = true;
		ParkedHost.BeginAnimation(FrameworkElement.WidthProperty, null);
		ParkedDivider.BeginAnimation(FrameworkElement.WidthProperty, null);
		SnapChipVolumeHosts();
		SyncChipMetaWidths(animate: false);
		PushChipMetaHostWidths();
		// Clear any leftover expanded meta host width so measure is compact in pause+play.
		// Use EffectiveMetaRailWidth so an open volume slider keeps its steal during remasure.
		for (int i = 0; i < ParkedList.Items.Count; i++)
		{
			if (ParkedList.Items[i] is not SideSessionViewModel side)
			{
				continue;
			}
			DependencyObject? container = ParkedList.ItemContainerGenerator.ContainerFromIndex(i);
			if (container != null && FindDescendantByName(container, "ChipMetaHost") is FrameworkElement metaHost)
			{
				metaHost.BeginAnimation(FrameworkElement.WidthProperty, null);
				metaHost.Width = side.ShowExpandedMeta ? side.EffectiveMetaRailWidth : 0.0;
			}
		}
		ParkedHost.Opacity = 1.0;
		ParkedHost.Width = double.NaN;
		ParkedDivider.Opacity = 1.0;
		ParkedDivider.Width = ParkedDividerWidth;
		ParkedDivider.Margin = new Thickness(0.0);
		ParkedHost.UpdateLayout();
		ParkedList.UpdateLayout();
		double measured = Math.Max(1.0, Math.Ceiling(MeasureParkedListWidth()));
		if (measured < 8.0)
		{
			measured = playPlay ? 200.0 : 72.0;
		}
		_parkedChipTarget = measured;
		_parkedOpen = true;
		_playPlayOpen = playPlay;
		SealParkedReveal(1.0);
		ParkedHost.Width = measured;
		ParkedHost.Opacity = 1.0;
		ParkedDivider.Width = ParkedDividerWidth;
		ParkedDivider.Opacity = 1.0;
		SyncParkedListAlignment(playPlay);
	}

	/// <summary>Hide lyrics rail without touching parked chip/divider geometry.</summary>
	private void CloseLyricsRailVisual()
	{
		_lyricsRailReveal = 0.0;
		LyricsRailHost.BeginAnimation(FrameworkElement.WidthProperty, null);
		LyricsRailHost.Width = 0.0;
		LyricsRailHost.Opacity = 0.0;
		LyricsRailHost.IsHitTestVisible = false;
		StopLyricsCube(removeGhost: true);
	}

	/// <summary>
	/// Keeps primary volume slider, source-name collapse, and time-text collapse in lockstep.
	/// Layout snaps must not restore the name/time while the slider is still open.
	/// </summary>
	private void SnapPrimaryVolumeEditorChrome()
	{
		bool open = _viewModel.IsVolumeEditorOpen;
		bool collapseName = open || _viewModel.ShowPairAppIcon;

		// Don't kill an in-flight open/close morph (layout snaps used to zero the slider).
		if (_volumeEditorAnimId == 0)
		{
			VolumeHost.BeginAnimation(FrameworkElement.WidthProperty, null);
			VolumeHost.Width = open ? 74.0 : 16.0;
			VolumeSlider.BeginAnimation(UIElement.OpacityProperty, null);
			VolumeSlider.Opacity = open ? 1.0 : 0.0;
		}
		VolumeSlider.IsHitTestVisible = open;
		VolumeButton.BeginAnimation(FrameworkElement.WidthProperty, null);
		VolumeButton.Width = 16.0;
		VolumeButton.BeginAnimation(UIElement.OpacityProperty, null);
		VolumeButton.Opacity = 1.0;
		VolumeButton.IsHitTestVisible = true;

		SourceNameHost.BeginAnimation(FrameworkElement.WidthProperty, null);
		SourceNameHost.Width = collapseName ? 0.0 : double.NaN;
		SourceText.BeginAnimation(UIElement.OpacityProperty, null);
		SourceText.Opacity = 1.0;
		_pairNameCollapsed = collapseName;

		if (!_viewModel.IsLyricsMode || open)
		{
			TimeTextHost.BeginAnimation(FrameworkElement.WidthProperty, null);
			TimeTextHost.Width = open ? 0.0 : double.NaN;
			TimeTextHost.RenderTransform = Transform.Identity;
			TimeText.BeginAnimation(UIElement.OpacityProperty, null);
			TimeText.Opacity = open ? 0.0 : 1.0;
		}
	}

	private void OnClosed(object? sender, EventArgs e)
	{
		_media.PropertyChanged -= OnViewModelPropertyChanged;
		_viewModel.SideSessions.CollectionChanged -= OnSideSessionsChanged;
		_media.ParkedLayoutChanged -= OnParkedLayoutChanged;
		_media.PrimarySwapping -= OnPrimarySwapping;
		_media.PlayPlayDemoting -= OnPlayPlayDemoting;
		_media.TrackSkipPreparing -= OnTrackSkipPreparing;
		_media.TrackSkipping -= OnTrackSkipping;
		_media.TrackSkipCancelled -= OnTrackSkipCancelled;
		_media.LyricsLineChanging -= OnLyricsLineChanging;
		_media.LyricsTrackRefreshing -= OnLyricsTrackRefreshing;
		_media.LyricsSourceRestarting -= OnLyricsSourceRestarting;
		_media.LyricsRestoreRequested -= OnLyricsRestoreRequested;
		_viewModel.Discord.VisibilityChanged -= OnDiscordChromeChanged;
		_viewModel.Discord.PropertyChanged -= OnDiscordPropertyChanged;
		AbortLyricsSequenceAnims();
		StopTrackSkipTimer();
		DiscardTrackSkipFaces();
		foreach (SideSessionViewModel sideSession in _viewModel.SideSessions)
		{
			sideSession.PropertyChanged -= OnSideSessionPropertyChanged;
		}
		if (_taskbarHost != null)
		{
			_taskbarHost.LayoutChanged -= _layoutHandler;
			_taskbarHost.Dispose();
		}
		if (_appearance != null)
		{
			_appearance.Changed -= _appearanceHandler;
			_appearance.Dispose();
		}
		_media.Dispose();
	}

	private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(MediaViewModel.PresentationState))
		{
			// Always enqueue — coordinator coalesces while busy; never drop mode switches.
			_ = RequestPresentationStateAsync();
			// Repair: Mode is already PlayPlay in the coordinator (from==to skips SnapState)
			// while ShowExpandedMeta was cleared — left chip stays compact with two ❚❚.
			if (!_transitionApplying
				&& !_lyricsSequenceBusy
				&& !LayoutMotionBusy
				&& _viewModel.PresentationState.Mode == WidgetMode.PlayPlay
				&& !_viewModel.IsPlayPlay)
			{
				SnapBlockLayout(_viewModel.PresentationState);
			}
			return;
		}
		if (e.PropertyName == "IsVolumeEditorOpen")
		{
			ContentAnimator.AnimateVolumeEditor(_viewModel.IsVolumeEditorOpen);
			return;
		}
		if (e.PropertyName == "ShowParkedRail")
		{
			return;
		}
		if (e.PropertyName == "ShowPairAppIcon")
		{
			// Structural commit owns pair chrome; don't animate mid-transition (demote flash).
			if (!_lyricsSequenceBusy && !_transitionApplying && !LayoutMotionBusy)
			{
				SyncParkedListAlignment(_viewModel.ShowPairAppIcon || _viewModel.IsPlayPlay);
				if (_viewModel.IsVolumeEditorOpen)
				{
					// Name/time stay collapsed with the slider; only sync pair flag intent.
					SnapPrimaryVolumeEditorChrome();
				}
				else if (_viewModel.ShowPairAppIcon != _pairNameCollapsed)
				{
					AnimateSourceNameForPair(_viewModel.ShowPairAppIcon, _layoutReady);
				}
			}
			return;
		}
		if (e.PropertyName == "IsPlayPlay")
		{
			// Demote CommitDemoteLayout flips IsPlayPlay before SnapBlockLayout — skip the
			// intermediate Right-align-while-still-expanded frame.
			if (!_lyricsSequenceBusy && !_transitionApplying && !LayoutMotionBusy)
			{
				SyncParkedListAlignment(_viewModel.IsPlayPlay);
				SnapPausePlayVolumeChrome(collapsed: false);
			}
			return;
		}
		if (e.PropertyName == "HasSession")
		{
			if (!_viewModel.HasSession)
			{
				AbortLyricsSequenceAnims(keepRail: true);
			}
			return;
		}
		if (e.PropertyName == "DesiredWidgetWidth")
		{
			if (_taskbarHost != null && !_widgetVisibilityBusy && _playPlayClock == null && !_lyricsSequenceBusy && !LayoutMotionBusy && !_transitionApplying && _lyricsSequenceClock == null)
			{
				PushTaskbarShellWidth(_viewModel.DesiredWidgetWidth);
			}
			return;
		}
		if (e.PropertyName == "IsLyricsMode")
		{
			SyncLyricsMenuCheck();
			// Layout morphs own geometry while busy — do not snap mid-flight.
			return;
		}
		if (e.PropertyName == "IsVideo")
		{
			return;
		}
		bool flag;
		switch (e.PropertyName)
		{
		case "IsLyricsStatus":
		case "IsLyricsInstrumentalBlock":
		case "LyricsDisplayCurrent":
		case "LyricsNextLine":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag)
		{
			if (_lyricsAdvanceClock != null && !_lyricsLineAdvancing)
			{
				StopLyricsCube(removeGhost: true);
			}
			SyncLyricsTextBrush();
		}
	}

	private void SyncLyricsTextBrush()
	{
		bool isLyricsStatus = _viewModel.IsLyricsStatus;
		bool isLyricsInstrumentalBlock = _viewModel.IsLyricsInstrumentalBlock;
		LyricsCurrentText.FontSize = (isLyricsInstrumentalBlock ? 12 : 9);
		LyricsCurrentText.LineHeight = (isLyricsInstrumentalBlock ? 12 : 10);
		if (!_lyricsLineAdvancing)
		{
			// Gap ♪ is a normal lyric slot — same bright foreground as sung lines.
			// Only status ("текст не найден") stays muted.
			LyricsCurrentText.Foreground = isLyricsStatus ? _mutedBrush : _titleBrush;
		}
		LyricsNextText.Foreground = _lyricsNextBrush;
		bool flag = !isLyricsStatus && !string.IsNullOrEmpty(_viewModel.LyricsNextLine);
		LyricsNextText.Height = (flag ? 10 : 0);
		LyricsNextText.Margin = (flag ? new Thickness(0.0, 1.0, 0.0, 0.0) : new Thickness(0.0));
		LyricsNextText.Visibility = ((!flag) ? Visibility.Collapsed : Visibility.Visible);
		LyricsNextText.RenderTransform = Transform.Identity;
		if (!_lyricsLineAdvancing)
		{
			LyricsNextText.Opacity = (flag ? 1 : 0);
		}
	}

	// ─── Lyrics shell morph (rewritten) ─────────────────────────────────────
	//
	// Geometry: widget grows/shrinks to the LEFT; right edge stays pinned.
	//
	// ENTER (music):
	//   1) Primary phase — one clock: shell → 250, name → 0, parked → 0, rail = 0
	//   2) Wait for LRC (no motion)
	//   3) Rail phase — one clock: rail 0→1, shell 250→250+rail
	//
	// EXIT (mirror):
	//   1) Rail phase — rail 1→0, shell → 250
	//   2) Primary phase — shell → 310, name → full; then parked open if needed
	//
	// Video: primary → rail with «У видео нет текста» → hold → full exit.
	// Track change while open: rail wipe only (primary stays).
	//
	// Rules: only ApplyLyricsFrame mutates shell/rail/name during a sequence.
	//        Never snap the app name via AnimateSourceNameForPair mid-sequence.

	private void ApplyLyricsPrimaryChrome(bool lyricsChrome, bool collapseParked = true)
	{
		PrimaryMetaHost.BeginAnimation(FrameworkElement.WidthProperty, null);
		((DependencyObject)PrimaryMetaHost).ClearValue(FrameworkElement.WidthProperty);
		PrimaryMetaHost.HorizontalAlignment = HorizontalAlignment.Stretch;
		if (lyricsChrome)
		{
			if (collapseParked)
			{
				_parkedOpen = false;
				_playPlayOpen = false;
				_suppressParkedReveal = true;
				BeginAnimation(ParkedRevealProperty, null);
				((DependencyObject)this).SetValue(ParkedRevealProperty, 0.0);
				_suppressParkedReveal = false;
				ParkedHost.BeginAnimation(FrameworkElement.WidthProperty, null);
				ParkedHost.Width = 0.0;
				ParkedHost.Opacity = 0.0;
				ParkedDivider.BeginAnimation(FrameworkElement.WidthProperty, null);
				ParkedDivider.Width = 0.0;
				ParkedDivider.Opacity = 0.0;
			}
			TimeTextHost.BeginAnimation(FrameworkElement.WidthProperty, null);
			((DependencyObject)TimeTextHost).ClearValue(FrameworkElement.WidthProperty);
			TimeTextHost.RenderTransform = Transform.Identity;
			TimeText.BeginAnimation(UIElement.OpacityProperty, null);
			TimeText.Opacity = 1.0;
			TitleMarquee.InvalidateMeasure();
			TitleMarquee.SetHovering(hovering: false);
		}
		else if (!_viewModel.IsPlayPlay)
		{
			StopLyricsCube(removeGhost: true);
		}
	}

	private void CaptureLyricsLayoutAnchor()
	{
		double left = Canvas.GetLeft(WidgetRoot);
		if (double.IsNaN(left))
		{
			left = 0.0;
		}
		_lyricsLayoutAnchorRight = left + Math.Max(WidgetRoot.Width, 1.0);
	}

	private void ClearLyricsLayoutAnchor() => _lyricsLayoutAnchorRight = double.NaN;

	private double MeasureSourceNameWidth()
	{
		SourceText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
		return Math.Max(1.0, Math.Ceiling(SourceText.DesiredSize.Width + SourceText.Margin.Left));
	}

	private double ReadSourceNameWidth(double fallbackFull)
	{
		if (SourceNameHost.ActualWidth > 0.5)
		{
			return SourceNameHost.ActualWidth;
		}
		double w = SourceNameHost.Width;
		if (!double.IsNaN(w) && w > 0.5)
		{
			return w;
		}
		return fallbackFull;
	}

	private void SnapLyricsRail(double reveal)
	{
		reveal = Math.Clamp(reveal, 0.0, 1.0);
		// Open: play+play primary + rail. Closed outside lyrics: full solo (310), not primary 250.
		double shell = reveal < 0.01
			? (_viewModel.IsLyricsMode
				? _viewModel.LyricsPrimaryShellWidth
				: MediaViewModel.SoloWidgetWidth)
			: _viewModel.LyricsPrimaryShellWidth + LayoutShellMath.LyricsRailWidth * reveal;
		double name = (_pairNameCollapsed || _viewModel.ShowPairAppIcon)
			? 0.0
			: ReadSourceNameWidth(MeasureSourceNameWidth());
		double left = Canvas.GetLeft(WidgetRoot);
		double currentShell = WidgetRoot.Width > 1.0 ? WidgetRoot.Width : shell;
		double anchorRight = double.IsNaN(left) ? double.NaN : left + currentShell;
		LayoutFrame frame = CaptureLayoutFrame().With(
			shellWidth: shell,
			railReveal: reveal,
			nameWidth: name,
			parkedReveal: 0.0,
			dividerReveal: 0.0,
			anchorRight: anchorRight);
		ApplyLayoutFrame(frame);
		_layout?.Snap(frame);
	}

	private void AbortLyricsSequenceAnims(bool keepRail = false)
	{
		_layout?.Abort();
		_lyricsSequenceClock?.Cancel();
		_lyricsSequenceClock = null;
		TaskCompletionSource? lyricsAnimTcs = _lyricsAnimTcs;
		_lyricsAnimTcs = null;
		lyricsAnimTcs?.TrySetResult();
		ClearLyricsLayoutAnchor();
		_lyricsSequenceBusy = false;
		_viewModel.LockLyricsShell(locked: false, !keepRail);
		if (keepRail)
		{
			_lyricsAdvanceClock?.Cancel();
			_lyricsAdvanceClock = null;
			_lyricsLineAdvancing = false;
			LyricsCurrentText.RenderTransform = Transform.Identity;
			LyricsCurrentText.Opacity = 1.0;
			LyricsNextText.RenderTransform = Transform.Identity;
			if (_lyricsCubeGhost != null)
			{
				SwapOverlay.Children.Remove(_lyricsCubeGhost);
				_lyricsCubeGhost = null;
			}
			if (_lyricsNextGhost != null)
			{
				SwapOverlay.Children.Remove(_lyricsNextGhost);
				_lyricsNextGhost = null;
			}
		}
		else
		{
			StopLyricsCube(removeGhost: true);
		}
	}



	private static double Lerp(double from, double to, double t) => from + (to - from) * t;

	/// <summary>
	/// Phase 1: morph to/from lyrics primary — one clock, shell + name together.
	/// enter: shell→250, name full→0. exit: shell→310, name 0→full (same t / easing).
	/// On exit shell is floored by primary+name so the source slot never starves mid-lerp.
	/// </summary>


	/// <summary>Phase alone: pause chip + divider shrink into the primary edge.</summary>


	/// <summary>Phase 2: expand/collapse text rail. Primary shell width = 250 + rail*p.</summary>


	/// <summary>
	/// pause+play → video notice → pause+play. One phase at a time with gaps.
	/// </summary>


	/// <summary>After yield→pause+play: wipe fully right, then appear with primary+rail.</summary>
	private async void OnLyricsRestoreRequested(object? sender, EventArgs e)
	{
		if (!Dispatcher.CheckAccess())
		{
			Dispatcher.Invoke(() => OnLyricsRestoreRequested(sender, e));
			return;
		}
		_lyricsSequenceBusy = false;
		CancelVideoNoticeDismiss();
		await _viewModel.SetLyricsModeAsync(enabled: true);
		if (!_layoutReady)
		{
			SettleColdStartLayout();
			return;
		}
		await RequestPresentationStateAsync();
	}









	private void SyncLyricsMenuCheck() => LyricsMenuItem.IsChecked = _viewModel.IsLyricsMode;









	private double MeasureParkedListWidthClamped()
	{
		double width = ParkedHost.Width;
		double opacity = ParkedHost.Opacity;
		try
		{
			ParkedHost.Opacity = 0.0;
			ParkedHost.Width = double.NaN;
			ParkedHost.UpdateLayout();
			ParkedList.UpdateLayout();
			double num = Math.Ceiling(MeasureParkedListWidth());
			return (num < 1.0) ? 72.0 : num;
		}
		finally
		{
			ParkedHost.Width = width;
			ParkedHost.Opacity = opacity;
		}
	}

	private async void OnLyricsTrackRefreshing(object? sender, EventArgs e)
	{
		if (!Dispatcher.CheckAccess())
		{
			Dispatcher.Invoke(() => OnLyricsTrackRefreshing(sender, e));
			return;
		}
		if (_layoutReady && _lyricsRailReveal >= 0.01)
		{
			await RequestPresentationStateAsync(TransitionIntent.LyricsTrackRefresh);
		}
	}

	private void FinishLyricsSequenceChrome()
	{
		if (!_viewModel.HasSession)
		{
			return;
		}
		SyncParkedListAlignment(_viewModel.ShowPairAppIcon || _viewModel.IsPlayPlay);
		// Never hard-snap — enter/exit already drove the name on the morph clock.
	}

	private void OnLyricsLineChanging(object? sender, Abstractions.LyricsLineChangingEventArgs e)
	{
		if (!((DispatcherObject)this).Dispatcher.CheckAccess())
		{
			((DispatcherObject)this).Dispatcher.Invoke((Action)(() =>
			{
				OnLyricsLineChanging(sender, e);
			}));
			return;
		}
		if (!_viewModel.IsLyricsMode || !_layoutReady || _lyricsSequenceBusy || _lyricsRailReveal < 0.5
		    || LyricsHost.ActualWidth < 1.0 || LyricsHost.ActualHeight < 1.0
		    || _viewModel.IsLyricsStatus || string.IsNullOrWhiteSpace(LyricsCurrentText.Text))
		{
			return;
		}

		bool animateNext = e.AnimateNext;
		StopLyricsCube(removeGhost: true);
		_lyricsLineAdvancing = true;
		double width = Math.Max(1.0, LyricsCurrentText.ActualWidth);
		double num = Math.Max(1.0, LyricsCurrentText.ActualHeight);
		_lyricsRiseFrom = Math.Clamp(num * 0.45, 8.0, 16.0);
		_lyricsNextRiseFrom = 6.0;
		TranslateTransform translateTransform = new TranslateTransform(0.0, 0.0);
		TextBlock textBlock = new TextBlock
		{
			Text = LyricsCurrentText.Text,
			FontFamily = LyricsCurrentText.FontFamily,
			FontSize = LyricsCurrentText.FontSize,
			FontWeight = LyricsCurrentText.FontWeight,
			Foreground = LyricsCurrentText.Foreground,
			LineHeight = LyricsCurrentText.LineHeight,
			TextAlignment = TextAlignment.Right,
			TextWrapping = TextWrapping.Wrap,
			TextTrimming = TextTrimming.CharacterEllipsis,
			Width = width,
			MaxHeight = LyricsCurrentText.MaxHeight,
			RenderTransformOrigin = new Point(0.5, 1.0),
			RenderTransform = translateTransform,
			IsHitTestVisible = false,
			Opacity = 1.0
		};
		Point val = LyricsCurrentText.TranslatePoint(new Point(0.0, 0.0), SwapOverlay);
		Canvas.SetLeft(textBlock, val.X);
		Canvas.SetTop(textBlock, val.Y);
		Panel.SetZIndex(textBlock, 60);
		SwapOverlay.Children.Add(textBlock);
		FrameworkElement? frameworkElement = null;
		TranslateTransform? translateTransform2 = null;
		if (animateNext
		    && LyricsNextText.Visibility == Visibility.Visible
		    && !string.IsNullOrEmpty(LyricsNextText.Text)
		    && LyricsNextText.Opacity > 0.05)
		{
			translateTransform2 = new TranslateTransform(0.0, 0.0);
			frameworkElement = new TextBlock
			{
				Text = LyricsNextText.Text,
				FontFamily = LyricsNextText.FontFamily,
				FontSize = LyricsNextText.FontSize,
				FontWeight = LyricsNextText.FontWeight,
				Foreground = LyricsNextText.Foreground,
				LineHeight = LyricsNextText.LineHeight,
				TextAlignment = TextAlignment.Right,
				TextWrapping = TextWrapping.NoWrap,
				TextTrimming = TextTrimming.CharacterEllipsis,
				Width = Math.Max(1.0, LyricsNextText.ActualWidth),
				Height = 10.0,
				RenderTransformOrigin = new Point(0.5, 1.0),
				RenderTransform = translateTransform2,
				IsHitTestVisible = false,
				Opacity = 1.0
			};
			Point val2 = LyricsNextText.TranslatePoint(new Point(0.0, 0.0), SwapOverlay);
			Canvas.SetLeft(frameworkElement, val2.X);
			Canvas.SetTop(frameworkElement, val2.Y);
			Panel.SetZIndex(frameworkElement, 59);
			SwapOverlay.Children.Add(frameworkElement);
		}
		TranslateTransform translateTransform3 = new TranslateTransform(0.0, _lyricsRiseFrom);
		LyricsCurrentText.RenderTransformOrigin = new Point(0.5, 1.0);
		LyricsCurrentText.RenderTransform = translateTransform3;
		LyricsCurrentText.Opacity = 0.0;
		_lyricsCubeGhost = textBlock;
		_lyricsCubeGhostSlide = translateTransform;
		_lyricsCurrentSlide = translateTransform3;
		_lyricsNextGhost = frameworkElement;
		_lyricsNextGhostSlide = translateTransform2;
		if (animateNext)
		{
			TranslateTransform translateTransform4 = new TranslateTransform(0.0, _lyricsNextRiseFrom);
			LyricsNextText.RenderTransformOrigin = new Point(0.5, 1.0);
			LyricsNextText.RenderTransform = translateTransform4;
			LyricsNextText.Opacity = 0.0;
			LyricsNextText.Visibility = Visibility.Visible;
			LyricsNextText.Height = 10.0;
			LyricsNextText.Margin = new Thickness(0.0, 1.0, 0.0, 0.0);
			_lyricsNextSlide = translateTransform4;
		}
		else
		{
			// Keep preview verse locked while ♪/3/2/1 morph on the main line.
			_lyricsNextSlide = null;
			LyricsNextText.RenderTransform = Transform.Identity;
			if (!string.IsNullOrEmpty(_viewModel.LyricsNextLine))
			{
				LyricsNextText.Visibility = Visibility.Visible;
				LyricsNextText.Height = 10.0;
				LyricsNextText.Margin = new Thickness(0.0, 1.0, 0.0, 0.0);
				LyricsNextText.Opacity = 1.0;
			}
		}
		ApplyLyricsAdvanceFrame(0.0);
		Dispatcher.BeginInvoke(new Action(StartLyricsAdvanceClock), DispatcherPriority.Render);
	}

	private void StartLyricsAdvanceClock()
	{
		if (_lyricsCubeGhost == null || _lyricsCubeGhostSlide == null || _lyricsCurrentSlide == null)
		{
			_lyricsLineAdvancing = false;
			return;
		}
		_lyricsAdvanceClock?.Cancel();
		AnimationClockHolder clock = new AnimationClockHolder();
		_lyricsAdvanceClock = clock;
		CubicEase ease = new CubicEase
		{
			EasingMode = EasingMode.EaseInOut
		};
		AnimationClockHolder animationClockHolder = clock;
		animationClockHolder.ProgressChanged = (Action<double>)Delegate.Combine(animationClockHolder.ProgressChanged, new Action<double>(ApplyLyricsAdvanceFrame));
		clock.Start(0.0, 1.0, TimeSpan.FromMilliseconds(480.0), ease, () =>
		{
			if (_lyricsAdvanceClock == clock)
			{
				_lyricsAdvanceClock = null;
			}
			ApplyLyricsAdvanceFrame(1.0);
			StopLyricsCube(removeGhost: true);
		});
	}

	private void ApplyLyricsAdvanceFrame(double t)
	{
		t = Math.Clamp(t, 0.0, 1.0);
		if (_lyricsCubeGhostSlide != null)
		{
			_lyricsCubeGhostSlide.Y = (0.0 - _lyricsRiseFrom) * t;
		}
		if (_lyricsCubeGhost != null)
		{
			_lyricsCubeGhost.Opacity = 1.0 - Math.Min(1.0, t / 0.65);
		}
		if (_lyricsCurrentSlide != null)
		{
			_lyricsCurrentSlide.Y = _lyricsRiseFrom * (1.0 - t);
		}
		LyricsCurrentText.Opacity = Math.Min(1.0, t / 0.5);
		if (_lyricsNextGhostSlide != null)
		{
			_lyricsNextGhostSlide.Y = (0.0 - _lyricsNextRiseFrom) * t;
		}
		if (_lyricsNextGhost != null)
		{
			_lyricsNextGhost.Opacity = 1.0 - t;
		}
		if (_lyricsNextSlide != null)
		{
			_lyricsNextSlide.Y = _lyricsNextRiseFrom * (1.0 - t);
		}
		if (_lyricsNextSlide != null)
		{
			LyricsNextText.Opacity = string.IsNullOrEmpty(_viewModel.LyricsNextLine) ? 0.0 : t;
		}
	}

	private void StopLyricsCube(bool removeGhost)
	{
		_lyricsAdvanceClock?.Cancel();
		_lyricsAdvanceClock = null;
		_lyricsLineAdvancing = false;
		if (removeGhost && _lyricsCubeGhost != null)
		{
			SwapOverlay.Children.Remove(_lyricsCubeGhost);
		}
		if (removeGhost && _lyricsNextGhost != null)
		{
			SwapOverlay.Children.Remove(_lyricsNextGhost);
		}
		_lyricsCubeGhost = null;
		_lyricsCubeGhostSlide = null;
		_lyricsCurrentSlide = null;
		_lyricsNextGhost = null;
		_lyricsNextGhostSlide = null;
		_lyricsNextSlide = null;
		LyricsCurrentText.RenderTransform = Transform.Identity;
		LyricsCurrentText.RenderTransformOrigin = new Point(0.5, 1.0);
		LyricsCurrentText.Opacity = 1.0;
		LyricsNextText.RenderTransform = Transform.Identity;
		LyricsNextText.RenderTransformOrigin = new Point(0.5, 1.0);
		SyncLyricsTextBrush();
	}

	private void OnSideSessionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
	{
		if (e.OldItems != null)
		{
			foreach (SideSessionViewModel oldItem in e.OldItems)
			{
				oldItem.PropertyChanged -= OnSideSessionPropertyChanged;
			}
		}
		if (e.NewItems != null)
		{
			foreach (SideSessionViewModel newItem in e.NewItems)
			{
				newItem.PropertyChanged += OnSideSessionPropertyChanged;
			}
		}
		ApplyChipMarqueeScrims();
		// Demote CommitDemoteLayout mutates SideSessions; a mid-commit StateChanged here
		// coalesced into Single/pause+pause before the demote snap finished.
		if (_layoutReady && !_transitionApplying && !LayoutMotionBusy)
		{
			_ = RequestPresentationStateAsync();
		}
	}

	private void OnSideSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (sender is SideSessionViewModel sideSessionViewModel && !(e.PropertyName != "IsVolumeEditorOpen"))
		{
			if (sideSessionViewModel.ShowExpandedMeta && sideSessionViewModel.ExpandProgress > 0.5)
			{
				AnimatePlayPlaySideVolume(sideSessionViewModel);
			}
			else if (!sideSessionViewModel.ShowExpandedMeta)
			{
				AnimateCompactPauseVolume(sideSessionViewModel);
			}
		}
	}

	private void OnParkedLayoutChanged(object? sender, EventArgs e)
	{
		// Structural chip geometry belongs to TransitionCoordinator only.
		if (!_viewModel.ShowParkedRail || !_layoutReady || _primarySwapAnimating
			|| _lyricsSequenceBusy || LayoutMotionBusy || _transitionApplying)
		{
			return;
		}
		if (_parkedOpen && ParkedHost.ActualWidth > 1.0)
		{
			if (_playPlayOpen || _viewModel.IsPlayPlay)
			{
				return;
			}
			SoftResizeParkedChip();
		}
		else
		{
			_ = RequestPresentationStateAsync();
		}
	}

	private void ScheduleSideMorph()
	{
		// V5/V6 morphs run only through TransitionCoordinator → MorphLeftChip.
	}

	private void CompleteSideMorphClock()
	{
		_playPlayClock = null;
		_morphAfterClock = false;
	}

	private void MorphSideChips(bool animate)
	{
		// Legacy play+play morph removed; pair morph is MorphLeftChip via the matrix plan.
	}


	private void SetChipProgress(IReadOnlyList<SideSessionViewModel> sides, double[] from, double[] to, double[] metaTargets, double t)
	{
		for (int i = 0; i < sides.Count; i++)
		{
			SideSessionViewModel sideSessionViewModel = sides[i];
			double num = (sideSessionViewModel.ExpandProgress = from[i] + (to[i] - from[i]) * t);
			sideSessionViewModel.MetaRailWidth = metaTargets[i] * num;
			DependencyObject val = ParkedList.ItemContainerGenerator.ContainerFromItem(sideSessionViewModel);
			if (val != null && FindDescendantByName(val, "ChipMetaHost") is FrameworkElement frameworkElement)
			{
				frameworkElement.BeginAnimation(FrameworkElement.WidthProperty, null);
				frameworkElement.Width = sideSessionViewModel.EffectiveMetaRailWidth;
			}
		}
	}

	private void ApplySideFrame(IReadOnlyList<SideSessionViewModel> sides, double[] from, double[] to, double[] metaTargets, double t, double chipWidth, double shellWidth)
	{
		SetChipProgress(sides, from, to, metaTargets, t);
		SyncParkedListAlignment(_playPlayOpen || t > 0.5);
		ParkedHost.BeginAnimation(FrameworkElement.WidthProperty, null);
		ParkedHost.Width = chipWidth;
		ParkedHost.Opacity = 1.0;
		ParkedDivider.Width = ParkedDividerWidth;
		ParkedDivider.Margin = new Thickness(0.0);
		ParkedDivider.Opacity = 1.0;
		PushTaskbarShellWidth(shellWidth);
	}

	private void SyncParkedListAlignment(bool playPlay)
	{
		HorizontalAlignment horizontalAlignment = ((!playPlay) ? HorizontalAlignment.Right : HorizontalAlignment.Left);
		ParkedList.HorizontalAlignment = horizontalAlignment;
		ParkedHost.HorizontalAlignment = horizontalAlignment;
	}

	private void SyncChipMetaWidths(bool animate)
	{
		for (int i = 0; i < ParkedList.Items.Count; i++)
		{
			if (ParkedList.Items[i] is SideSessionViewModel { TargetMetaRailWidth: var targetMetaRailWidth } sideSessionViewModel && !animate)
			{
				sideSessionViewModel.MetaRailWidth = targetMetaRailWidth;
				DependencyObject val = ParkedList.ItemContainerGenerator.ContainerFromIndex(i);
				if (val != null && FindDescendantByName(val, "ChipMetaHost") is FrameworkElement frameworkElement)
				{
					frameworkElement.BeginAnimation(FrameworkElement.WidthProperty, null);
					frameworkElement.Width = sideSessionViewModel.EffectiveMetaRailWidth;
				}
			}
		}
	}

	private void PushChipMetaHostWidths()
	{
		for (int i = 0; i < ParkedList.Items.Count; i++)
		{
			if (ParkedList.Items[i] is SideSessionViewModel sideSessionViewModel)
			{
				DependencyObject val = ParkedList.ItemContainerGenerator.ContainerFromIndex(i);
				if (val != null && FindDescendantByName(val, "ChipMetaHost") is FrameworkElement frameworkElement)
				{
					frameworkElement.BeginAnimation(FrameworkElement.WidthProperty, null);
					frameworkElement.Width = sideSessionViewModel.EffectiveMetaRailWidth;
				}
			}
		}
	}

	private void SoftResizeParkedChip()
	{
		if (_transitionApplying || LayoutMotionBusy || _playPlayOpen || !_parkedOpen
			|| _viewModel.SideSessions.Any((SideSessionViewModel s) => s.IsVolumeEditorOpen))
		{
			return;
		}
		SnapChipVolumeHosts();
		ParkedHost.BeginAnimation(FrameworkElement.WidthProperty, null);
		ParkedHost.Width = double.NaN;
		ParkedHost.UpdateLayout();
		ParkedList.UpdateLayout();
		double to = Math.Max(1.0, Math.Ceiling(MeasureParkedListWidth()));
		_parkedChipTarget = to;
		ParkedHost.Width = to;
		_viewModel.ApplyParkedCompositeWidth(to);
		_taskbarHost?.FlushRegion();
	}

	private void AnimatePlayPlaySideVolume(SideSessionViewModel side)
	{
		for (int i = 0; i < ParkedList.Items.Count; i++)
		{
			if (ParkedList.Items[i] != side)
			{
				continue;
			}
			DependencyObject val = ParkedList.ItemContainerGenerator.ContainerFromIndex(i);
			if (val != null)
			{
				bool isVolumeEditorOpen = side.IsVolumeEditorOpen;
				TimeSpan timeSpan = TimeSpan.FromMilliseconds(260.0);
				CubicEase cubicEase = new CubicEase
				{
					EasingMode = (isVolumeEditorOpen ? EasingMode.EaseOut : EasingMode.EaseIn)
				};
				SyncParkedListAlignment(playPlay: true);
				if (FindDescendantByName(val, "ChipMetaHost") is FrameworkElement frameworkElement)
				{
					double effectiveMetaRailWidth = side.EffectiveMetaRailWidth;
					double fullMeta = Math.Max(side.MetaRailWidth, side.MeasuredMetaRailWidth);
					double stolenMeta = Math.Max(13.0, fullMeta - 50.0);
					double num;
					if (frameworkElement.ActualWidth > 0.5)
					{
						num = frameworkElement.ActualWidth;
					}
					else if (!double.IsNaN(frameworkElement.Width) && frameworkElement.Width > 0.0)
					{
						num = frameworkElement.Width;
					}
					else
					{
						// Opening: start from full meta; closing: start from stolen meta.
						num = isVolumeEditorOpen ? fullMeta : stolenMeta;
					}
					ApplyChipVolumeOpen(val, isVolumeEditorOpen, animate: true, timeSpan, cubicEase);
					AnimateChipCollapseHost(val, "ChipTimeTextHost", "ChipTimeText", isVolumeEditorOpen, timeSpan, cubicEase);
					frameworkElement.BeginAnimation(FrameworkElement.WidthProperty, null);
					frameworkElement.Width = num;
					frameworkElement.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation
					{
						From = num,
						To = effectiveMetaRailWidth,
						Duration = timeSpan,
						EasingFunction = cubicEase,
						FillBehavior = FillBehavior.HoldEnd
					});
				}
			}
			break;
		}
	}

	private static void ApplyChipVolumeOpen(DependencyObject container, bool open, bool animate, Duration? duration = null, IEasingFunction? ease = null)
	{
		if (!(FindDescendantByName(container, "ChipVolumeHostExpanded") is FrameworkElement frameworkElement))
		{
			return;
		}
		Duration duration2 = duration ?? ((Duration)TimeSpan.FromMilliseconds(260.0));
		IEasingFunction easingFunction = ease ?? new CubicEase
		{
			EasingMode = (open ? EasingMode.EaseOut : EasingMode.EaseIn)
		};
		double num = (open ? 64.0 : 14.0);
		double num2 = (open ? 1.0 : 0.0);
		if (FindDescendantByName(container, "ChipVolumeButton") is FrameworkElement frameworkElement2)
		{
			frameworkElement2.BeginAnimation(FrameworkElement.WidthProperty, null);
			frameworkElement2.Width = 14.0;
			frameworkElement2.BeginAnimation(UIElement.OpacityProperty, null);
			frameworkElement2.Opacity = 1.0;
			frameworkElement2.IsHitTestVisible = true;
		}
		double from = frameworkElement.ActualWidth > 0.5
			? frameworkElement.ActualWidth
			: (open ? 14.0 : 64.0);
		frameworkElement.BeginAnimation(FrameworkElement.WidthProperty, null);
		if (!animate)
		{
			frameworkElement.Width = num;
			if (FindDescendantByName(container, "ChipVolumeSlider") is FrameworkElement frameworkElement3)
			{
				frameworkElement3.BeginAnimation(UIElement.OpacityProperty, null);
				frameworkElement3.Opacity = num2;
				frameworkElement3.IsHitTestVisible = open;
			}
			return;
		}
		frameworkElement.Width = from;
		frameworkElement.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation
		{
			From = from,
			To = num,
			Duration = duration2,
			EasingFunction = easingFunction,
			FillBehavior = FillBehavior.HoldEnd
		});
		if (FindDescendantByName(container, "ChipVolumeSlider") is FrameworkElement frameworkElement4)
		{
			frameworkElement4.BeginAnimation(UIElement.OpacityProperty, null);
			frameworkElement4.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
			{
				To = num2,
				Duration = duration2,
				EasingFunction = easingFunction,
				FillBehavior = FillBehavior.HoldEnd
			});
			frameworkElement4.IsHitTestVisible = open;
		}
	}

	private static void AnimateChipCollapseHost(DependencyObject container, string hostName, string textName, bool volumeOpen, Duration duration, IEasingFunction ease)
	{
		//IL_0075: Unknown result type (might be due to invalid IL or missing references)
		//IL_008f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0094: Unknown result type (might be due to invalid IL or missing references)
		DependencyObject val = FindDescendantByName(container, hostName);
		FrameworkElement host = val as FrameworkElement;
		if (host == null)
		{
			return;
		}
		val = FindDescendantByName(container, textName);
		FrameworkElement text = val as FrameworkElement;
		if (text == null)
		{
			return;
		}
		text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
		Size desiredSize = text.DesiredSize;
		double num = Math.Max(1.0, Math.Ceiling(desiredSize.Width + text.Margin.Left + text.Margin.Right));
		double width = host.Width;
		if (volumeOpen && !double.IsNaN(width) && width < 0.5 && host.ActualWidth < 0.5)
		{
			host.BeginAnimation(FrameworkElement.WidthProperty, null);
			host.Width = 0.0;
			text.BeginAnimation(UIElement.OpacityProperty, null);
			text.Opacity = 0.0;
			return;
		}
		double num2;
		if (host.ActualWidth > 0.5)
		{
			num2 = host.ActualWidth;
		}
		else if (!double.IsNaN(width) && width >= 0.0)
		{
			num2 = width;
		}
		else
		{
			num2 = (volumeOpen ? num : 0.0);
		}
		double num3 = (volumeOpen ? 0.0 : num);
		double num4 = (double.IsNaN(text.Opacity) ? ((double)(volumeOpen ? 1 : 0)) : text.Opacity);
		int opacityTo = ((!volumeOpen) ? 1 : 0);
		if (Math.Abs(num3 - num2) < 0.5 && Math.Abs((double)opacityTo - num4) < 0.02)
		{
			host.BeginAnimation(FrameworkElement.WidthProperty, null);
			host.Width = (volumeOpen ? 0.0 : double.NaN);
			text.BeginAnimation(UIElement.OpacityProperty, null);
			text.Opacity = opacityTo;
			return;
		}
		host.BeginAnimation(FrameworkElement.WidthProperty, null);
		host.Width = num2;
		text.BeginAnimation(UIElement.OpacityProperty, null);
		text.Opacity = num4;
		DoubleAnimation doubleAnimation = new DoubleAnimation
		{
			From = num2,
			To = num3,
			Duration = duration,
			EasingFunction = ease,
			FillBehavior = FillBehavior.HoldEnd
		};
		doubleAnimation.Completed += (object? _, EventArgs _) =>
		{
			host.BeginAnimation(FrameworkElement.WidthProperty, null);
			host.Width = (volumeOpen ? 0.0 : double.NaN);
			text.BeginAnimation(UIElement.OpacityProperty, null);
			text.Opacity = opacityTo;
		};
		host.BeginAnimation(FrameworkElement.WidthProperty, doubleAnimation);
		text.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
		{
			From = num4,
			To = opacityTo,
			Duration = duration,
			EasingFunction = ease,
			FillBehavior = FillBehavior.HoldEnd
		});
	}

	private void ApplyChipMarqueeScrims()
	{
		for (int i = 0; i < ParkedList.Items.Count; i++)
		{
			DependencyObject val = ParkedList.ItemContainerGenerator.ContainerFromIndex(i);
			if (val != null)
			{
				ApplyMarqueeScrims(val);
			}
		}
	}

	private void ApplyMarqueeScrims(DependencyObject root)
	{
		if (root is MarqueeText marqueeText)
		{
			marqueeText.SetEdgeScrim(_appearanceIsLight, _traySample);
		}
		int childrenCount = VisualTreeHelper.GetChildrenCount(root);
		for (int i = 0; i < childrenCount; i++)
		{
			ApplyMarqueeScrims(VisualTreeHelper.GetChild(root, i));
		}
	}

	private void OnMarqueeZoneEnter(object sender, MouseEventArgs e)
	{
		TitleMarquee.SetHovering(hovering: true);
	}

	private void OnMarqueeZoneLeave(object sender, MouseEventArgs e)
	{
		((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)(Action)(() =>
		{
			if (!SingleHost.IsMouseOver)
			{
				TitleMarquee.SetHovering(hovering: false);
			}
		}), (DispatcherPriority)5, Array.Empty<object>());
	}


	private void SealParkedReveal(double value)
	{
		value = Math.Clamp(value, 0.0, 1.0);
		// Clearing HoldEnd reverts to the pre-anim base (often 1→flash). Suppress that frame.
		_suppressParkedReveal = true;
		BeginAnimation(ParkedRevealProperty, null);
		((DependencyObject)this).SetValue(ParkedRevealProperty, (object)value);
		_suppressParkedReveal = false;
		ApplyParkedReveal(value);
	}

	private void ApplyParkedReveal(double p)
	{
		p = Math.Clamp(p, 0.0, 1.0);
		double width = _parkedChipTarget * p;
		ParkedHost.Width = width;
		ParkedDivider.Width = ParkedDividerWidth * p;
		ParkedDivider.Margin = new Thickness(0.0);
		double opacity = Math.Clamp(p * 2.0, 0.0, 1.0);
		ParkedHost.Opacity = opacity;
		ParkedDivider.Opacity = opacity;
		// During layout motion the frame owns shell width — don't fight it.
		if (_lyricsSequenceBusy || LayoutMotionBusy)
		{
			return;
		}
		if (_viewModel.IsLyricsMode)
		{
			PushTaskbarShellWidth(_viewModel.LyricsPrimaryShellWidth + LyricsRailWidthDip * _lyricsRailReveal);
		}
		else
		{
			// v0.2.0: trim = pause(28) + optional play/play extra(32)
			double trim = MediaViewModel.PausePlayTrim + (_playPlayOpen ? MediaViewModel.PlayPlayExtraTrim : 0.0);
			double desiredWidgetWidthDip = MediaViewModel.SoloWidgetWidth
				+ p * (_parkedChipTarget + MediaViewModel.PausePlayDividerChrome - trim);
			PushTaskbarShellWidth(desiredWidgetWidthDip);
		}
	}

	private void SnapChipVolumeHosts()
	{
		for (int i = 0; i < ParkedList.Items.Count; i++)
		{
			DependencyObject val = ParkedList.ItemContainerGenerator.ContainerFromIndex(i);
			if (val != null && ParkedList.Items[i] is SideSessionViewModel sideSessionViewModel)
			{
				if (FindDescendantByName(val, "ChipVolumeHost") is FrameworkElement frameworkElement)
				{
					frameworkElement.BeginAnimation(FrameworkElement.WidthProperty, null);
					frameworkElement.Width = (sideSessionViewModel.IsVolumeEditorOpen ? 64.0 : 14.0);
				}
				SnapCompactPauseVolumeChrome(val, sideSessionViewModel.IsVolumeEditorOpen && !sideSessionViewModel.ShowExpandedMeta);
				ApplyChipVolumeOpen(val, sideSessionViewModel.IsVolumeEditorOpen, animate: false);
				SnapChipCollapseHost(val, "ChipTimeTextHost", "ChipTimeText", sideSessionViewModel.IsVolumeEditorOpen);
			}
		}
	}

	private void AnimateCompactPauseVolume(SideSessionViewModel side)
	{
		for (int i = 0; i < ParkedList.Items.Count; i++)
		{
			if (ParkedList.Items[i] != side)
			{
				continue;
			}
			DependencyObject val = ParkedList.ItemContainerGenerator.ContainerFromIndex(i);
			if (val != null)
			{
				bool open = side.IsVolumeEditorOpen;
				TimeSpan timeSpan = TimeSpan.FromMilliseconds(260.0);
				CubicEase cubicEase = new CubicEase
				{
					EasingMode = (open ? EasingMode.EaseOut : EasingMode.EaseIn)
				};
				int animId = ++_volumeChromeAnimId;
				// Pin host width for the whole morph. Right-aligned parked chip keeps the
				// divider edge fixed; balanced width deltas keep the speaker (left) still.
				// Instant margin snaps used to shift the speaker on open only.
				double pinnedHost = _parkedChipTarget > 1.0
					? _parkedChipTarget
					: Math.Max(1.0, ParkedHost.ActualWidth);
				ParkedHost.BeginAnimation(FrameworkElement.WidthProperty, null);
				ParkedHost.Width = pinnedHost;

				if (FindDescendantByName(val, "ChipVolumeHost") is FrameworkElement volumeHost)
				{
					double from = volumeHost.ActualWidth > 0.5
						? volumeHost.ActualWidth
						: (open ? ChipVolumeClosedWidth : ChipVolumeOpenWidth);
					AnimateChromeWidth(
						volumeHost,
						ChipVolumeOpenWidth,
						collapse: !open,
						restoreNaN: false,
						animId,
						timeSpan,
						cubicEase,
						ChipVolumeClosedWidth,
						from,
						open ? ChipVolumeOpenWidth : ChipVolumeClosedWidth);
				}
				if (FindDescendantByName(val, "ChipCompactVolumeSlider") is FrameworkElement slider)
				{
					double opacityFrom = open
						? 0.0
						: (slider.Opacity > 0.05 ? slider.Opacity : 1.0);
					slider.BeginAnimation(UIElement.OpacityProperty, null);
					slider.Opacity = opacityFrom;
					slider.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
					{
						From = opacityFrom,
						To = open ? 1.0 : 0.0,
						Duration = timeSpan,
						EasingFunction = cubicEase,
						FillBehavior = FillBehavior.HoldEnd
					});
					slider.IsHitTestVisible = open;
				}
				if (FindDescendantByName(val, "ChipCompactArtButton") is FrameworkElement artButton)
				{
					artButton.BeginAnimation(FrameworkElement.WidthProperty, null);
					artButton.Width = 28.0;
				}
				if (FindDescendantByName(val, "ChipCompactArtClip") is FrameworkElement artClip)
				{
					AnimateChromeWidth(artClip, 28.0, collapse: open, restoreNaN: false, animId, timeSpan, cubicEase);
				}
				if (FindDescendantByName(val, "ChipCompactNextButton") is FrameworkElement nextButton)
				{
					nextButton.IsHitTestVisible = !open;
					AnimateChromeWidth(nextButton, 12.0, collapse: open, restoreNaN: false, animId, timeSpan, cubicEase);
					AnimateChromeThickness(
						nextButton,
						open ? new Thickness(7.0, 0.0, 0.0, 0.0) : new Thickness(0.0),
						open ? new Thickness(0.0) : new Thickness(7.0, 0.0, 0.0, 0.0),
						animId,
						timeSpan,
						cubicEase);
				}
				if (FindDescendantByName(val, "ChipCompactPrevButton") is FrameworkElement prevButton)
				{
					AnimateChromeThickness(
						prevButton,
						open ? new Thickness(0.0, 0.0, 7.0, 0.0) : new Thickness(0.0, 0.0, 4.0, 0.0),
						open ? new Thickness(0.0, 0.0, 4.0, 0.0) : new Thickness(0.0, 0.0, 7.0, 0.0),
						animId,
						timeSpan,
						cubicEase);
				}
			}
			break;
		}
	}

	private void AnimateChromeThickness(
		FrameworkElement element,
		Thickness from,
		Thickness to,
		int animId,
		Duration duration,
		IEasingFunction ease)
	{
		element.BeginAnimation(FrameworkElement.MarginProperty, null);
		element.Margin = from;
		if (from == to)
		{
			return;
		}
		ThicknessAnimation anim = new ThicknessAnimation
		{
			From = from,
			To = to,
			Duration = duration,
			EasingFunction = ease,
			FillBehavior = FillBehavior.HoldEnd
		};
		anim.Completed += (_, _) =>
		{
			if (animId != _volumeChromeAnimId)
			{
				return;
			}
			element.BeginAnimation(FrameworkElement.MarginProperty, null);
			element.Margin = to;
		};
		element.BeginAnimation(FrameworkElement.MarginProperty, anim);
	}

	private static void SnapCompactPauseVolumeChrome(DependencyObject container, bool collapsed)
	{
		if (FindDescendantByName(container, "ChipCompactVolumeSlider") is FrameworkElement frameworkElement)
		{
			frameworkElement.BeginAnimation(UIElement.OpacityProperty, null);
			frameworkElement.Opacity = (collapsed ? 1 : 0);
			frameworkElement.IsHitTestVisible = collapsed;
		}
		if (FindDescendantByName(container, "ChipCompactArtButton") is FrameworkElement frameworkElement2)
		{
			frameworkElement2.BeginAnimation(FrameworkElement.WidthProperty, null);
			frameworkElement2.Width = 28.0;
		}
		if (FindDescendantByName(container, "ChipCompactArtClip") is FrameworkElement frameworkElement3)
		{
			frameworkElement3.BeginAnimation(FrameworkElement.WidthProperty, null);
			frameworkElement3.Width = (collapsed ? 0.0 : 28.0);
		}
		if (FindDescendantByName(container, "ChipCompactNextButton") is FrameworkElement frameworkElement4)
		{
			frameworkElement4.BeginAnimation(FrameworkElement.WidthProperty, null);
			frameworkElement4.BeginAnimation(FrameworkElement.MarginProperty, null);
			frameworkElement4.Width = ((!collapsed) ? 12 : 0);
			frameworkElement4.Margin = (collapsed ? new Thickness(0.0) : new Thickness(7.0, 0.0, 0.0, 0.0));
			frameworkElement4.IsHitTestVisible = !collapsed;
		}
		if (FindDescendantByName(container, "ChipCompactPrevButton") is FrameworkElement frameworkElement5)
		{
			frameworkElement5.BeginAnimation(FrameworkElement.MarginProperty, null);
			frameworkElement5.Margin = (collapsed ? new Thickness(0.0, 0.0, 4.0, 0.0) : new Thickness(0.0, 0.0, 7.0, 0.0));
		}
	}

	private static void SnapChipCollapseHost(DependencyObject container, string hostName, string textName, bool collapsed)
	{
		if (FindDescendantByName(container, hostName) is FrameworkElement frameworkElement)
		{
			frameworkElement.BeginAnimation(FrameworkElement.WidthProperty, null);
			frameworkElement.Width = (collapsed ? 0.0 : double.NaN);
			if (FindDescendantByName(container, textName) is FrameworkElement frameworkElement2)
			{
				frameworkElement2.BeginAnimation(UIElement.OpacityProperty, null);
				frameworkElement2.Opacity = ((!collapsed) ? 1 : 0);
			}
		}
	}

	private double MeasureParkedListWidth()
	{
		//IL_0019: Unknown result type (might be due to invalid IL or missing references)
		//IL_002a: Unknown result type (might be due to invalid IL or missing references)
		//IL_002f: Unknown result type (might be due to invalid IL or missing references)
		ParkedList.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
		Size desiredSize = ParkedList.DesiredSize;
		double num = desiredSize.Width;
		if (num < 1.0)
		{
			num = ParkedList.ActualWidth;
		}
		return num;
	}

	private static DependencyObject? FindDescendantByName(DependencyObject root, string name)
	{
		if (root is FrameworkElement frameworkElement && frameworkElement.Name == name)
		{
			return root;
		}
		int childrenCount = VisualTreeHelper.GetChildrenCount(root);
		for (int i = 0; i < childrenCount; i++)
		{
			DependencyObject child = VisualTreeHelper.GetChild(root, i);
			DependencyObject val = FindDescendantByName(child, name);
			if (val != null)
			{
				return val;
			}
		}
		return null;
	}

	private void AnimateVolumeEditor(bool open)
	{
		TimeSpan timeSpan = TimeSpan.FromMilliseconds(260.0);
		CubicEase cubicEase = new CubicEase
		{
			EasingMode = (open ? EasingMode.EaseOut : EasingMode.EaseIn)
		};
		int animId = ++_volumeEditorAnimId;
		// Capture BEFORE clearing HoldEnd — otherwise Width snaps back to the XAML
		// base (16) and close animates 16→16 (slider just vanishes).
		double widthFrom = VolumeHost.ActualWidth > 0.5
			? VolumeHost.ActualWidth
			: (open ? 16.0 : 74.0);
		double opacityFrom = open
			? 0.0
			: (VolumeSlider.Opacity > 0.05 ? VolumeSlider.Opacity : 1.0);
		double widthTo = open ? 74.0 : 16.0;
		VolumeHost.BeginAnimation(FrameworkElement.WidthProperty, null);
		VolumeHost.Width = widthFrom;
		DoubleAnimation widthAnim = new DoubleAnimation
		{
			From = widthFrom,
			To = widthTo,
			Duration = timeSpan,
			EasingFunction = cubicEase,
			FillBehavior = FillBehavior.HoldEnd
		};
		widthAnim.Completed += (_, _) =>
		{
			if (animId != _volumeEditorAnimId)
			{
				return;
			}
			VolumeHost.BeginAnimation(FrameworkElement.WidthProperty, null);
			VolumeHost.Width = widthTo;
			VolumeSlider.BeginAnimation(UIElement.OpacityProperty, null);
			VolumeSlider.Opacity = open ? 1.0 : 0.0;
			_volumeEditorAnimId = 0;
		};
		VolumeHost.BeginAnimation(FrameworkElement.WidthProperty, widthAnim);
		VolumeSlider.BeginAnimation(UIElement.OpacityProperty, null);
		VolumeSlider.Opacity = opacityFrom;
		VolumeSlider.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
		{
			From = opacityFrom,
			To = (open ? 1.0 : 0.0),
			Duration = timeSpan,
			EasingFunction = cubicEase,
			FillBehavior = FillBehavior.HoldEnd
		});
		VolumeSlider.IsHitTestVisible = open;
		VolumeButton.BeginAnimation(FrameworkElement.WidthProperty, null);
		VolumeButton.Width = 16.0;
		VolumeButton.BeginAnimation(UIElement.OpacityProperty, null);
		VolumeButton.Opacity = 1.0;
		VolumeButton.IsHitTestVisible = true;
		SnapPausePlayVolumeChrome(collapsed: false);
		AnimateSourceNameForVolume(open, timeSpan, cubicEase);
		AnimateTimeTextForVolume(open, timeSpan, cubicEase);
	}

	private void AnimatePausePlayVolumeSteal(bool open, Duration duration, IEasingFunction ease)
	{
		int animId = ++_volumeChromeAnimId;
		_pausePlayVolumeChromeCollapsed = open;
		PrimaryArtHost.BeginAnimation(FrameworkElement.WidthProperty, null);
		PrimaryArtHost.Width = 28.0;
		PrimaryArtHost.BeginAnimation(UIElement.OpacityProperty, null);
		PrimaryArtHost.Opacity = 1.0;
		AnimateChromeWidth(PrimaryArtClip, 28.0, open, restoreNaN: false, animId, duration, ease);
		PlayPauseTransportButton.BeginAnimation(FrameworkElement.WidthProperty, null);
		((DependencyObject)PlayPauseTransportButton).ClearValue(FrameworkElement.WidthProperty);
		NextTransportButton.BeginAnimation(FrameworkElement.WidthProperty, null);
		((DependencyObject)NextTransportButton).ClearValue(FrameworkElement.WidthProperty);
		AnimateChromeWidth(PlayPauseTransportClip, 30.0, open, restoreNaN: true, animId, duration, ease);
		AnimateChromeWidth(NextTransportClip, 16.0, open, restoreNaN: true, animId, duration, ease);
		PlayPauseTransportButton.IsHitTestVisible = !open;
		NextTransportButton.IsHitTestVisible = !open;
	}

	private void SnapPausePlayVolumeChrome(bool collapsed)
	{
		_volumeChromeAnimId++;
		_pausePlayVolumeChromeCollapsed = collapsed;
		PrimaryArtClip.BeginAnimation(FrameworkElement.WidthProperty, null);
		PrimaryArtClip.Width = (collapsed ? 0.0 : 28.0);
		PrimaryArtHost.BeginAnimation(FrameworkElement.WidthProperty, null);
		PrimaryArtHost.Width = 28.0;
		PrimaryArtHost.BeginAnimation(UIElement.OpacityProperty, null);
		PrimaryArtHost.Opacity = 1.0;
		PlayPauseTransportButton.BeginAnimation(FrameworkElement.WidthProperty, null);
		((DependencyObject)PlayPauseTransportButton).ClearValue(FrameworkElement.WidthProperty);
		NextTransportButton.BeginAnimation(FrameworkElement.WidthProperty, null);
		((DependencyObject)NextTransportButton).ClearValue(FrameworkElement.WidthProperty);
		PlayPauseTransportClip.BeginAnimation(FrameworkElement.WidthProperty, null);
		NextTransportClip.BeginAnimation(FrameworkElement.WidthProperty, null);
		if (collapsed)
		{
			PlayPauseTransportClip.Width = 0.0;
			NextTransportClip.Width = 0.0;
		}
		else
		{
			PlayPauseTransportClip.Width = double.NaN;
			NextTransportClip.Width = double.NaN;
		}
		PlayPauseTransportButton.IsHitTestVisible = !collapsed;
		NextTransportButton.IsHitTestVisible = !collapsed;
	}

	private void AnimateChromeWidth(FrameworkElement element, double fullWidth, bool collapse, bool restoreNaN, int animId, Duration duration, IEasingFunction ease, double closedWidth = 0.0, double? fromOverride = null, double? toOverride = null)
	{
		double num = element.ActualWidth;
		if (!double.IsNaN(element.Width) && element.Width >= 0.0 && element.Width < 500.0)
		{
			num = element.Width;
		}
		double num2;
		if (fromOverride.HasValue)
		{
			double valueOrDefault = fromOverride.GetValueOrDefault();
			if (true)
			{
				num2 = valueOrDefault;
				goto IL_0106;
			}
		}
		if (collapse)
		{
			num2 = ((num > 0.5) ? num : fullWidth);
		}
		else
		{
			num2 = ((num > 0.5) ? Math.Min(num, fullWidth) : closedWidth);
		}
		goto IL_0106;
		IL_0106:
		double num3 = toOverride ?? (collapse ? closedWidth : fullWidth);
		element.BeginAnimation(FrameworkElement.WidthProperty, null);
		element.Width = num2;
		if (Math.Abs(num3 - num2) < 0.5)
		{
			FrameworkElement frameworkElement = element;
			double width;
			if (collapse)
			{
				width = closedWidth;
			}
			else
			{
				width = (restoreNaN ? double.NaN : fullWidth);
			}
			frameworkElement.Width = width;
			return;
		}
		DoubleAnimation doubleAnimation = new DoubleAnimation
		{
			From = num2,
			To = num3,
			Duration = duration,
			EasingFunction = ease,
			FillBehavior = FillBehavior.HoldEnd
		};
		doubleAnimation.Completed += (object? _, EventArgs _) =>
		{
			if (animId == _volumeChromeAnimId)
			{
				element.BeginAnimation(FrameworkElement.WidthProperty, null);
				FrameworkElement frameworkElement2 = element;
				double width2 = (collapse ? closedWidth : (restoreNaN ? double.NaN : fullWidth));
				frameworkElement2.Width = width2;
			}
		};
		element.BeginAnimation(FrameworkElement.WidthProperty, doubleAnimation);
	}

	private void AnimateSourceNameForVolume(bool volumeOpen, Duration duration, IEasingFunction ease)
	{
		// Pair/lyrics already keep the name collapsed; solo shares that slot with the slider.
		if (_viewModel.ShowPairAppIcon)
		{
			if (volumeOpen)
			{
				_pairNameCollapsed = true;
			}
			return;
		}
		AnimateSourceNameWidth(volumeOpen, animate: true, duration, ease);
		_pairNameCollapsed = volumeOpen;
	}

	private void AnimateTimeTextForVolume(bool volumeOpen, Duration duration, IEasingFunction ease)
	{
		//IL_002d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0047: Unknown result type (might be due to invalid IL or missing references)
		//IL_004c: Unknown result type (might be due to invalid IL or missing references)
		TimeText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
		Size desiredSize = TimeText.DesiredSize;
		double num = Math.Max(1.0, Math.Ceiling(desiredSize.Width + TimeText.Margin.Left + TimeText.Margin.Right));
		double width = TimeTextHost.Width;
		if (volumeOpen && !double.IsNaN(width) && width < 0.5 && TimeTextHost.ActualWidth < 0.5)
		{
			TimeTextHost.BeginAnimation(FrameworkElement.WidthProperty, null);
			TimeTextHost.Width = 0.0;
			TimeText.BeginAnimation(UIElement.OpacityProperty, null);
			TimeText.Opacity = 0.0;
		}
		else
		{
			if (!volumeOpen && double.IsNaN(width) && TimeTextHost.ActualWidth > 0.5 && TimeText.Opacity > 0.95)
			{
				return;
			}
			double num2;
			if (TimeTextHost.ActualWidth > 0.5)
			{
				num2 = TimeTextHost.ActualWidth;
			}
			else if (!double.IsNaN(width) && width >= 0.0)
			{
				num2 = width;
			}
			else
			{
				num2 = (volumeOpen ? num : 0.0);
			}
			double num3 = (volumeOpen ? 0.0 : num);
			double num4 = TimeText.Opacity;
			if (double.IsNaN(num4))
			{
				num4 = (volumeOpen ? 1 : 0);
			}
			int opacityTo = ((!volumeOpen) ? 1 : 0);
			if (Math.Abs(num3 - num2) < 0.5 && Math.Abs((double)opacityTo - num4) < 0.02)
			{
				TimeTextHost.BeginAnimation(FrameworkElement.WidthProperty, null);
				TimeTextHost.Width = (volumeOpen ? 0.0 : double.NaN);
				TimeText.BeginAnimation(UIElement.OpacityProperty, null);
				TimeText.Opacity = opacityTo;
				return;
			}
			TimeTextHost.BeginAnimation(FrameworkElement.WidthProperty, null);
			TimeTextHost.Width = num2;
			TimeText.BeginAnimation(UIElement.OpacityProperty, null);
			TimeText.Opacity = num4;
			DoubleAnimation doubleAnimation = new DoubleAnimation
			{
				From = num2,
				To = num3,
				Duration = duration,
				EasingFunction = ease,
				FillBehavior = FillBehavior.HoldEnd
			};
			doubleAnimation.Completed += (object? _, EventArgs _) =>
			{
				TimeTextHost.BeginAnimation(FrameworkElement.WidthProperty, null);
				TimeTextHost.Width = (volumeOpen ? 0.0 : double.NaN);
				TimeText.BeginAnimation(UIElement.OpacityProperty, null);
				TimeText.Opacity = opacityTo;
			};
			TimeTextHost.BeginAnimation(FrameworkElement.WidthProperty, doubleAnimation);
			TimeText.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
			{
				From = num4,
				To = opacityTo,
				Duration = duration,
				EasingFunction = ease,
				FillBehavior = FillBehavior.HoldEnd
			});
		}
	}

	private void AnimateSourceNameForPair(bool pair, bool animate, int? phaseDurationMs = null, int beginMs = 0)
	{
		// Never expand the source name while the volume slider is open — they share the same slot.
		if (_viewModel.IsVolumeEditorOpen && !pair)
		{
			return;
		}
		if ((pair == _pairNameCollapsed) & animate)
		{
			return;
		}
		TimeSpan timeSpan = TimeSpan.FromMilliseconds(phaseDurationMs ?? 520);
		CubicEase ease = new CubicEase
		{
			// Collapse: EaseIn. Expand (show app name): EaseOut so it doesn't feel late.
			EasingMode = pair ? EasingMode.EaseIn : EasingMode.EaseOut
		};
		AnimateSourceNameWidth(pair, animate, timeSpan, ease, TimeSpan.FromMilliseconds(Math.Max(0, beginMs)));
		_pairNameCollapsed = pair;
	}

	private void AnimateSourceNameWidth(bool collapse, bool animate, Duration duration, IEasingFunction ease, TimeSpan? beginTime = null)
	{
		//IL_002d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0047: Unknown result type (might be due to invalid IL or missing references)
		//IL_004c: Unknown result type (might be due to invalid IL or missing references)
		SourceText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
		Size desiredSize = SourceText.DesiredSize;
		double num = Math.Max(1.0, Math.Ceiling(desiredSize.Width + SourceText.Margin.Left));
		double width = SourceNameHost.Width;
		if (collapse && !double.IsNaN(width) && width < 0.5 && SourceNameHost.ActualWidth < 0.5)
		{
			SourceNameHost.BeginAnimation(FrameworkElement.WidthProperty, null);
			SourceNameHost.Width = 0.0;
		}
		else
		{
			if (!collapse && double.IsNaN(width) && SourceNameHost.ActualWidth > 0.5)
			{
				return;
			}
			double num2;
			if (SourceNameHost.ActualWidth > 0.5)
			{
				num2 = SourceNameHost.ActualWidth;
			}
			else if (!double.IsNaN(width) && width >= 0.0)
			{
				num2 = width;
			}
			else
			{
				num2 = (collapse ? num : 0.0);
			}
			double num3 = (collapse ? 0.0 : num);
			if (!animate || Math.Abs(num3 - num2) < 0.5)
			{
				SourceNameHost.BeginAnimation(FrameworkElement.WidthProperty, null);
				SourceNameHost.Width = (collapse ? 0.0 : double.NaN);
				SourceText.Opacity = 1.0;
				return;
			}
			SourceNameHost.BeginAnimation(FrameworkElement.WidthProperty, null);
			SourceNameHost.Width = num2;
			DoubleAnimation doubleAnimation = new DoubleAnimation
			{
				From = num2,
				To = num3,
				Duration = duration,
				BeginTime = (beginTime ?? TimeSpan.Zero),
				EasingFunction = ease,
				FillBehavior = FillBehavior.HoldEnd
			};
			doubleAnimation.Completed += (object? _, EventArgs _) =>
			{
				double end = collapse ? 0.0 : num;
				// Write end as local value, then detach HoldEnd (clear alone would flash `from`).
				SourceNameHost.Width = end;
				SourceNameHost.BeginAnimation(FrameworkElement.WidthProperty, null);
				SourceNameHost.Width = collapse ? 0.0 : double.NaN;
			};
			SourceNameHost.BeginAnimation(FrameworkElement.WidthProperty, doubleAnimation);
		}
	}

	private void ApplyWidgetReveal(double p, bool showing)
	{
		p = Math.Clamp(p, 0.0, 1.0);
		if (_taskbarHost != null)
		{
			_taskbarHost.RevealFraction = p;
		}
		WidgetRoot.Opacity = 1.0;
		_widgetShift.X = (1.0 - p) * 10.0;
		WidgetContent.Opacity = 1.0;
		DismissIcon.Opacity = 0.0;
	}

	private void OnParkedDividerClick(object sender, MouseButtonEventArgs e)
	{
		if (_layoutReady && !LayoutMotionBusy && _viewModel.ShowParkedRail)
		{
			e.Handled = true;
			_viewModel.SwapPrimaryAndSide();
		}
	}

	private async void OnLyricsSourceRestarting(object? sender, EventArgs e)
	{
		if (!Dispatcher.CheckAccess())
		{
			Dispatcher.Invoke(() => OnLyricsSourceRestarting(sender, e));
			return;
		}
		WidgetState? target = _viewModel.PendingLyricsSourceState;
		if (target == null)
		{
			return;
		}
		if (!_layoutReady || !_widgetShown || WidgetRoot.ActualWidth < 1.0)
		{
			_viewModel.CommitLyricsSourceRestart();
			SettleColdStartLayout();
			return;
		}
		await RequestTransitionStateAsync(target, TransitionIntent.LyricsSourceRestart);
	}


	private void OnPlayPlayDemoting(object? sender, PlayPlayDemoteEventArgs e)
	{
		WidgetState? target = _viewModel.PendingDemoteState;
		if (target == null)
		{
			return;
		}
		// Commit roles immediately so a coalesced StateChanged cannot leave Hold content
		// (playing on left, paused sticky primary on right) stuck for the next refresh cycle.
		_viewModel.CommitDemoteLayout();
		_playPlayOpen = false;
		if (!_layoutReady || !_widgetShown || WidgetRoot.ActualWidth < 1.0)
		{
			_viewModel.EndDemoteCommitNotify();
			SettleColdStartLayout();
			return;
		}
		_ = RequestTransitionStateAsync(target, TransitionIntent.Demote);
	}

	private void StopTransientLayoutClocks()
	{
		_playPlayClock?.Cancel();
		_playPlayClock = null;
		_swapClock?.Cancel();
		_swapClock = null;
		_morphAfterClock = false;
		_morphScheduled = false;
		_revealAnimating = false;
		_primarySwapAnimating = false;
		BeginAnimation(ParkedRevealProperty, null);
		ResetSwapVisuals();
		SwapOverlay.Children.Clear();
		WidgetContent.BeginAnimation(UIElement.OpacityProperty, null);
		WidgetContent.Opacity = 1.0;
		WidgetContent.RenderTransform = Transform.Identity;
		WidgetContent.IsHitTestVisible = true;
		RestoreSwapMediaFaces();
	}

	private void RestoreSwapMediaFaces()
	{
		//IL_0040: Unknown result type (might be due to invalid IL or missing references)
		//IL_0122: Unknown result type (might be due to invalid IL or missing references)
		//IL_022a: Unknown result type (might be due to invalid IL or missing references)
		PrimaryArtHost.BeginAnimation(UIElement.OpacityProperty, null);
		PrimaryArtHost.Opacity = 1.0;
		PrimaryArtHost.RenderTransformOrigin = new Point(0.5, 0.5);
		PrimaryArtHost.RenderTransform = _primaryArtShift;
		PrimaryArtHost.Width = 28.0;
		if (!_pausePlayVolumeChromeCollapsed)
		{
			PrimaryArtClip.BeginAnimation(FrameworkElement.WidthProperty, null);
			PrimaryArtClip.Width = 28.0;
		}
		FrameworkElement[] array = new FrameworkElement[5] { TitleMarquee, PrimaryArtistTextHost, PrimaryArtistRow, PrimaryTimeRow, SourceAppIcon };
		foreach (FrameworkElement frameworkElement in array)
		{
			frameworkElement.BeginAnimation(UIElement.OpacityProperty, null);
			frameworkElement.Opacity = 1.0;
			frameworkElement.RenderTransform = Transform.Identity;
			frameworkElement.RenderTransformOrigin = new Point(0.5, 0.5);
		}
		PrimaryMetaHost.RenderTransform = _primaryMetaShift;
		for (int j = 0; j < ParkedList.Items.Count; j++)
		{
			DependencyObject val = ParkedList.ItemContainerGenerator.ContainerFromIndex(j);
			if (val == null)
			{
				continue;
			}
			string[] array2 = new string[7] { "ChipExpandedArt", "ChipTitleRow", "ChipArtistTextHost", "ChipAppIcon", "ChipExpandedPrev", "ChipExpandedNext", "ChipTimeTextHost" };
			foreach (string name in array2)
			{
				if (FindDescendantByName(val, name) is FrameworkElement frameworkElement2)
				{
					frameworkElement2.BeginAnimation(UIElement.OpacityProperty, null);
					frameworkElement2.Opacity = 1.0;
					frameworkElement2.RenderTransform = Transform.Identity;
					frameworkElement2.RenderTransformOrigin = new Point(0.5, 0.5);
				}
			}
		}
	}

	private void OnTrackSkipPreparing(object? sender, TrackSkipEventArgs e)
	{
		//IL_010b: Unknown result type (might be due to invalid IL or missing references)
		//IL_00f2: Unknown result type (might be due to invalid IL or missing references)
		//IL_0110: Unknown result type (might be due to invalid IL or missing references)
		//IL_0144: Unknown result type (might be due to invalid IL or missing references)
		//IL_012b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0149: Unknown result type (might be due to invalid IL or missing references)
		if (!((DispatcherObject)this).Dispatcher.CheckAccess())
		{
			((DispatcherObject)this).Dispatcher.Invoke((Action)(() =>
			{
				OnTrackSkipPreparing(sender, e);
			}));
			return;
		}
		DiscardTrackSkipFaces();
		FinishTrackSkipTimeline();
		if (!_layoutReady || !_widgetShown || WidgetRoot.ActualWidth < 1.0)
		{
			return;
		}
		if (!e.IsPrimary)
		{
			ParkedHost.ClipToBounds = false;
		}
		_trackSkipDirection = e.Direction;
		bool flag = e.Direction >= 0;
		Point ghostOrigin = (flag ? new Point(0.0, 0.5) : new Point(1.0, 0.5));
		Point liveOrigin = (flag ? new Point(1.0, 0.5) : new Point(0.0, 0.5));
		double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
		if (e.IsPrimary)
		{
			PrepCube(PrimaryArtHost);
			PrepSlide(TitleMarquee, PrimaryMetaHost);
			PrepSlide(PrimaryArtistTextHost, PrimaryArtistRow);
			if (_trackSkipFaces.Count == 0)
			{
				PrepSlide(PrimaryArtistRow, PrimaryMetaHost);
			}
		}
		else
		{
			SideSessionViewModel? sideSessionViewModel = _viewModel.SideSessions.FirstOrDefault((SideSessionViewModel s) =>
				string.Equals(s.SessionKey, e.SessionKey, StringComparison.OrdinalIgnoreCase));
			if (sideSessionViewModel != null)
			{
				DependencyObject? val = ParkedList.ItemContainerGenerator.ContainerFromItem(sideSessionViewModel);
				if (val != null)
				{
					FrameworkElement? metaHost = FindDescendantByName(val, "ChipMetaHost") as FrameworkElement;
					bool expanded = sideSessionViewModel.ShowExpandedMeta
						|| sideSessionViewModel.ExpandProgress > 0.5
						|| (metaHost != null && metaHost.ActualWidth > 8.0);
					if (expanded)
					{
						// play+play left chip: same cube art + slide title/artist as primary.
						PrepCube(FindDescendantByName(val, "ChipExpandedArt") as FrameworkElement);
						PrepSlide(FindDescendantByName(val, "ChipTitleRow") as FrameworkElement, metaHost);
						PrepSlide(FindDescendantByName(val, "ChipArtistTextHost") as FrameworkElement, FindDescendantByName(val, "ChipArtistRow") as FrameworkElement);
					}
					else
					{
						PrepCube(FindDescendantByName(val, "ChipCompactArtClip") as FrameworkElement);
					}
				}
			}
		}
		LogTrackSkip($"prepare dir={e.Direction} primary={e.IsPrimary} key={e.SessionKey ?? "-"} faces={_trackSkipFaces.Count}");
		void EnsureClipParent(FrameworkElement? parent)
		{
			if (parent != null && !parent.ClipToBounds)
			{
				parent.ClipToBounds = true;
				_trackSkipClipParents.Add(parent);
			}
		}
		void PrepCube(FrameworkElement? live)
		{
			//IL_00a2: Unknown result type (might be due to invalid IL or missing references)
			//IL_00e9: Unknown result type (might be due to invalid IL or missing references)
			//IL_00f9: Unknown result type (might be due to invalid IL or missing references)
			//IL_00fe: Unknown result type (might be due to invalid IL or missing references)
			//IL_0156: Unknown result type (might be due to invalid IL or missing references)
			if (live != null && !(live.ActualWidth < 1.0) && !(live.ActualHeight < 1.0))
			{
				live.UpdateLayout();
				BitmapSource bitmapSource = Snapshot(live, pixelsPerDip);
				if (bitmapSource != null)
				{
					ScaleTransform scaleTransform = new ScaleTransform(1.0, 1.0);
					Image image = new Image
					{
						Source = bitmapSource,
						Width = live.ActualWidth,
						Height = live.ActualHeight,
						Stretch = Stretch.Fill,
						RenderTransformOrigin = ghostOrigin,
						RenderTransform = scaleTransform,
						ClipToBounds = true,
						IsHitTestVisible = false,
						Opacity = 0.0
					};
					Point val2 = live.TranslatePoint(new Point(0.0, 0.0), SwapOverlay);
					Canvas.SetLeft(image, val2.X);
					Canvas.SetTop(image, val2.Y);
					Panel.SetZIndex(image, 50);
					SwapOverlay.Children.Add(image);
					ScaleTransform scaleTransform2 = new ScaleTransform(1.0, 1.0);
					live.RenderTransformOrigin = liveOrigin;
					live.RenderTransform = scaleTransform2;
					live.ClipToBounds = true;
					_swapLiveFaces.Add(live);
					_trackSkipFaces.Add((image, scaleTransform, live, scaleTransform2, TrackSkipFaceKind.Cube, live.ActualWidth));
				}
			}
		}
		void PrepSlide(FrameworkElement? live, FrameworkElement? clipParent = null)
		{
			//IL_0111: Unknown result type (might be due to invalid IL or missing references)
			//IL_0121: Unknown result type (might be due to invalid IL or missing references)
			//IL_0126: Unknown result type (might be due to invalid IL or missing references)
			//IL_017e: Unknown result type (might be due to invalid IL or missing references)
			if (live != null && !(live.ActualWidth < 1.0) && !(live.ActualHeight < 1.0))
			{
				live.UpdateLayout();
				BitmapSource bitmapSource = Snapshot(live, pixelsPerDip);
				if (bitmapSource != null)
				{
					EnsureClipParent(clipParent ?? (live.Parent as FrameworkElement));
					TranslateTransform translateTransform = new TranslateTransform();
					Image child = new Image
					{
						Source = bitmapSource,
						Width = live.ActualWidth,
						Height = live.ActualHeight,
						Stretch = Stretch.Fill,
						RenderTransform = translateTransform,
						IsHitTestVisible = false
					};
					Border border = new Border
					{
						Width = live.ActualWidth,
						Height = live.ActualHeight,
						ClipToBounds = true,
						IsHitTestVisible = false,
						Opacity = 0.0,
						Child = child
					};
					Point val2 = live.TranslatePoint(new Point(0.0, 0.0), SwapOverlay);
					Canvas.SetLeft(border, val2.X);
					Canvas.SetTop(border, val2.Y);
					Panel.SetZIndex(border, 50);
					SwapOverlay.Children.Add(border);
					TranslateTransform translateTransform2 = new TranslateTransform();
					live.RenderTransformOrigin = new Point(0.5, 0.5);
					live.RenderTransform = translateTransform2;
					_swapLiveFaces.Add(live);
					_trackSkipFaces.Add((border, translateTransform, live, translateTransform2, TrackSkipFaceKind.Slide, live.ActualWidth));
				}
			}
		}
	}

	private void OnTrackSkipping(object? sender, TrackSkipEventArgs e)
	{
		//IL_02a5: Unknown result type (might be due to invalid IL or missing references)
		//IL_02aa: Unknown result type (might be due to invalid IL or missing references)
		//IL_02c4: Expected Obj, but got Unknown
		if (!((DispatcherObject)this).Dispatcher.CheckAccess())
		{
			((DispatcherObject)this).Dispatcher.Invoke((Action)(() =>
			{
				OnTrackSkipping(sender, e);
			}));
			return;
		}
		if (_trackSkipFaces.Count == 0)
		{
			OnTrackSkipPreparing(sender, e);
		}
		if (_trackSkipFaces.Count == 0 || _primarySwapAnimating)
		{
			LogTrackSkip($"commit abort faces={_trackSkipFaces.Count} swapping={_primarySwapAnimating}");
			DiscardTrackSkipFaces();
			return;
		}
		_primarySwapAnimating = true;
		bool flag = e.Direction >= 0;
		foreach (var trackSkipFace in _trackSkipFaces)
		{
			FrameworkElement item = trackSkipFace.GhostRoot;
			Transform item2 = trackSkipFace.GhostTransform;
			FrameworkElement item3 = trackSkipFace.Live;
			Transform item4 = trackSkipFace.LiveTransform;
			TrackSkipFaceKind item5 = trackSkipFace.Kind;
			double item6 = trackSkipFace.Width;
			item.Opacity = 1.0;
			item3.Opacity = 1.0;
			if (item5 == TrackSkipFaceKind.Cube && item2 is ScaleTransform scaleTransform && item4 is ScaleTransform scaleTransform2)
			{
				scaleTransform.ScaleX = 1.0;
				scaleTransform2.ScaleX = 0.0;
			}
			else if (item5 == TrackSkipFaceKind.Slide && item2 is TranslateTransform translateTransform && item4 is TranslateTransform translateTransform2)
			{
				translateTransform.X = 0.0;
				translateTransform2.X = (flag ? item6 : (0.0 - item6));
			}
		}
		ArmTrackSkipTimeline(e);
		LogTrackSkip($"commit dir={e.Direction} faces={_trackSkipFaces.Count}");
		StopTrackSkipTimer();
		_trackSkipAnimStart = DateTime.UtcNow;
		_trackSkipTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(16.0)
		};
		_trackSkipTimer.Tick += OnTrackSkipTimerTick;
		_trackSkipTimer.Start();
	}

	private void ArmTrackSkipTimeline(TrackSkipEventArgs e)
	{
		//IL_022e: Unknown result type (might be due to invalid IL or missing references)
		ClearTrackSkipTimelineState();
		_trackSkipTimelineSessionKey = e.SessionKey;
		ProgressBar progressBar = null;
		FrameworkElement frameworkElement = null;
		TextBlock textBlock = null;
		FrameworkElement frameworkElement2 = null;
		if (e.IsPrimary)
		{
			progressBar = ProgressBar;
			frameworkElement = TimeTextHost;
			textBlock = TimeText;
			frameworkElement2 = PrimaryTimeRow;
		}
		else
		{
			SideSessionViewModel sideSessionViewModel = _viewModel.SideSessions.FirstOrDefault((SideSessionViewModel s) => string.Equals(s.SessionKey, e.SessionKey, StringComparison.Ordinal));
			if (sideSessionViewModel == null || (!sideSessionViewModel.ShowExpandedMeta && !(sideSessionViewModel.ExpandProgress > 0.5)))
			{
				return;
			}
			DependencyObject val = ParkedList.ItemContainerGenerator.ContainerFromItem(sideSessionViewModel);
			if (val == null)
			{
				return;
			}
			progressBar = FindDescendantByName(val, "ChipProgressBar") as ProgressBar;
			frameworkElement = FindDescendantByName(val, "ChipTimeTextHost") as FrameworkElement;
			textBlock = FindDescendantByName(val, "ChipTimeText") as TextBlock;
			frameworkElement2 = FindDescendantByName(val, "ChipTimeRow") as FrameworkElement;
		}
		if (progressBar == null || frameworkElement == null || textBlock == null)
		{
			return;
		}
		double num = Math.Clamp(progressBar.Value, 0.0, 1.0);
		string text = textBlock.Text ?? string.Empty;
		double num2 = Math.Max(frameworkElement.ActualWidth, 1.0);
		double trackSkipSlashWidth = Math.Max(MeasureTimeStringWidth(textBlock, "/"), 8.0);
		double trackSkipRowWidth = Math.Max(frameworkElement2?.ActualWidth ?? (num2 + progressBar.ActualWidth), num2 + progressBar.ActualWidth);
		double num3 = num * Math.Max(progressBar.ActualWidth, 1.0);
		BindingOperations.ClearBinding((DependencyObject)(object)progressBar, RangeBase.ValueProperty);
		progressBar.BeginAnimation(RangeBase.ValueProperty, null);
		progressBar.Value = num;
		BindingOperations.ClearBinding((DependencyObject)(object)textBlock, TextBlock.TextProperty);
		frameworkElement.BeginAnimation(FrameworkElement.WidthProperty, null);
		frameworkElement.Width = num2;
		frameworkElement.RenderTransformOrigin = new Point(1.0, 0.5);
		textBlock.HorizontalAlignment = HorizontalAlignment.Right;
		textBlock.Text = text;
		_swapLiveFaces.Add(frameworkElement);
		_trackSkipProgressBar = progressBar;
		_trackSkipTimeHost = frameworkElement;
		_trackSkipTimeText = textBlock;
		_trackSkipTimeFrom = text;
		_trackSkipTimeTo = text;
		_trackSkipTimeWidthFrom = num2;
		_trackSkipTimeWidthTo = num2;
		_trackSkipSlashWidth = trackSkipSlashWidth;
		_trackSkipRowWidth = trackSkipRowWidth;
		_trackSkipOrangeFromPx = num3;
		_trackSkipOrangeToPx = num3;
		_trackSkipTimelineActive = true;
		((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)(Action)(() =>
		{
			if (_trackSkipTimelineActive && _primarySwapAnimating)
			{
				if (e.IsPrimary)
				{
					_trackSkipTimeTo = _viewModel.TimeText ?? _trackSkipTimeFrom;
					double num4 = Math.Clamp(_viewModel.Progress, 0.0, 1.0);
					_trackSkipTimeWidthTo = MeasureTimeStringWidth(TimeText, _trackSkipTimeTo);
					_trackSkipOrangeToPx = num4 * Math.Max(_trackSkipRowWidth - _trackSkipTimeWidthTo, 1.0);
				}
				else
				{
					SideSessionViewModel sideSessionViewModel2 = _viewModel.SideSessions.FirstOrDefault((SideSessionViewModel s) => string.Equals(s.SessionKey, _trackSkipTimelineSessionKey, StringComparison.Ordinal));
					if (sideSessionViewModel2 == null || _trackSkipTimeText == null)
					{
						return;
					}
					_trackSkipTimeTo = sideSessionViewModel2.TimeText ?? _trackSkipTimeFrom;
					double num5 = Math.Clamp(sideSessionViewModel2.Progress, 0.0, 1.0);
					_trackSkipTimeWidthTo = MeasureTimeStringWidth(_trackSkipTimeText, _trackSkipTimeTo);
					_trackSkipOrangeToPx = num5 * Math.Max(_trackSkipRowWidth - _trackSkipTimeWidthTo, 1.0);
				}
				ApplyTrackSkipTimeline(0.0, 0.0);
			}
		}), (DispatcherPriority)6, Array.Empty<object>());
	}

	private void ApplyTrackSkipTimeline(double linearT, double easeT)
	{
		if (_trackSkipTimelineActive && _trackSkipProgressBar != null && _trackSkipTimeHost != null && _trackSkipTimeText != null)
		{
			double timeWidth = ApplySlashTimeMorph(_trackSkipTimeText, _trackSkipTimeHost, _trackSkipTimeFrom, _trackSkipTimeTo, _trackSkipTimeWidthFrom, _trackSkipTimeWidthTo, _trackSkipSlashWidth, linearT);
			double orangePx = _trackSkipOrangeFromPx + (_trackSkipOrangeToPx - _trackSkipOrangeFromPx) * easeT;
			SetOrangeFillByPixels(_trackSkipProgressBar, _trackSkipRowWidth, timeWidth, orangePx);
		}
	}

	private void FinishTrackSkipTimeline()
	{
		if (!_trackSkipTimelineActive && _trackSkipProgressBar == null && _trackSkipTimeHost == null)
		{
			ClearTrackSkipTimelineState();
			return;
		}
		if (_trackSkipTimeHost != null)
		{
			_trackSkipTimeHost.BeginAnimation(FrameworkElement.WidthProperty, null);
			((DependencyObject)_trackSkipTimeHost).ClearValue(FrameworkElement.WidthProperty);
			_trackSkipTimeHost.RenderTransform = Transform.Identity;
		}
		RestoreProgressBindings();
		RestoreTimeTextBindings();
		ClearTrackSkipTimelineState();
	}

	private void ClearTrackSkipTimelineState()
	{
		_trackSkipTimelineActive = false;
		_trackSkipProgressBar = null;
		_trackSkipTimeHost = null;
		_trackSkipTimeText = null;
		_trackSkipTimelineSessionKey = null;
		_trackSkipTimeFrom = string.Empty;
		_trackSkipTimeTo = string.Empty;
	}

	private void OnTrackSkipCancelled(object? sender, EventArgs e)
	{
		if (!((DispatcherObject)this).Dispatcher.CheckAccess())
		{
			((DispatcherObject)this).Dispatcher.Invoke((Action)(() =>
			{
				OnTrackSkipCancelled(sender, e);
			}));
			return;
		}
		LogTrackSkip("cancelled");
		StopTrackSkipTimer();
		DiscardTrackSkipFaces();
		FinishTrackSkipTimeline();
		ParkedHost.ClipToBounds = true;
		if (!_primarySwapAnimating)
		{
			RestoreSwapMediaFaces();
		}
	}

	private void OnTrackSkipTimerTick(object? sender, EventArgs e)
	{
		int num = 560;
		double num2 = Math.Clamp((DateTime.UtcNow - _trackSkipAnimStart).TotalMilliseconds / (double)num, 0.0, 1.0);
		double num3 = Math.Clamp(num2 * 2.0, 0.0, 1.0);
		double num4 = num3 * num3 * (3.0 - 2.0 * num3);
		double easeT = num2 * num2 * (3.0 - 2.0 * num2);
		bool flag = _trackSkipDirection >= 0;
		foreach (var trackSkipFace in _trackSkipFaces)
		{
			FrameworkElement item = trackSkipFace.GhostRoot;
			Transform item2 = trackSkipFace.GhostTransform;
			FrameworkElement item3 = trackSkipFace.Live;
			Transform item4 = trackSkipFace.LiveTransform;
			TrackSkipFaceKind item5 = trackSkipFace.Kind;
			double item6 = trackSkipFace.Width;
			item.Opacity = 1.0;
			item3.Opacity = 1.0;
			if (item5 == TrackSkipFaceKind.Cube && item2 is ScaleTransform scaleTransform && item4 is ScaleTransform scaleTransform2)
			{
				scaleTransform.ScaleX = 1.0 - num4;
				scaleTransform2.ScaleX = num4;
			}
			else if (item5 == TrackSkipFaceKind.Slide && item2 is TranslateTransform translateTransform && item4 is TranslateTransform translateTransform2)
			{
				double num5 = (flag ? (0.0 - item6) : item6);
				double num6 = (flag ? item6 : (0.0 - item6));
				translateTransform.X = num5 * num4;
				translateTransform2.X = num6 * (1.0 - num4);
			}
		}
		ApplyTrackSkipTimeline(num2, easeT);
		if (!(num2 < 1.0))
		{
			StopTrackSkipTimer();
			DiscardTrackSkipFaces(removeGhostsOnly: true);
			FinishTrackSkipTimeline();
			_primarySwapAnimating = false;
			ParkedHost.ClipToBounds = true;
			RestoreSwapMediaFaces();
			_taskbarHost?.FlushRegion();
		}
	}

	private void StopTrackSkipTimer()
	{
		if (_trackSkipTimer != null)
		{
			_trackSkipTimer.Tick -= OnTrackSkipTimerTick;
			_trackSkipTimer.Stop();
			_trackSkipTimer = null;
		}
	}

	private void DiscardTrackSkipFaces(bool removeGhostsOnly = false)
	{
		foreach (var (element, _, frameworkElement, _, _, _) in _trackSkipFaces)
		{
			SwapOverlay.Children.Remove(element);
			if (!removeGhostsOnly)
			{
				frameworkElement.RenderTransform = Transform.Identity;
			}
		}
		_trackSkipFaces.Clear();
		foreach (FrameworkElement trackSkipClipParent in _trackSkipClipParents)
		{
			trackSkipClipParent.ClipToBounds = false;
		}
		_trackSkipClipParents.Clear();
	}

	private static void LogTrackSkip(string message)
	{
		try
		{
			string text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoundTaskbar");
			Directory.CreateDirectory(text);
			File.AppendAllText(Path.Combine(text, "trackskip.log"), $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
		}
		catch
		{
		}
	}

	private void OnPrimarySwapping(object? sender, PrimarySwapEventArgs e)
	{
		_pendingPrimarySwap = e;
	}

	private Task RunPrimarySwapAnimationAsync(PrimarySwapEventArgs e)
	{
		//IL_027e: Unknown result type (might be due to invalid IL or missing references)
		//IL_04ec: Unknown result type (might be due to invalid IL or missing references)
		if (_lyricsSequenceBusy || !_layoutReady || !_widgetShown || WidgetRoot.ActualWidth < 1.0)
		{
			return Task.CompletedTask;
		}
		ResetSwapVisuals();
		_primarySwapAnimating = true;
		ParkedHost.ClipToBounds = false;
		double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
		List<(Image? Ghost, ScaleTransform? GhostScale, FrameworkElement? Live, ScaleTransform? LiveScale, SwapFaceKind Kind, double ProgressFrom, double ProgressTo)> faces = new List<(Image, ScaleTransform, FrameworkElement, ScaleTransform, SwapFaceKind, double, double)>();
		double value = ProgressBar.Value;
		double num = 0.0;
		ProgressBar chipProgressBar = null;
		FrameworkElement chipTimeHost = null;
		TextBlock chipTimeText = null;
		SideSessionViewModel chipItem = _viewModel.SideSessions.FirstOrDefault((SideSessionViewModel s) => s.SessionKey == e.ToKey);
		if (chipItem != null)
		{
			num = chipItem.Progress;
		}
		double primaryProgressTo = num;
		double chipProgressTo = value;
		string primaryTimeFrom = TimeText.Text ?? string.Empty;
		string primaryTimeTo = primaryTimeFrom;
		string chipTimeFrom = string.Empty;
		string chipTimeTo = string.Empty;
		double primaryTimeWidthFrom = Math.Max(TimeTextHost.ActualWidth, 1.0);
		double primaryTimeWidthTo = primaryTimeWidthFrom;
		double chipTimeWidthFrom = 1.0;
		double chipTimeWidthTo = 1.0;
		double slashWidth = Math.Max(MeasureTimeStringWidth(TimeText, "/"), 8.0);
		double primaryRowWidth = Math.Max(PrimaryTimeRow.ActualWidth, primaryTimeWidthFrom + ProgressBar.ActualWidth);
		double chipRowWidth = primaryRowWidth;
		double primaryOrangeFromPx = value * Math.Max(ProgressBar.ActualWidth, 1.0);
		double primaryOrangeToPx = primaryOrangeFromPx;
		double chipOrangeFromPx = 0.0;
		double chipOrangeToPx = 0.0;
		TimeTextHost.BeginAnimation(FrameworkElement.WidthProperty, null);
		TimeTextHost.Width = primaryTimeWidthFrom;
		TimeTextHost.RenderTransformOrigin = new Point(1.0, 0.5);
		TimeText.HorizontalAlignment = HorizontalAlignment.Right;
		BindingOperations.ClearBinding((DependencyObject)(object)TimeText, TextBlock.TextProperty);
		TimeText.Text = primaryTimeFrom;
		_swapLiveFaces.Add(TimeTextHost);
		FreezeProgressBar(ProgressBar, value);
		AddPairedCube(PrimaryArtHost);
		AddPairedCube(TitleMarquee);
		AddPairedCube(PrimaryArtistTextHost);
		AddPairedCube(SourceAppIcon);
		AddPairedSeek(PreviousButton);
		AddPairedSeek(NextTransportButton);
		if (chipItem != null)
		{
			DependencyObject val = ParkedList.ItemContainerGenerator.ContainerFromItem(chipItem);
			if (val != null)
			{
				_swapChip = val as FrameworkElement;
				AddPairedCube(FindDescendantByName(val, "ChipExpandedArt") as FrameworkElement);
				AddPairedCube(FindDescendantByName(val, "ChipTitleRow") as FrameworkElement);
				AddPairedCube(FindDescendantByName(val, "ChipArtistTextHost") as FrameworkElement);
				AddPairedCube(FindDescendantByName(val, "ChipAppIcon") as FrameworkElement);
				AddPairedSeek(FindDescendantByName(val, "ChipExpandedPrev") as FrameworkElement);
				AddPairedSeek(FindDescendantByName(val, "ChipExpandedNext") as FrameworkElement);
				chipTimeHost = FindDescendantByName(val, "ChipTimeTextHost") as FrameworkElement;
				chipTimeText = FindDescendantByName(val, "ChipTimeText") as TextBlock;
				FrameworkElement frameworkElement = FindDescendantByName(val, "ChipTimeRow") as FrameworkElement;
				chipProgressBar = FindDescendantByName(val, "ChipProgressBar") as ProgressBar;
				if (chipTimeHost != null && chipTimeText != null)
				{
					chipTimeFrom = chipTimeText.Text ?? string.Empty;
					chipTimeTo = chipTimeFrom;
					chipTimeWidthFrom = Math.Max(chipTimeHost.ActualWidth, 1.0);
					chipTimeWidthTo = chipTimeWidthFrom;
					chipTimeHost.BeginAnimation(FrameworkElement.WidthProperty, null);
					chipTimeHost.Width = chipTimeWidthFrom;
					chipTimeHost.RenderTransformOrigin = new Point(1.0, 0.5);
					chipTimeText.HorizontalAlignment = HorizontalAlignment.Right;
					BindingOperations.ClearBinding((DependencyObject)(object)chipTimeText, TextBlock.TextProperty);
					chipTimeText.Text = chipTimeFrom;
					_swapLiveFaces.Add(chipTimeHost);
				}
				if (frameworkElement != null)
				{
					chipRowWidth = Math.Max(frameworkElement.ActualWidth, chipTimeWidthFrom + (chipProgressBar?.ActualWidth ?? 0.0));
				}
				if (chipProgressBar != null)
				{
					chipOrangeFromPx = num * Math.Max(chipProgressBar.ActualWidth, 1.0);
					chipOrangeToPx = chipOrangeFromPx;
					FreezeProgressBar(chipProgressBar, num);
				}
			}
		}
		if (faces.Count == 0)
		{
			RestoreProgressBindings();
			RestoreTimeTextBindings();
			_primarySwapAnimating = false;
			return Task.CompletedTask;
		}
		ApplyFrame(0.0);
		var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		AnimationClockHolder animationClockHolder = new AnimationClockHolder();
		animationClockHolder.ProgressChanged = (Action<double>)Delegate.Combine(animationClockHolder.ProgressChanged, new Action<double>(ApplyFrame));
		_swapClock = animationClockHolder;
		animationClockHolder.Start(0.0, 1.0, TimeSpan.FromMilliseconds(560.0), null, () =>
		{
			ResetSwapVisuals();
			completion.TrySetResult();
		});
		((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)(Action)(() =>
		{
			if (_primarySwapAnimating)
			{
				primaryTimeTo = _viewModel.TimeText ?? primaryTimeTo;
				primaryTimeWidthTo = MeasureTimeStringWidth(TimeText, primaryTimeTo);
				primaryOrangeToPx = primaryProgressTo * Math.Max(primaryRowWidth - primaryTimeWidthTo, 1.0);
				if (chipItem != null)
				{
					SideSessionViewModel sideSessionViewModel = _viewModel.SideSessions.FirstOrDefault((SideSessionViewModel s) => s.SessionKey == e.FromKey) ?? _viewModel.SideSessions.FirstOrDefault((SideSessionViewModel s) => s.ShowExpandedMeta);
					if (sideSessionViewModel != null)
					{
						chipTimeTo = sideSessionViewModel.TimeText ?? chipTimeTo;
					}
					if (chipTimeText != null)
					{
						chipTimeWidthTo = MeasureTimeStringWidth(chipTimeText, chipTimeTo);
					}
					chipOrangeToPx = chipProgressTo * Math.Max(chipRowWidth - chipTimeWidthTo, 1.0);
				}
				ApplyProgress(0.0, 0.0);
			}
		}), (DispatcherPriority)6, Array.Empty<object>());
		return completion.Task;
		void AddPairedCube(FrameworkElement? live)
		{
			//IL_004c: Unknown result type (might be due to invalid IL or missing references)
			if (live != null && live.Visibility == Visibility.Visible && !(live.ActualWidth < 1.0) && !(live.ActualHeight < 1.0))
			{
				Image image = SnapshotGhost(live, new Point(0.5, 1.0), 40);
				if (image != null)
				{
					ScaleTransform scaleTransform = new ScaleTransform(1.0, 0.0);
					PrepLiveCube(live, scaleTransform);
					faces.Add((image, (ScaleTransform)image.RenderTransform, live, scaleTransform, SwapFaceKind.Cube, 0.0, 0.0));
				}
			}
		}
		void AddPairedSeek(FrameworkElement? live)
		{
			//IL_0044: Unknown result type (might be due to invalid IL or missing references)
			if (live != null && !(live.ActualWidth < 1.0) && !(live.ActualHeight < 1.0))
			{
				Image image = SnapshotGhost(live, new Point(0.5, 0.5), 25);
				if (image != null)
				{
					ScaleTransform scaleTransform = new ScaleTransform(0.0, 0.0);
					PrepLiveSeek(live, scaleTransform);
					faces.Add((image, (ScaleTransform)image.RenderTransform, live, scaleTransform, SwapFaceKind.Seek, 0.0, 0.0));
				}
			}
		}
		static void ApplyFace(Image? ghost, ScaleTransform? ghostScale, FrameworkElement? live, ScaleTransform? liveScale, SwapFaceKind kind, double easeT)
		{
			switch (kind)
			{
			case SwapFaceKind.Cube:
				if (ghostScale != null && ghost != null)
				{
					ghostScale.ScaleY = 1.0 - easeT;
					ghost.Opacity = 1.0;
				}
				if (live != null && liveScale != null)
				{
					liveScale.ScaleY = easeT;
					live.Opacity = 1.0;
				}
				break;
			case SwapFaceKind.CubeHorizontal:
				if (ghostScale != null && ghost != null)
				{
					ghostScale.ScaleX = 1.0 - easeT;
					ghost.Opacity = 1.0;
				}
				if (live != null && liveScale != null)
				{
					liveScale.ScaleX = easeT;
					live.Opacity = 1.0;
				}
				break;
			default:
				if (ghostScale != null && ghost != null)
				{
					double opacity = (ghostScale.ScaleY = (ghostScale.ScaleX = 1.0 - easeT));
					ghost.Opacity = opacity;
				}
				if (live != null && liveScale != null)
				{
					liveScale.ScaleX = easeT;
					liveScale.ScaleY = easeT;
					live.Opacity = ((easeT > 0.01) ? 1 : 0);
				}
				break;
			}
		}
		void ApplyFrame(double t)
		{
			t = Math.Clamp(t, 0.0, 1.0);
			double num2 = Ease(t);
			double num3 = Ease(Math.Clamp(t * 2.0, 0.0, 1.0));
			ApplyProgress(t, num2);
			for (int i = 0; i < faces.Count; i++)
			{
				var (ghost, ghostScale, live, liveScale, swapFaceKind, _, _) = faces[i];
				ApplyFace(ghost, ghostScale, live, liveScale, swapFaceKind, (swapFaceKind == SwapFaceKind.Cube) ? num3 : num2);
			}
		}
		void ApplyProgress(double linearT, double easeT)
		{
			double timeWidth = ApplySlashTimeMorphReturnWidth(TimeText, TimeTextHost, primaryTimeFrom, primaryTimeTo, primaryTimeWidthFrom, primaryTimeWidthTo, slashWidth, linearT);
			double orangePx = primaryOrangeFromPx + (primaryOrangeToPx - primaryOrangeFromPx) * easeT;
			SetOrangeByPixels(ProgressBar, primaryRowWidth, timeWidth, orangePx);
			if (chipProgressBar == null && _swapChip != null && FindDescendantByName((DependencyObject)(object)_swapChip, "ChipProgressBar") is ProgressBar progressBar)
			{
				chipProgressBar = progressBar;
			}
			if (chipTimeHost == null && _swapChip != null && FindDescendantByName((DependencyObject)(object)_swapChip, "ChipTimeTextHost") is FrameworkElement frameworkElement2)
			{
				chipTimeHost = frameworkElement2;
				if (chipTimeText == null)
				{
					chipTimeText = FindDescendantByName((DependencyObject)(object)_swapChip, "ChipTimeText") as TextBlock;
				}
			}
			if (chipTimeHost != null && chipTimeText != null && chipProgressBar != null)
			{
				double timeWidth2 = ApplySlashTimeMorphReturnWidth(chipTimeText, chipTimeHost, chipTimeFrom, chipTimeTo, chipTimeWidthFrom, chipTimeWidthTo, slashWidth, linearT);
				double orangePx2 = chipOrangeFromPx + (chipOrangeToPx - chipOrangeFromPx) * easeT;
				SetOrangeByPixels(chipProgressBar, chipRowWidth, timeWidth2, orangePx2);
			}
		}
		static void ApplySlashTimeMorph(TextBlock text, FrameworkElement host, string fromText, string toText, double widthFrom, double widthTo, double midSlashWidth, double linearT)
		{
			//IL_003b: Unknown result type (might be due to invalid IL or missing references)
			double num2 = Math.Clamp(linearT, 0.0, 1.0);
			host.BeginAnimation(FrameworkElement.WidthProperty, null);
			host.RenderTransformOrigin = new Point(1.0, 0.5);
			text.HorizontalAlignment = HorizontalAlignment.Right;
			host.Opacity = 1.0;
			if (num2 < 0.32)
			{
				double num3 = Ease(num2 / 0.32);
				text.Text = ((num3 < 0.85) ? fromText : "/");
				double num4 = ((num3 < 0.85) ? (1.0 - num3 / 0.85) : 1.0);
				host.RenderTransform = new ScaleTransform(num4, num4);
				host.Width = widthFrom + (midSlashWidth - widthFrom) * num3;
			}
			else if (num2 <= 0.68)
			{
				text.Text = "/";
				host.RenderTransform = Transform.Identity;
				host.Width = midSlashWidth;
			}
			else
			{
				double num5 = Ease((num2 - 0.68) / 0.31999999999999995);
				text.Text = ((num5 < 0.15) ? "/" : toText);
				double value2 = ((num5 < 0.15) ? 1.0 : ((num5 - 0.15) / 0.85));
				host.RenderTransform = new ScaleTransform(Math.Clamp(value2, 0.2, 1.0), Math.Clamp(value2, 0.2, 1.0));
				host.Width = midSlashWidth + (widthTo - midSlashWidth) * num5;
			}
		}
		static double ApplySlashTimeMorphReturnWidth(TextBlock text, FrameworkElement host, string fromText, string toText, double widthFrom, double widthTo, double midSlashWidth, double linearT)
		{
			ApplySlashTimeMorph(text, host, fromText, toText, widthFrom, widthTo, midSlashWidth, linearT);
			return host.Width;
		}
		static double Ease(double x)
		{
			return x * x * (3.0 - 2.0 * x);
		}
		static void FreezeProgressBar(ProgressBar bar, double value2)
		{
			BindingOperations.ClearBinding((DependencyObject)(object)bar, RangeBase.ValueProperty);
			bar.BeginAnimation(RangeBase.ValueProperty, null);
			bar.Value = Math.Clamp(value2, 0.0, 1.0);
		}
		void PrepLiveCube(FrameworkElement live, ScaleTransform liveScale)
		{
			//IL_0014: Unknown result type (might be due to invalid IL or missing references)
			live.RenderTransformOrigin = new Point(0.5, 0.0);
			live.RenderTransform = liveScale;
			live.Opacity = 1.0;
			live.ClipToBounds = true;
			_swapLiveFaces.Add(live);
		}
		void PrepLiveSeek(FrameworkElement live, ScaleTransform liveScale)
		{
			//IL_0014: Unknown result type (might be due to invalid IL or missing references)
			live.RenderTransformOrigin = new Point(0.5, 0.5);
			live.RenderTransform = liveScale;
			live.Opacity = 0.0;
			_swapLiveFaces.Add(live);
		}
		static void SetOrangeByPixels(ProgressBar bar, double rowWidth, double timeWidth, double orangePx)
		{
			double num2 = Math.Max(rowWidth - timeWidth, 1.0);
			FreezeProgressBar(bar, orangePx / num2);
		}
		Image? SnapshotGhost(FrameworkElement source, Point origin, int z)
		{
			//IL_0069: Unknown result type (might be due to invalid IL or missing references)
			//IL_008c: Unknown result type (might be due to invalid IL or missing references)
			//IL_009c: Unknown result type (might be due to invalid IL or missing references)
			//IL_00a1: Unknown result type (might be due to invalid IL or missing references)
			BitmapSource bitmapSource = Snapshot(source, pixelsPerDip);
			if (bitmapSource == null)
			{
				return null;
			}
			ScaleTransform renderTransform = new ScaleTransform(1.0, 1.0);
			Image image = new Image
			{
				Source = bitmapSource,
				Width = source.ActualWidth,
				Height = source.ActualHeight,
				Stretch = Stretch.Fill,
				RenderTransformOrigin = origin,
				RenderTransform = renderTransform
			};
			Point val2 = source.TranslatePoint(new Point(0.0, 0.0), SwapOverlay);
			Canvas.SetLeft(image, val2.X);
			Canvas.SetTop(image, val2.Y);
			Panel.SetZIndex(image, z);
			SwapOverlay.Children.Add(image);
			return image;
		}
	}

	private static double MeasureTimeStringWidth(TextBlock prototype, string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return 1.0;
		}
		double pixelsPerDip = VisualTreeHelper.GetDpi(prototype).PixelsPerDip;
		FormattedText formattedText = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(prototype.FontFamily, prototype.FontStyle, prototype.FontWeight, prototype.FontStretch), prototype.FontSize, prototype.Foreground ?? Brushes.White, pixelsPerDip);
		Thickness margin = prototype.Margin;
		return Math.Max(formattedText.WidthIncludingTrailingWhitespace + margin.Left + margin.Right, 1.0);
	}

	private static double Smoothstep(double x)
	{
		x = Math.Clamp(x, 0.0, 1.0);
		return x * x * (3.0 - 2.0 * x);
	}

	private static double ApplySlashTimeMorph(TextBlock text, FrameworkElement host, string fromText, string toText, double widthFrom, double widthTo, double midSlashWidth, double linearT)
	{
		//IL_003b: Unknown result type (might be due to invalid IL or missing references)
		double num = Math.Clamp(linearT, 0.0, 1.0);
		host.BeginAnimation(FrameworkElement.WidthProperty, null);
		host.RenderTransformOrigin = new Point(1.0, 0.5);
		text.HorizontalAlignment = HorizontalAlignment.Right;
		host.Opacity = 1.0;
		if (num < 0.32)
		{
			double num2 = Smoothstep(num / 0.32);
			text.Text = ((num2 < 0.85) ? fromText : "/");
			double num3 = ((num2 < 0.85) ? (1.0 - num2 / 0.85) : 1.0);
			host.RenderTransform = new ScaleTransform(num3, num3);
			host.Width = widthFrom + (midSlashWidth - widthFrom) * num2;
		}
		else if (num <= 0.68)
		{
			text.Text = "/";
			host.RenderTransform = Transform.Identity;
			host.Width = midSlashWidth;
		}
		else
		{
			double num4 = Smoothstep((num - 0.68) / 0.31999999999999995);
			text.Text = ((num4 < 0.15) ? "/" : toText);
			double value = ((num4 < 0.15) ? 1.0 : ((num4 - 0.15) / 0.85));
			host.RenderTransform = new ScaleTransform(Math.Clamp(value, 0.2, 1.0), Math.Clamp(value, 0.2, 1.0));
			host.Width = midSlashWidth + (widthTo - midSlashWidth) * num4;
		}
		return host.Width;
	}

	private static void SetOrangeFillByPixels(ProgressBar bar, double rowWidth, double timeWidth, double orangePx)
	{
		double num = Math.Max(rowWidth - timeWidth, 1.0);
		BindingOperations.ClearBinding((DependencyObject)(object)bar, RangeBase.ValueProperty);
		bar.BeginAnimation(RangeBase.ValueProperty, null);
		bar.Value = Math.Clamp(orangePx / num, 0.0, 1.0);
	}

	private void RestoreTimeTextBindings()
	{
		if (!BindingOperations.IsDataBound((DependencyObject)(object)TimeText, TextBlock.TextProperty))
		{
			TimeText.SetBinding(TextBlock.TextProperty, new Binding("TimeText")
			{
				Source = _viewModel,
				Mode = BindingMode.OneWay
			});
		}
		((DependencyObject)TimeText).ClearValue(FrameworkElement.HorizontalAlignmentProperty);
		TimeTextHost.RenderTransform = Transform.Identity;
		foreach (SideSessionViewModel sideSession in _viewModel.SideSessions)
		{
			DependencyObject val = ParkedList.ItemContainerGenerator.ContainerFromItem(sideSession);
			if (val != null && FindDescendantByName(val, "ChipTimeText") is TextBlock textBlock)
			{
				if (!BindingOperations.IsDataBound((DependencyObject)(object)textBlock, TextBlock.TextProperty))
				{
					textBlock.SetBinding(TextBlock.TextProperty, new Binding("TimeText")
					{
						Mode = BindingMode.OneWay
					});
				}
				((DependencyObject)textBlock).ClearValue(FrameworkElement.HorizontalAlignmentProperty);
				if (FindDescendantByName(val, "ChipTimeTextHost") is FrameworkElement frameworkElement)
				{
					frameworkElement.RenderTransform = Transform.Identity;
				}
			}
		}
	}

	private void RestoreProgressBindings()
	{
		if (!BindingOperations.IsDataBound((DependencyObject)(object)ProgressBar, RangeBase.ValueProperty))
		{
			ProgressBar.SetBinding(RangeBase.ValueProperty, new Binding("Progress")
			{
				Source = _viewModel,
				Mode = BindingMode.OneWay
			});
		}
		foreach (SideSessionViewModel sideSession in _viewModel.SideSessions)
		{
			DependencyObject val = ParkedList.ItemContainerGenerator.ContainerFromItem(sideSession);
			if (val != null && FindDescendantByName(val, "ChipProgressBar") is ProgressBar progressBar && !BindingOperations.IsDataBound((DependencyObject)(object)progressBar, RangeBase.ValueProperty))
			{
				progressBar.SetBinding(RangeBase.ValueProperty, new Binding("Progress")
				{
					Mode = BindingMode.OneWay
				});
			}
		}
	}

	private void ResetSwapVisuals()
	{
		//IL_0123: Unknown result type (might be due to invalid IL or missing references)
		_swapClock?.Cancel();
		_swapClock = null;
		_primaryArtShift.X = 0.0;
		_primaryMetaShift.X = 0.0;
		PrimaryArtHost.Opacity = 1.0;
		PrimaryMetaHost.Opacity = 1.0;
		TitleMarquee.Opacity = 1.0;
		PrimaryArtistRow.Opacity = 1.0;
		PrimaryTimeRow.Opacity = 1.0;
		ParkedHost.Opacity = 1.0;
		ParkedHost.ClipToBounds = true;
		foreach (FrameworkElement swapLiveFace in _swapLiveFaces)
		{
			swapLiveFace.BeginAnimation(UIElement.OpacityProperty, null);
			swapLiveFace.Opacity = 1.0;
			swapLiveFace.RenderTransform = Transform.Identity;
			swapLiveFace.RenderTransformOrigin = new Point(0.5, 0.5);
		}
		_swapLiveFaces.Clear();
		SwapOverlay.Children.Clear();
		RestoreProgressBindings();
		RestoreTimeTextBindings();
		TimeTextHost.BeginAnimation(FrameworkElement.WidthProperty, null);
		((DependencyObject)TimeTextHost).ClearValue(FrameworkElement.WidthProperty);
		if (_swapChip != null && FindDescendantByName((DependencyObject)(object)_swapChip, "ChipTimeTextHost") is FrameworkElement frameworkElement)
		{
			frameworkElement.BeginAnimation(FrameworkElement.WidthProperty, null);
			((DependencyObject)frameworkElement).ClearValue(FrameworkElement.WidthProperty);
		}
		RestoreSwapMediaFaces();
		if (_swapChip != null)
		{
			_swapChip.RenderTransform = Transform.Identity;
			_swapChip.Opacity = 1.0;
			_swapChip = null;
		}
		bool primarySwapAnimating = _primarySwapAnimating;
		_primarySwapAnimating = false;
		if (primarySwapAnimating && _viewModel.ShowParkedRail && _parkedOpen)
		{
			SyncChipMetaWidths(animate: false);
		}
	}

	private static BitmapSource? Snapshot(FrameworkElement source, double pixelsPerDip)
	{
		//IL_00a6: Unknown result type (might be due to invalid IL or missing references)
		//IL_00cc: Unknown result type (might be due to invalid IL or missing references)
		double actualWidth = source.ActualWidth;
		double actualHeight = source.ActualHeight;
		if (actualWidth < 1.0 || actualHeight < 1.0)
		{
			return null;
		}
		RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap((int)Math.Ceiling(actualWidth * pixelsPerDip), (int)Math.Ceiling(actualHeight * pixelsPerDip), 96.0 * pixelsPerDip, 96.0 * pixelsPerDip, PixelFormats.Pbgra32);
		DrawingVisual drawingVisual = new DrawingVisual();
		using (DrawingContext drawingContext = drawingVisual.RenderOpen())
		{
			VisualBrush brush = new VisualBrush(source)
			{
				Stretch = Stretch.Fill,
				ViewboxUnits = BrushMappingMode.Absolute,
				Viewbox = new Rect(0.0, 0.0, actualWidth, actualHeight)
			};
			drawingContext.DrawRectangle(brush, null, new Rect(0.0, 0.0, actualWidth, actualHeight));
		}
		renderTargetBitmap.Render(drawingVisual);
		((Freezable)renderTargetBitmap).Freeze();
		return renderTargetBitmap;
	}

	private void ApplyLayout(TaskbarLayout layout)
	{
		bool splitChanged = layout.SplitCentered != _taskbarSplitCentered;
		_taskbarSplitCentered = layout.SplitCentered;
		if (splitChanged)
		{
			SyncDiscordDividerVisibility(_viewModel.HasSession);
			// Re-push widths so Discord strip drops/adds the divider chrome.
			double media = _viewModel.HasSession
				? (_viewModel.DesiredWidgetWidth > 1.0 ? _viewModel.DesiredWidgetWidth : MediaViewModel.SoloWidgetWidth)
				: 0.0;
			PushTaskbarShellWidth(media);
		}

		if (Math.Abs(WidgetRoot.Height - layout.WindowHeight) > 0.25)
		{
			WidgetRoot.Height = layout.WindowHeight;
		}
		if (Math.Abs(DiscordRoot.Height - layout.WindowHeight) > 0.25)
		{
			DiscordRoot.Height = layout.WindowHeight;
		}
		Canvas.SetTop(WidgetRoot, 0.0);
		Canvas.SetTop(DiscordRoot, 0.0);

		// During lyrics morph, pin the right edge so host geometry refreshes can't teleport Left.
		if (!double.IsNaN(_lyricsLayoutAnchorRight) && _lyricsSequenceBusy && layout.WidgetWidth > 0.5)
		{
			if (Math.Abs(WidgetRoot.Width - layout.WidgetWidth) > 0.25)
			{
				WidgetRoot.Width = layout.WidgetWidth;
			}
			Canvas.SetLeft(WidgetRoot, _lyricsLayoutAnchorRight - WidgetRoot.Width);
			ApplyDiscordRootLayout(layout);
			return;
		}

		if (layout.WidgetWidth > 0.5)
		{
			WidgetRoot.Opacity = 1.0;
			if (Math.Abs(WidgetRoot.Width - layout.WidgetWidth) > 0.25)
			{
				WidgetRoot.Width = layout.WidgetWidth;
			}
			double left = Canvas.GetLeft(WidgetRoot);
			if (double.IsNaN(left) || Math.Abs(left - layout.WidgetLeft) > 0.25)
			{
				Canvas.SetLeft(WidgetRoot, layout.WidgetLeft);
			}
		}
		else
		{
			WidgetRoot.Width = 1.0;
			WidgetRoot.Opacity = 0.0;
		}

		ApplyDiscordRootLayout(layout);
	}

	private void ApplyDiscordRootLayout(TaskbarLayout layout)
	{
		if (layout.DiscordWidth > 0.5 && _viewModel.Discord.IsVisible)
		{
			DiscordRoot.Opacity = 1.0;
			if (Math.Abs(DiscordRoot.Width - layout.DiscordWidth) > 0.25)
			{
				DiscordRoot.Width = layout.DiscordWidth;
			}
			double dLeft = Canvas.GetLeft(DiscordRoot);
			if (double.IsNaN(dLeft) || Math.Abs(dLeft - layout.DiscordLeft) > 0.25)
			{
				Canvas.SetLeft(DiscordRoot, layout.DiscordLeft);
			}
		}
		else
		{
			DiscordRoot.Width = 1.0;
			DiscordRoot.Opacity = 0.0;
		}
	}

	private void ApplyAppearance(TaskbarAppearance appearance)
	{
		_appearanceIsLight = appearance.IsLight;
		_traySample = appearance.TraySample;
		_titleBrush.Color = appearance.Foreground;
		_mutedBrush.Color = appearance.MutedForeground;
		_progressTrackBrush.Color = appearance.ProgressTrack;
		_progressFillBrush.Color = appearance.ProgressFill;
		TitleMarquee.Foreground = _titleBrush;
		TitleMarquee.SetEdgeScrim(appearance.IsLight, appearance.TraySample);
		ApplyChipMarqueeScrims();
		ArtistText.Foreground = _mutedBrush;
		SourceText.Foreground = _mutedBrush;
		Resources["ProgressAccentBrush"] = new SolidColorBrush(appearance.ProgressFill);
		Resources["ProgressTrackBrush"] = new SolidColorBrush(appearance.ProgressTrack);
		ApplyMenuAppearance(appearance);
		ProgressBar.Background = _progressTrackBrush;
		ProgressBar.Foreground = _progressFillBrush;
		SolidColorBrush foreground = new SolidColorBrush(appearance.Foreground);
		PreviousIcon.Foreground = foreground;
		NextIcon.Foreground = foreground;
		SyncLyricsTextBrush();
	}

	private void ApplyMenuAppearance(TaskbarAppearance appearance)
	{
		if (appearance.IsLight)
		{
			Resources["MenuBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(243, 243, 243));
			Resources["MenuForegroundBrush"] = new SolidColorBrush(appearance.Foreground);
			Resources["MenuBorderBrush"] = new SolidColorBrush(Color.FromRgb(216, 216, 216));
			Resources["MenuHoverBrush"] = new SolidColorBrush(Color.FromArgb(24, 0, 0, 0));
			Resources["MenuSeparatorBrush"] = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0));
		}
		else
		{
			Resources["MenuBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(45, 45, 45));
			Resources["MenuForegroundBrush"] = new SolidColorBrush(appearance.Foreground);
			Resources["MenuBorderBrush"] = new SolidColorBrush(Color.FromRgb(64, 64, 64));
			Resources["MenuHoverBrush"] = new SolidColorBrush(Color.FromArgb(40, byte.MaxValue, byte.MaxValue, byte.MaxValue));
			Resources["MenuSeparatorBrush"] = new SolidColorBrush(Color.FromArgb(51, byte.MaxValue, byte.MaxValue, byte.MaxValue));
		}
		Resources["MenuAccentBrush"] = new SolidColorBrush(appearance.ProgressFill);
	}

	private void OnContextMenuOpened(object sender, RoutedEventArgs e)
	{
		AutostartMenuItem.IsChecked = StartupService.IsEnabled;
		LyricsMenuItem.IsChecked = _viewModel.IsLyricsMode;
		DiscordMenuItem.IsChecked = _viewModel.Discord.ShowDiscord;
	}

	private void OnDiscordClick(object sender, RoutedEventArgs e)
	{
		_viewModel.Discord.ShowDiscord = DiscordMenuItem.IsChecked;
		DiscordMenuItem.IsChecked = _viewModel.Discord.ShowDiscord;
	}

	private void OnAutostartClick(object sender, RoutedEventArgs e)
	{
		try
		{
			StartupService.SetEnabled(AutostartMenuItem.IsChecked);
		}
		catch
		{
		}
		AutostartMenuItem.IsChecked = StartupService.IsEnabled;
	}

	private async void OnLyricsClick(object sender, RoutedEventArgs e)
	{
		bool want = LyricsMenuItem.IsChecked;
		_lyricsSequenceBusy = false;
		if (want == _viewModel.IsLyricsMode)
		{
			LyricsMenuItem.IsChecked = _viewModel.IsLyricsMode;
			return;
		}
		if (!_layoutReady)
		{
			_viewModel.LockLyricsShell(locked: false);
			await _viewModel.SetLyricsModeAsync(want);
			_lyricsPrimaryReady = want;
			SnapLyricsRail(want ? 1 : 0);
			ApplyLyricsPrimaryChrome(lyricsChrome: want);
			LyricsMenuItem.IsChecked = _viewModel.IsLyricsMode;
			return;
		}
		CancelVideoNoticeDismiss();
		await _viewModel.SetLyricsModeAsync(want);
		await RequestPresentationStateAsync();
		LyricsMenuItem.IsChecked = _viewModel.IsLyricsMode;
	}

	private FrameworkElement? _scrubHost;
	private bool _scrubPrimary;
	private string? _scrubSessionKey;
	private double _scrubRatio;
	private bool _scrubBusy;
	private bool _scrubPending;
	private bool _scrubPendingCommit;
	private bool _scrubEnding;

	private void OnPrimaryProgressSeek(object sender, MouseButtonEventArgs e)
	{
		if (!_viewModel.CanScrubProgress || sender is not FrameworkElement host)
		{
			return;
		}
		BeginProgressScrub(host, primary: true, sessionKey: null, e);
	}

	private void OnChipProgressSeek(object sender, MouseButtonEventArgs e)
	{
		if (sender is not FrameworkElement host)
		{
			return;
		}
		if (host.DataContext is not SideSessionViewModel side || !side.CanScrubProgress)
		{
			return;
		}
		BeginProgressScrub(host, primary: false, side.SessionKey, e);
	}

	private void BeginProgressScrub(FrameworkElement host, bool primary, string? sessionKey, MouseButtonEventArgs e)
	{
		DetachProgressScrubHandlers(endScrub: true);
		_scrubHost = host;
		_scrubPrimary = primary;
		_scrubSessionKey = sessionKey;
		_scrubEnding = false;
		_scrubBusy = false;
		_scrubPending = false;
		_scrubPendingCommit = false;
		if (primary)
		{
			_viewModel.BeginPrimaryProgressScrub();
		}
		else if (!string.IsNullOrEmpty(sessionKey))
		{
			_viewModel.BeginSideProgressScrub(sessionKey);
		}
		host.CaptureMouse();
		host.MouseMove += OnProgressScrubMove;
		host.MouseLeftButtonUp += OnProgressScrubUp;
		host.LostMouseCapture += OnProgressScrubLostCapture;
		e.Handled = true;
		// Preview only while dragging — commit SMTC seek once on release.
		QueueProgressScrub(RatioFromHost(host, e.GetPosition(host)), commit: false);
	}

	private void OnProgressScrubMove(object sender, MouseEventArgs e)
	{
		if (_scrubHost == null || _scrubEnding || e.LeftButton != MouseButtonState.Pressed)
		{
			return;
		}
		QueueProgressScrub(RatioFromHost(_scrubHost, e.GetPosition(_scrubHost)), commit: false);
	}

	private void OnProgressScrubUp(object sender, MouseButtonEventArgs e)
	{
		if (_scrubHost == null || _scrubEnding)
		{
			return;
		}
		e.Handled = true;
		_ = FinishProgressScrubAsync(RatioFromHost(_scrubHost, e.GetPosition(_scrubHost)));
	}

	private void OnProgressScrubLostCapture(object sender, MouseEventArgs e)
	{
		if (_scrubHost == null || _scrubEnding)
		{
			return;
		}
		_ = FinishProgressScrubAsync(_scrubRatio);
	}

	private async Task FinishProgressScrubAsync(double ratio)
	{
		if (_scrubEnding)
		{
			return;
		}
		_scrubEnding = true;
		bool primary = _scrubPrimary;
		string? sessionKey = _scrubSessionKey;
		_scrubRatio = ratio;
		// Detach first so Up+LostCapture cannot both commit a seek.
		DetachProgressScrubHandlers(endScrub: false);
		if (primary)
		{
			await _viewModel.ScrubToProgressAsync(ratio, commitToPlayer: true);
			_viewModel.EndPrimaryProgressScrub();
		}
		else if (!string.IsNullOrEmpty(sessionKey))
		{
			await _viewModel.ScrubSideToProgressAsync(sessionKey, ratio, commitToPlayer: true);
			_viewModel.EndSideProgressScrub(sessionKey);
		}
	}

	private void DetachProgressScrubHandlers(bool endScrub)
	{
		if (_scrubHost == null)
		{
			return;
		}
		FrameworkElement host = _scrubHost;
		bool primary = _scrubPrimary;
		string? sessionKey = _scrubSessionKey;
		_scrubHost = null;
		_scrubSessionKey = null;
		host.MouseMove -= OnProgressScrubMove;
		host.MouseLeftButtonUp -= OnProgressScrubUp;
		host.LostMouseCapture -= OnProgressScrubLostCapture;
		if (host.IsMouseCaptured)
		{
			host.ReleaseMouseCapture();
		}
		if (endScrub && !_scrubEnding)
		{
			if (primary)
			{
				_viewModel.EndPrimaryProgressScrub();
			}
			else if (!string.IsNullOrEmpty(sessionKey))
			{
				_viewModel.EndSideProgressScrub(sessionKey);
			}
		}
	}

	private void QueueProgressScrub(double ratio, bool commit)
	{
		if (_scrubEnding)
		{
			return;
		}
		_scrubRatio = ratio;
		_scrubPending = true;
		if (commit)
		{
			_scrubPendingCommit = true;
		}
		if (!_scrubBusy)
		{
			_ = DrainProgressScrubAsync();
		}
	}

	private async Task DrainProgressScrubAsync()
	{
		if (_scrubBusy || _scrubEnding)
		{
			return;
		}
		_scrubBusy = true;
		try
		{
			while (_scrubPending && !_scrubEnding)
			{
				double ratio = _scrubRatio;
				_scrubPending = false;
				_scrubPendingCommit = false;
				bool primary = _scrubPrimary;
				string? sessionKey = _scrubSessionKey;
				// Preview only in the drain loop — commit goes through FinishProgressScrubAsync once.
				if (primary)
				{
					await _viewModel.ScrubToProgressAsync(ratio, commitToPlayer: false);
				}
				else if (!string.IsNullOrEmpty(sessionKey))
				{
					await _viewModel.ScrubSideToProgressAsync(sessionKey, ratio, commitToPlayer: false);
				}
			}
		}
		finally
		{
			_scrubBusy = false;
		}
	}

	private static double RatioFromHost(FrameworkElement host, Point position)
	{
		double width = Math.Max(host.ActualWidth, 1.0);
		return Math.Clamp(position.X / width, 0.0, 1.0);
	}

	private void OnRestartClick(object sender, RoutedEventArgs e)
	{
		App.Restart();
	}

	private void OnExitClick(object sender, RoutedEventArgs e)
	{
		Application.Current.Shutdown();
	}

}
