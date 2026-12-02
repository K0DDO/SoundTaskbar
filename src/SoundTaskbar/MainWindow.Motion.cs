using System.Windows;
using System.Windows.Controls;
using SoundTaskbar.Abstractions;
using SoundTaskbar.Motion;
using SoundTaskbar.ViewModels;

namespace SoundTaskbar;

/// <summary>WPF adapter: ILayoutSurface + thin runners over LayoutDirector / LayoutScenarios.</summary>
public partial class MainWindow : ILayoutSurface
{
	private LayoutDirector? _layout;
	private ITransitionRunner? _transitions;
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

	private ITransitionRunner Transitions =>
		_transitions ??= new TransitionRunner(WidgetState.Hidden, RunTransitionPlanAsync);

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

	void ILayoutSurface.StopLyricsCube() => ContentAnimator.StopLyricsCube(removeGhost: true);

	void ILayoutSurface.CompleteParkedDismiss() => _viewModel.CompleteParkedDismiss();

	void ILayoutSurface.OnParkedOpened(bool playPlay, double chip)
	{
		_parkedOpen = true;
		_playPlayOpen = playPlay;
		_parkedChipTarget = chip;
		if (playPlay)
		{
			_viewModel.ApplyPlayPlayCompositeWidth(chip);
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

		double mediaShell = LayoutShellMath.ClampShell(frame.ShellWidth);
		WidgetRoot.Width = mediaShell;
		PushTaskbarShellWidth(mediaShell);
		if (!double.IsNaN(frame.AnchorRight))
		{
			_lyricsLayoutAnchorRight = frame.AnchorRight;
			Canvas.SetLeft(WidgetRoot, frame.AnchorRight - mediaShell);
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
		// Block geometry has no motion — always snap to the final layout.
		_ = animate;
		return Transitions.RequestAsync(new TransitionRequest(
			target,
			intent,
			Animate: false));
	}

	private async Task RunTransitionPlanAsync(TransitionPlan plan)
	{
		// Never let a stale lyrics/director flag block mode switches.
		_lyricsSequenceBusy = false;
		_lyricsSequenceClock?.Cancel();
		_lyricsSequenceClock = null;

		PrimarySwapEventArgs? swap = null;
		_transitionApplying = true;
		WidgetState layoutTo = plan.To;
		try
		{
			if (plan.Intent is TransitionIntent.Demote or TransitionIntent.LyricsSourceRestart
				|| plan.Steps.Contains(TransitionPrimitive.CommitState))
			{
				CommitTransitionState(plan);
			}

			// After demote commit, snap live PresentationState. Only coerce Single → PausedPlay
			// when SMTC lied about primary paused (pair still open). Never coerce PlayPlay down
			// to PausedPlay — that stuck both-playing as paused+play after a flicker demote.
			if (plan.Intent == TransitionIntent.Demote)
			{
				layoutTo = _viewModel.PresentationState;
				if (layoutTo.Mode == WidgetMode.Single
				    && _viewModel.ShowParkedRail
				    && _viewModel.SideSessions.Count > 0
				    && !string.IsNullOrEmpty(_viewModel.PresentationState.Right?.SessionKey))
				{
					SideSessionViewModel side = _viewModel.SideSessions[0];
					layoutTo = new WidgetState(
						WidgetMode.PausedPlay,
						RightChipBase.PausedPlay,
						new ChipState(
							side.SessionKey,
							ChipSlot.Left,
							side.IsPlaying ? ChipPlayback.Playing : ChipPlayback.Paused),
						new ChipState(
							_viewModel.PresentationState.Right!.Value.SessionKey,
							ChipSlot.Right,
							ChipPlayback.Playing));
				}
			}

			// Stale Single/pair targets queued while lyrics is on must not close the text rail
			// (looked like "текст не найден" while LyricsCurrentLine still had content).
			if (_viewModel.IsLyricsMode && _viewModel.HasSession && layoutTo.Mode != WidgetMode.LyricsPlay)
			{
				layoutTo = _viewModel.PresentationState;
			}

			SnapBlockLayout(layoutTo);

			if (plan.Intent == TransitionIntent.Demote)
			{
				_viewModel.EndDemoteCommitNotify();
			}

			if (layoutTo.Left?.ContentKind == ChipContentKind.VideoNotice)
			{
				ScheduleVideoNoticeDismiss();
			}
			else
			{
				CancelVideoNoticeDismiss();
			}

			swap = _pendingPrimarySwap;
			_pendingPrimarySwap = null;
		}
		finally
		{
			if (plan.Intent == TransitionIntent.Demote)
			{
				_viewModel.EndDemoteCommitNotify();
			}
			_transitionApplying = false;
			// After demote, live state may already be PlayPlay again (SMTC flicker recovered).
			// Re-request so follow-up / empty-plan paths still expand the left chip.
			if (_layoutReady && _viewModel.PresentationState != layoutTo)
			{
				_ = RequestPresentationStateAsync();
			}
		}

		// Snap path skips LayoutScenarios.LyricsTrackRefresh — still must swap deferred lyrics text.
		if (plan.Intent == TransitionIntent.LyricsTrackRefresh)
		{
			await FinishLyricsTrackRefreshSnapAsync();
		}

		// Content cube runs after structural snap so PresentationState updates are not dropped.
		if (swap != null)
		{
			await ContentAnimator.RunPrimarySwapAsync(swap);
		}
	}

	private async Task FinishLyricsTrackRefreshSnapAsync()
	{
		if (!_viewModel.HasSession || !_viewModel.IsLyricsMode)
		{
			return;
		}
		await _viewModel.WaitForLyricsReadyAsync();
		if (!_viewModel.HasSession || !_viewModel.IsLyricsMode)
		{
			return;
		}
		_viewModel.CommitDeferredLyricsDisplay();
		SyncLyricsTextBrush();
	}

	private void SnapBlockLayout(WidgetState target)
	{
		if (target.Mode == WidgetMode.Hidden)
		{
			if (_viewModel.Discord.IsVisible)
			{
				ApplyDiscordOnlyLayout();
				return;
			}
			CancelVideoNoticeDismiss();
			_parkedOpen = false;
			_parkedChipTarget = 0.0;
			SealParkedReveal(0.0);
			SnapLyricsRail(0.0);
			SetMediaChromeVisible(true);
			ApplyShellWidth(MediaViewModel.SoloWidgetWidth);
			if (_taskbarHost != null)
			{
				_taskbarHost.RevealFraction = 0.0;
			}
			_widgetShown = false;
			_widgetShift.X = LayoutShellMath.WidgetRevealShift;
			return;
		}

		SetMediaChromeVisible(true);
		if (_viewModel.Discord.IsVisible)
		{
			SnapDiscordVolumeChrome();
		}

		if (_viewModel.IsLyricsMode && _viewModel.HasSession && target.Mode != WidgetMode.LyricsPlay)
		{
			target = _viewModel.PresentationState;
		}

		bool leftMedia = target.Left.HasValue && target.Left?.ContentKind == ChipContentKind.Media;
		bool playPlay = target.Mode == WidgetMode.PlayPlay;
		// Honor target only — never treat Single as pair while ShowParkedRail is still true
		// (that painted pause+pause: compact left ▶ + primary ▶ at pause+play width).
		bool pairMode = leftMedia && target.Mode is WidgetMode.PausedPlay or WidgetMode.PlayPlay;

		// Leaving LyricsPlay (or any non-lyrics target) must clear the text rail first.
		// The Single shortcut used to skip SettleColdStartLayout and left lyrics open while
		// shrinking the shell to SoloWidth — text stayed, song block looked removed.
		// Never close the rail while lyrics mode is still on (coalesced stale targets).
		if (target.Mode != WidgetMode.LyricsPlay && !_viewModel.IsLyricsMode)
		{
			_lyricsPrimaryReady = false;
			CloseLyricsRailVisual();
			ApplyLyricsPrimaryChrome(lyricsChrome: false, collapseParked: false);
			SyncLyricsTextBrush();
		}

		if (pairMode)
		{
			// One-shot pair settle: pin expand → measure → shell. Avoid SettleColdStartLayout
			// which PushTaskbarShellWidth before WidgetRoot, causing a wrong intermediate frame
			// after demote delay (play+play → pause+play).
			foreach (SideSessionViewModel side in _viewModel.SideSessions)
			{
				// PlayPlay mode always expands the left media chip; don't depend solely on
				// ShowExpandedMeta (can lag a frame behind PresentationState).
				if (playPlay && !side.ShowExpandedMeta)
				{
					side.ShowExpandedMeta = true;
				}
				bool expanded = playPlay && side.ShowExpandedMeta;
				side.ExpandProgress = expanded ? 1.0 : 0.0;
				side.MetaRailWidth = expanded ? side.MeasuredMetaRailWidth : 0.0;
			}
			LeftChipSurface.SetReveal(1.0);
			RightChipSurface.SetReveal(target.Right.HasValue ? 1.0 : 0.0);
			SyncParkedListAlignment(playPlay);
			SnapParkedChipAgainstDivider(playPlay);
			if (playPlay)
			{
				_viewModel.ApplyPlayPlayCompositeWidth(_parkedChipTarget);
			}
			else
			{
				_viewModel.ApplyParkedCompositeWidth(_parkedChipTarget);
			}
			SnapPausePlayVolumeChrome(collapsed: false);
			SnapPrimaryVolumeEditorChrome();
			ApplyChipMarqueeScrims();
			ApplyShellWidth(ResolveShellWidth(target));
		}
		else if (target.Mode == WidgetMode.Single)
		{
			// Target has no left chip — hide parked even if VM still has ShowParkedRail.
			_parkedOpen = false;
			_parkedChipTarget = 0.0;
			_playPlayOpen = false;
			SealParkedReveal(0.0);
			LeftChipSurface.SetPlaybackProgress(0.0);
			LeftChipSurface.SetReveal(0.0);
			RightChipSurface.SetReveal(target.Right.HasValue ? 1.0 : 0.0);
			SnapPausePlayVolumeChrome(collapsed: false);
			SnapPrimaryVolumeEditorChrome();
			ApplyShellWidth(MediaViewModel.SoloWidgetWidth);
		}
		else
		{
			SettleColdStartLayout();
			LeftChipSurface.SetPlaybackProgress(playPlay ? 1.0 : 0.0);
			LeftChipSurface.SetReveal(leftMedia ? 1.0 : 0.0);
			RightChipSurface.SetReveal(target.Right.HasValue ? 1.0 : 0.0);
			ApplyShellWidth(ResolveShellWidth(target));
		}

		if (_taskbarHost != null)
		{
			_taskbarHost.RevealFraction = 1.0;
		}
		_widgetShown = true;
		_widgetShift.X = 0.0;
		_taskbarHost?.FlushRegion();
	}

	private double ResolveShellWidth(WidgetState target) => target.Mode switch
	{
		WidgetMode.LyricsPlay => _viewModel.LyricsFullShellWidth,
		WidgetMode.PlayPlay => _viewModel.ComputePlayPlayCompositeWidth(Math.Max(1.0, _parkedChipTarget)),
		WidgetMode.PausedPlay => _viewModel.ComputeParkedCompositeWidth(Math.Max(1.0, _parkedChipTarget)),
		_ => MediaViewModel.SoloWidgetWidth,
	};

	private void ApplyShellWidth(double shell)
	{
		double mediaShell = shell < 1.0 ? 0.0 : LayoutShellMath.ClampShell(shell);
		double left = Canvas.GetLeft(WidgetRoot);
		double current = WidgetRoot.Width > 1.0 ? WidgetRoot.Width : mediaShell;
		if (!double.IsNaN(left) && mediaShell > 0.5)
		{
			Canvas.SetLeft(WidgetRoot, left + current - mediaShell);
		}
		WidgetRoot.Width = Math.Max(1.0, mediaShell);
		_viewModel.PublishWidgetWidth(mediaShell);
		PushTaskbarShellWidth(mediaShell);
	}

	private void CancelVideoNoticeDismiss() => _videoNoticeEpoch++;

	private async void ScheduleVideoNoticeDismiss()
	{
		int epoch = ++_videoNoticeEpoch;
		try
		{
			await Task.Delay(LyricsVideoNoticeHoldMs).ConfigureAwait(true);
			if (epoch != _videoNoticeEpoch || !_layoutReady)
			{
				return;
			}
			if (!_viewModel.IsLyricsMode || !_viewModel.IsVideo)
			{
				return;
			}
			await _viewModel.SetLyricsModeAsync(enabled: false).ConfigureAwait(true);
			if (epoch != _videoNoticeEpoch)
			{
				return;
			}
			await RequestPresentationStateAsync().ConfigureAwait(true);
		}
		catch
		{
			// Ignore teardown races while the window closes.
		}
	}

	private void CommitTransitionState(TransitionPlan plan)
	{
		if (plan.Intent == TransitionIntent.Demote)
		{
			// Roles are committed in OnPlayPlayDemoting; CommitDemoteLayout is idempotent.
			ParkedHost.BeginAnimation(FrameworkElement.WidthProperty, null);
			ParkedDivider.BeginAnimation(FrameworkElement.WidthProperty, null);
			_viewModel.CommitDemoteLayout();
			SyncParkedListAlignment(plan.To.Mode == WidgetMode.PlayPlay);
			RightChipSurface.SetReveal(plan.To.Right.HasValue ? 1.0 : 0.0);
			return;
		}
		if (plan.Intent == TransitionIntent.LyricsSourceRestart)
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
