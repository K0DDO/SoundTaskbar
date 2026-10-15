using System.Windows;
using System.Windows.Controls;
using SoundTaskbar.Motion;
using SoundTaskbar.ViewModels;

namespace SoundTaskbar;

/// <summary>WPF adapter: ILayoutSurface + thin runners over LayoutDirector / LayoutScenarios.</summary>
public partial class MainWindow : ILayoutSurface
{
	private LayoutDirector? _layout;
	private TransitionCoordinator? _transitions;
	private bool _transitionApplying;
	private IChipSurface? _leftChipSurface;
	private IChipSurface? _rightChipSurface;
	private List<SideSessionViewModel>? _layoutMorphSides;
	private double[]? _layoutMorphFrom;
	private double[]? _layoutMorphTo;
	private double[]? _layoutMorphMeta;

	private bool LayoutMotionBusy => _layout?.IsBusy == true || _transitions?.IsBusy == true;

	private LayoutDirector Layout
	{
		get
		{
			_layout ??= new LayoutDirector(this);
			return _layout;
		}
	}

	private TransitionCoordinator Transitions =>
		_transitions ??= new TransitionCoordinator(WidgetState.Hidden, RunTransitionPlanAsync);

	private IChipSurface LeftChipSurface => _leftChipSurface ??= new SideChipSurface(this);
	private IChipSurface RightChipSurface => _rightChipSurface ??= new PrimaryChipSurface(this);

	LayoutFrame ILayoutSurface.Capture() => CaptureLayoutFrame();

	void ILayoutSurface.Apply(in LayoutFrame frame) => ApplyLayoutFrame(frame);

	double ILayoutSurface.LyricsPrimaryShell => _viewModel.LyricsPrimaryShellWidth;

	double ILayoutSurface.MeasureParkedChip()
	{
		if (_parkedChipTarget > 1.0)
		{
			return _parkedChipTarget;
		}
		double measured = MeasureParkedListWidthClamped();
		_parkedChipTarget = measured;
		return measured;
	}

	double ILayoutSurface.MeasureSourceName() => MeasureSourceNameWidth();

	void ILayoutSurface.SyncLyricsText()
	{
		SyncLyricsTextBrush();
		LyricsHost.UpdateLayout();
		LyricsNextText.UpdateLayout();
	}

	void ILayoutSurface.StopLyricsCube() => StopLyricsCube(removeGhost: true);

	void ILayoutSurface.CompleteParkedDismiss() => _viewModel.CompleteParkedDismiss();

	void ILayoutSurface.OnParkedOpened(bool playPlay, double chip)
	{
		_parkedOpen = true;
		_playPlayOpen = playPlay;
		_parkedChipTarget = chip;
		if (playPlay)
		{
			_viewModel.ApplyPlayPlayCompositeWidth(chip);
			if (!_transitionApplying)
			{
				ScheduleSideMorph();
			}
		}
		else
		{
			_viewModel.ApplyParkedCompositeWidth(chip);
		}
		_taskbarHost?.FlushRegion();
	}

	void ILayoutSurface.OnParkedClosed()
	{
		_parkedOpen = false;
		_playPlayOpen = false;
		_viewModel.ApplyParkedCompositeWidth(null);
	}

	void ILayoutSurface.PrepareParkedChrome(bool playPlay)
	{
		_parkedChipTarget = MeasureParkedListWidthClamped();
		_playPlayOpen = playPlay;
		ApplyLyricsPrimaryChrome(lyricsChrome: false, collapseParked: false);
		SyncParkedListAlignment(playPlay);
		SnapChipVolumeHosts();
		SyncChipMetaWidths(animate: false);
	}

	void ILayoutSurface.ApplyPlayPlaySideFrame(double t, double chipWidth, double shellWidth)
	{
		List<SideSessionViewModel> sides = _layoutMorphSides
			?? ParkedList.Items.OfType<SideSessionViewModel>().ToList();
		if (sides.Count == 0)
		{
			return;
		}
		_layoutMorphSides ??= sides;
		_layoutMorphFrom ??= sides.Select(s => s.ExpandProgress).ToArray();
		_layoutMorphTo ??= sides.Select(s => s.ShowExpandedMeta && _viewModel.IsPlayPlay ? 1.0 : 0.0).ToArray();
		_layoutMorphMeta ??= sides.Select(s => s.ShowExpandedMeta ? MediaViewModel.PlayPlayMetaWidth : 0.0).ToArray();
		double[] from = _layoutMorphFrom;
		double[] to = _layoutMorphTo;
		double[] meta = _layoutMorphMeta;
		ApplySideFrame(sides, from, to, meta, t, chipWidth, shellWidth);
		_parkedChipTarget = chipWidth;
		_parkedOpen = true;
	}

	void ILayoutSurface.OnPlayPlayMorphCompleted(bool expand, double chip)
	{
		_layoutMorphSides = null;
		_layoutMorphFrom = null;
		_layoutMorphTo = null;
		_layoutMorphMeta = null;
		_parkedChipTarget = chip;
		_playPlayOpen = expand;
		_parkedOpen = true;
		SealParkedReveal(1.0);
		if (expand)
		{
			_viewModel.ApplyPlayPlayCompositeWidth(chip);
		}
		else
		{
			_viewModel.ApplyParkedCompositeWidth(chip);
		}
		CompleteSideMorphClock();
	}

	void ILayoutSurface.AnimatePairName(bool collapse) =>
		AnimateSourceNameForPair(pair: collapse, animate: true, MotionTiming.NamePairMs);

	void ILayoutSurface.SettleColdStart() => SettleColdStartLayout();

	void ILayoutSurface.ResetSwapVisuals()
	{
		ResetSwapVisuals();
		SwapOverlay.Children.Clear();
		RestoreSwapMediaFaces();
	}

	private LayoutFrame CaptureLayoutFrame()
	{
		double shell = WidgetRoot.Width > 1.0
			? WidgetRoot.Width
			: (_taskbarHost?.DesiredWidgetWidthDip ?? LayoutShellMath.SoloWidth);
		double left = Canvas.GetLeft(WidgetRoot);
		double anchor = double.IsNaN(left) ? double.NaN : left + shell;
		double parked = Math.Clamp(ParkedReveal, 0.0, 1.0);
		if (parked < 0.01 && ParkedHost.ActualWidth > 1.0)
		{
			parked = 1.0;
		}
		double chip = _parkedChipTarget > 1.0 ? _parkedChipTarget : Math.Max(ParkedHost.ActualWidth, 0.0);
		double divider = ParkedDividerWidth > 0.0
			? Math.Clamp(ParkedDivider.ActualWidth / ParkedDividerWidth, 0.0, 1.0)
			: 0.0;
		double name = _pairNameCollapsed ? 0.0 : ReadSourceNameWidth(MeasureSourceNameWidth());
		double widgetReveal = _taskbarHost?.RevealFraction ?? (_widgetShown ? 1.0 : 0.0);
		return new LayoutFrame
		{
			ShellWidth = shell,
			AnchorRight = anchor,
			ParkedReveal = parked,
			ParkedChipTarget = chip,
			DividerReveal = divider,
			RailReveal = _lyricsRailReveal,
			NameWidth = name,
			WidgetReveal = widgetReveal,
		};
	}

	private void ApplyLayoutFrame(LayoutFrame frame)
	{
		double parked = Math.Clamp(frame.ParkedReveal, 0.0, 1.0);
		double chip = Math.Max(0.0, frame.ParkedChipTarget);
		_parkedChipTarget = chip;
		_suppressParkedReveal = true;
		BeginAnimation(ParkedRevealProperty, null);
		SetValue(ParkedRevealProperty, parked);
		_suppressParkedReveal = false;
		ParkedHost.Width = chip * parked;
		double divider = Math.Clamp(frame.DividerReveal, 0.0, 1.0);
		ParkedDivider.Width = ParkedDividerWidth * divider;
		ParkedDivider.Margin = new Thickness(0.0);
		double parkedOpacity = Math.Clamp(parked * 2.0, 0.0, 1.0);
		ParkedHost.Opacity = parkedOpacity;
		ParkedDivider.Opacity = Math.Clamp(divider * 2.0, 0.0, 1.0);
		_parkedOpen = parked > 0.01;
		ParkedHost.IsHitTestVisible = _parkedOpen;

		double rail = Math.Clamp(frame.RailReveal, 0.0, 1.0);
		_lyricsRailReveal = rail;
		LyricsRailHost.Width = LayoutShellMath.LyricsRailWidth * rail;
		LyricsRailHost.Opacity = Math.Clamp(rail * 2.0, 0.0, 1.0);
		LyricsRailHost.IsHitTestVisible = rail > 0.5;

		SourceNameHost.BeginAnimation(FrameworkElement.WidthProperty, null);
		SourceNameHost.Width = Math.Max(0.0, frame.NameWidth);
		SourceText.Opacity = 1.0;
		_pairNameCollapsed = frame.NameWidth < 0.5;

		double shell = LayoutShellMath.ClampShell(frame.ShellWidth);
		WidgetRoot.Width = shell;
		if (_taskbarHost != null)
		{
			_taskbarHost.DesiredWidgetWidthDip = shell;
		}
		if (!double.IsNaN(frame.AnchorRight))
		{
			_lyricsLayoutAnchorRight = frame.AnchorRight;
			Canvas.SetLeft(WidgetRoot, frame.AnchorRight - shell);
		}
		else
		{
			_lyricsLayoutAnchorRight = double.NaN;
		}

		double reveal = Math.Clamp(frame.WidgetReveal, 0.0, 1.0);
		if (_taskbarHost != null)
		{
			_taskbarHost.RevealFraction = reveal;
		}
		WidgetRoot.Opacity = 1.0;
		_widgetShift.X = (1.0 - reveal) * LayoutShellMath.WidgetRevealShift;
		WidgetContent.Opacity = 1.0;
		DismissIcon.Opacity = 0.0;
		_widgetShown = reveal > 0.5;
		_widgetVisibilityBusy = false;
		_lyricsPrimaryReady = _viewModel.IsLyricsMode && _viewModel.HasSession;
	}

	private LayoutHooks BuildHooks(bool? fromPlayPlay = null, bool? fromParked = null) => new()
	{
		SetLyricsModeAsync = enabled => _viewModel.SetLyricsModeAsync(enabled),
		WaitForLyricsReadyAsync = () => _viewModel.WaitForLyricsReadyAsync(),
		ShowVideoNoLyricsStatus = () => _viewModel.ShowVideoNoLyricsStatus(),
		CommitDeferredLyricsDisplay = () => _viewModel.CommitDeferredLyricsDisplay(),
		CommitLyricsSourceRestart = () => _viewModel.CommitLyricsSourceRestart(),
		CommitDemoteLayout = () => _viewModel.CommitDemoteLayout(),
		HasSession = _viewModel.HasSession,
		IsLyricsMode = _viewModel.IsLyricsMode,
		IsVideo = _viewModel.IsVideo,
		IsPlayPlay = _viewModel.IsPlayPlay,
		ShowParkedRail = _viewModel.ShowParkedRail,
		FromPlayPlay = fromPlayPlay ?? false,
		FromParked = fromParked ?? false,
		LyricsNextLine = _viewModel.LyricsNextLine,
		Live = () => (_viewModel.HasSession, _viewModel.ShowParkedRail, _viewModel.IsPlayPlay, _viewModel.IsLyricsMode, _viewModel.IsVideo),
	};

	private async Task RunDirectorAsync(IEnumerable<IMotionPhase> phases, bool lockShell = true)
	{
		_lyricsSequenceBusy = true;
		_revealAnimating = true;
		if (lockShell)
		{
			_viewModel.LockLyricsShell(locked: true);
		}
		try
		{
			await Layout.RunAsync(phases);
		}
		finally
		{
			LayoutFrame end = Layout.Current;
			_parkedChipTarget = end.ParkedChipTarget;
			_parkedOpen = end.ParkedReveal > 0.01;
			_playPlayOpen = _viewModel.IsPlayPlay && _parkedOpen;
			_lyricsRailReveal = end.RailReveal;
			_lyricsPrimaryReady = _viewModel.IsLyricsMode && _viewModel.HasSession;
			_pairNameCollapsed = end.NameWidth < 0.5;
			_widgetShown = end.WidgetReveal > 0.5;
			ClearLyricsLayoutAnchor();
			if (lockShell)
			{
				_viewModel.LockLyricsShell(locked: false, applyWidth: false);
			}
			if (_viewModel.IsLyricsMode)
			{
				_viewModel.PublishWidgetWidth(end.ShellWidth);
			}
			else if (_parkedOpen && end.ParkedChipTarget > 1.0)
			{
				if (_viewModel.IsPlayPlay || _playPlayOpen)
				{
					_viewModel.ApplyPlayPlayCompositeWidth(end.ParkedChipTarget);
				}
				else
				{
					_viewModel.ApplyParkedCompositeWidth(end.ParkedChipTarget);
				}
			}
			_lyricsSequenceBusy = false;
			_revealAnimating = false;
			_widgetVisibilityBusy = false;
			FinishLyricsSequenceChrome();
			SyncLyricsMenuCheck();
		}
	}

	private Task RunParkedMotionAsync(
		bool open,
		bool animate,
		bool completeDismiss = true,
		bool keepDividerOnClose = false,
		RightChipBase closedBase = RightChipBase.Single)
	{
		if (open)
		{
			SnapChipVolumeHosts();
			SyncChipMetaWidths(animate: false);
			if (_parkedChipTarget < 1.0)
			{
				_parkedChipTarget = MeasureParkedListWidthClamped();
			}
		}
		else if (_parkedChipTarget < 1.0)
		{
			_parkedChipTarget = Math.Max(ParkedHost.ActualWidth, 72.0);
		}
		return RunDirectorAsync(
			LayoutScenarios.ParkedToggle(
				CaptureLayoutFrame(),
				this,
				BuildHooks(),
				open,
				animate && _layoutReady,
				completeDismiss,
				keepDividerOnClose,
				closedBase),
			lockShell: false);
	}

	private Task RunWidgetWipeAsync(bool show)
	{
		DismissIcon.Opacity = 0.0;
		DismissIconArt.Source = null;
		DismissIconGlyph.Opacity = 0.0;
		IReadOnlyList<IMotionPhase> phases = LayoutScenarios.WidgetWipe(CaptureLayoutFrame(), show);
		return phases.Count == 0 ? Task.CompletedTask : RunDirectorAsync(phases, lockShell: false);
	}

	private Task RunLyricsEnterInPlaceMotionAsync(bool videoNotice) =>
		RunDirectorAsync(LayoutScenarios.LyricsEnterInPlace(
			CaptureLayoutFrame(), this, BuildHooks(fromParked: _parkedOpen || ParkedReveal > 0.01), videoNotice));

	private async Task RunPlayPlayMorphMotionAsync(bool animate)
	{
		if (!_viewModel.ShowParkedRail || ParkedList.Items.Count == 0)
		{
			return;
		}

		double parkedFrom = !double.IsNaN(ParkedHost.Width) && ParkedHost.Width > 1.0
			? ParkedHost.Width
			: (ParkedHost.ActualWidth > 1.0 ? ParkedHost.ActualWidth : _parkedChipTarget);
		if (parkedFrom < 1.0)
		{
			await RunParkedMotionAsync(open: true, animate);
			return;
		}

		SnapChipVolumeHosts();
		SyncChipMetaWidths(animate: false);
		ParkedList.UpdateLayout();
		double chipTo = Math.Max(1.0, Math.Ceiling(MeasureParkedListWidth()));
		bool expand = _viewModel.IsPlayPlay;
		double shellFrom = WidgetRoot.Width > 1.0 ? WidgetRoot.Width : (_taskbarHost?.DesiredWidgetWidthDip ?? LayoutShellMath.SoloWidth);
		double shellTo = expand
			? LayoutShellMath.PlayPlayComposite(chipTo)
			: LayoutShellMath.PausePlayComposite(1.0, chipTo);

		await RunDirectorAsync(
			LayoutScenarios.PlayPlayMorph(CaptureLayoutFrame(), this, expand, animate && _layoutReady, parkedFrom, chipTo, shellFrom, shellTo),
			lockShell: false);
	}

	private Task RequestPresentationStateAsync(
		TransitionIntent intent = TransitionIntent.StateChanged,
		bool? animate = null)
		=> RequestTransitionStateAsync(_viewModel.PresentationState, intent, animate);

	private Task RequestTransitionStateAsync(
		WidgetState target,
		TransitionIntent intent = TransitionIntent.StateChanged,
		bool? animate = null)
	{
		if (!_layoutReady && intent != TransitionIntent.ColdStart)
		{
			return Task.CompletedTask;
		}
		return Transitions.RequestAsync(new TransitionRequest(
			target,
			intent,
			animate ?? _layoutReady));
	}

	private async Task RunTransitionPlanAsync(TransitionPlan plan)
	{
		_transitionApplying = true;
		try
		{
			if (plan.Intent == TransitionIntent.LyricsTrackRefresh)
			{
				await RunDirectorAsync(
					LayoutScenarios.LyricsTrackRefresh(CaptureLayoutFrame(), this, BuildHooks()));
				return;
			}
			if (plan.Intent == TransitionIntent.LyricsSourceRestart)
			{
				await RunDirectorAsync(
					LayoutScenarios.LyricsSourceRestart(CaptureLayoutFrame(), this, BuildHooks()));
				return;
			}
			foreach (TransitionPrimitive step in plan.Steps)
			{
				switch (step)
				{
					case TransitionPrimitive.HideWholeWidget:
						await RunWidgetWipeAsync(show: false);
						break;
					case TransitionPrimitive.ShowWholeWidget:
						await RunWidgetWipeAsync(show: true);
						break;
					case TransitionPrimitive.ChangeRightBase:
						await RunDirectorAsync(
							LayoutScenarios.RightBase(
								CaptureLayoutFrame(),
								this,
								plan.To.RightBase,
								animate: true),
							lockShell: false);
						break;
					case TransitionPrimitive.ChangeRightBaseWithDivider:
						await RunDirectorAsync(
							LayoutScenarios.RightBaseWithDivider(
								CaptureLayoutFrame(),
								this,
								plan.To.RightBase),
							lockShell: false);
						break;
					case TransitionPrimitive.ChangeRightBaseWithChip:
						await RunDirectorAsync(
							LayoutScenarios.RightBaseWithChip(
								CaptureLayoutFrame(),
								this,
								plan.To.RightBase,
								Math.Max(1.0, ParkedHost.ActualWidth)),
							lockShell: false);
						break;
					case TransitionPrimitive.MorphLeftChip:
						await RunLeftChipMorphAsync(plan.To);
						break;
					case TransitionPrimitive.HideChip:
						await RunParkedMotionAsync(
							open: false,
							animate: true,
							completeDismiss: !plan.To.Left.HasValue,
							keepDividerOnClose: plan.Steps.Contains(
								TransitionPrimitive.ChangeRightBaseWithDivider),
							closedBase: plan.From.RightBase);
						break;
					case TransitionPrimitive.ShowChip:
						LeftChipSurface.SetPlaybackProgress(
							plan.To.Mode == WidgetMode.PlayPlay ? 1.0 : 0.0);
						await RunParkedMotionAsync(open: true, animate: true);
						break;
					case TransitionPrimitive.ShowLyricsChip:
						await RunLyricsEnterInPlaceMotionAsync(videoNotice: false);
						break;
					case TransitionPrimitive.PrepareLyricsChip:
						await RunDirectorAsync(
							LayoutScenarios.PrepareLyricsHidden(
								CaptureLayoutFrame(),
								this,
								BuildHooks()));
						break;
					case TransitionPrimitive.ShowVideoNotice:
						await RunDirectorAsync(
							LayoutScenarios.VideoNotice(CaptureLayoutFrame(), this, BuildHooks()));
						break;
					case TransitionPrimitive.HideLyricsChip:
						if (_lyricsRailReveal > 0.01)
						{
							await RunDirectorAsync(
								LayoutScenarios.HideLyricsChip(
									CaptureLayoutFrame(),
									this,
									plan.To.RightBase));
						}
						break;
					case TransitionPrimitive.Hold:
					case TransitionPrimitive.HideVideoNotice:
						// Included in ShowVideoNotice's reusable scenario.
						break;
					case TransitionPrimitive.Gap:
						await Task.Delay(MotionTiming.GapMs);
						break;
					case TransitionPrimitive.CommitState:
						CommitTransitionState(plan);
						break;
					case TransitionPrimitive.SnapState:
						SettleColdStartLayout();
						break;
					case TransitionPrimitive.SwapChipContentCube:
						if (_pendingPrimarySwap is { } swap)
						{
							_pendingPrimarySwap = null;
							await RunPrimarySwapAnimationAsync(swap);
						}
						break;
					case TransitionPrimitive.ReplaceChipContent:
						// Content presenters are data-bound; their shared cube/track clocks
						// remain content-only and do not compete with structural geometry.
						break;
				}
			}
		}
		finally
		{
			_transitionApplying = false;
			if (_layoutReady && _viewModel.PresentationState != plan.To)
			{
				_ = RequestPresentationStateAsync();
			}
		}
	}

	private void CommitTransitionState(TransitionPlan plan)
	{
		if (plan.Intent == TransitionIntent.Demote)
		{
			_viewModel.CommitDemoteLayout();
		}
		else if (plan.Intent == TransitionIntent.LyricsSourceRestart)
		{
			_viewModel.CommitLyricsSourceRestart();
		}

		SyncParkedListAlignment(plan.To.Mode == WidgetMode.PlayPlay);
		LeftChipSurface.SetReveal(plan.To.Left.HasValue ? 1.0 : 0.0);
		RightChipSurface.SetReveal(plan.To.Right.HasValue ? 1.0 : 0.0);
	}

	private Task RunLeftChipMorphAsync(WidgetState target)
	{
		SideSessionViewModel? side = _viewModel.SideSessions.FirstOrDefault();
		if (side == null)
		{
			return Task.CompletedTask;
		}

		double chipFrom = Math.Max(1.0, ParkedHost.ActualWidth > 1.0
			? ParkedHost.ActualWidth
			: _parkedChipTarget);
		double metaFrom = side.MetaRailWidth;
		double metaTo = side.ShowExpandedMeta ? side.MeasuredMetaRailWidth : 0.0;
		double chipTo = Math.Max(1.0, chipFrom + metaTo - metaFrom);
		double shellFrom = WidgetRoot.Width > 1.0
			? WidgetRoot.Width
			: LayoutShellMath.Composite(target.RightBase, chipFrom);
		double shellTo = LayoutShellMath.Composite(target.RightBase, chipTo);
		bool expand = target.Mode == WidgetMode.PlayPlay;
		return RunDirectorAsync(
			LayoutScenarios.LeftChipMorph(
				CaptureLayoutFrame(),
				this,
				expand,
				chipFrom,
				chipTo,
				shellFrom,
				shellTo),
			lockShell: false);
	}

	private sealed class PrimaryChipSurface : IChipSurface
	{
		private readonly MainWindow _owner;

		public PrimaryChipSurface(MainWindow owner) => _owner = owner;

		public ChipSlot Slot => ChipSlot.Right;

		public void SetReveal(double progress)
		{
			_owner.SingleHost.Opacity = Math.Clamp(progress, 0.0, 1.0);
			_owner.SingleHost.IsHitTestVisible = progress > 0.5;
		}

		public void SetPlaybackProgress(double progress)
		{
			// The primary template binds its icon directly to VM playback state.
		}
	}

	private sealed class SideChipSurface : IChipSurface
	{
		private readonly MainWindow _owner;

		public SideChipSurface(MainWindow owner) => _owner = owner;

		public ChipSlot Slot => ChipSlot.Left;

		public void SetReveal(double progress)
		{
			_owner.ParkedHost.IsHitTestVisible = progress > 0.5;
		}

		public void SetPlaybackProgress(double progress)
		{
			SideSessionViewModel? side = _owner._viewModel.SideSessions.FirstOrDefault();
			if (side == null)
			{
				return;
			}
			side.ExpandProgress = Math.Clamp(progress, 0.0, 1.0);
			side.MetaRailWidth = side.MeasuredMetaRailWidth * side.ExpandProgress;
		}
	}
}
