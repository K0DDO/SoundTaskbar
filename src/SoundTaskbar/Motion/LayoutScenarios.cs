using System.Windows.Media.Animation;

namespace SoundTaskbar.Motion;

/// <summary>Pure scenario builders — reusable anywhere a surface + hooks exist.</summary>
public static class LayoutScenarios
{
	public static IReadOnlyList<IMotionPhase> ParkedToggle(
		LayoutFrame from,
		ILayoutSurface surface,
		LayoutHooks hooks,
		bool open,
		bool animate,
		bool completeDismiss = true,
		bool keepDividerOnClose = false,
		ViewModels.RightChipBase closedBase = ViewModels.RightChipBase.Single)
	{
		if (!open && from.ParkedReveal < 0.01 && from.DividerReveal < 0.01)
		{
			return new[]
			{
				Motion.Do(() =>
				{
					if (completeDismiss)
					{
						surface.CompleteParkedDismiss();
					}
					surface.OnParkedClosed();
				}),
				Motion.Snap(from.With(
					parkedReveal: 0.0,
					parkedChipTarget: 0.0,
					dividerReveal: 0.0,
					shellWidth: LayoutShellMath.RightBaseWidth(closedBase),
					railReveal: 0.0,
					anchorRight: double.NaN)),
			};
		}

		double chip = open ? Math.Max(1.0, surface.MeasureParkedChip()) : Math.Max(1.0, from.ParkedChipTarget);
		bool playPlay = open && hooks.IsPlayPlay;
		ViewModels.RightChipBase activeBase = open
			? (playPlay ? ViewModels.RightChipBase.PlayPlay : ViewModels.RightChipBase.PausedPlay)
			: closedBase;
		double baseWidth = LayoutShellMath.RightBaseWidth(activeBase);
		// Matrix: right base is already set; chip open/close only adds/removes left chip + divider.
		double shellTo = open
			? LayoutShellMath.Composite(activeBase, chip)
			: (keepDividerOnClose
				? baseWidth + LayoutShellMath.DividerWidth
				: LayoutShellMath.RightBaseWidth(closedBase));
		LayoutFrame to = from.With(
			shellWidth: shellTo,
			parkedReveal: open ? 1.0 : 0.0,
			parkedChipTarget: chip,
			dividerReveal: open || keepDividerOnClose ? 1.0 : 0.0,
			railReveal: 0.0,
			anchorRight: double.NaN);

		if (!animate)
		{
			return new[]
			{
				Motion.Snap(to),
				Motion.Do(() =>
				{
					if (open)
					{
						surface.OnParkedOpened(playPlay, chip);
					}
					else
					{
						if (completeDismiss)
						{
							surface.CompleteParkedDismiss();
						}
						surface.OnParkedClosed();
					}
				}),
			};
		}

		var phases = new List<IMotionPhase>();
		if (open)
		{
			LayoutFrame dividerOpen = from.With(
				shellWidth: baseWidth + LayoutShellMath.DividerWidth,
				parkedReveal: 0.0,
				parkedChipTarget: chip,
				dividerReveal: 1.0,
				railReveal: 0.0,
				anchorRight: double.NaN);
			if (from.DividerReveal < 0.99)
			{
				phases.Add(Motion.Lerp(
					dividerOpen,
					LayoutChannels.Shell | LayoutChannels.Divider,
					MotionTiming.PhaseMs,
					EasingMode.EaseOut));
				phases.Add(Motion.Gap());
			}
			phases.Add(Motion.Lerp(
				to,
				LayoutChannels.Shell | LayoutChannels.Parked,
				MotionTiming.ParkedMs,
				EasingMode.EaseOut));
		}
		else
		{
			LayoutFrame chipHidden = from.With(
				shellWidth: baseWidth + LayoutShellMath.DividerWidth,
				parkedReveal: 0.0,
				parkedChipTarget: chip,
				dividerReveal: 1.0,
				railReveal: 0.0,
				anchorRight: double.NaN);
			phases.Add(Motion.Lerp(
				chipHidden,
				LayoutChannels.Shell | LayoutChannels.Parked,
				MotionTiming.ParkedMs,
				EasingMode.EaseIn));
			if (!keepDividerOnClose)
			{
				phases.Add(Motion.Gap());
				phases.Add(Motion.Lerp(
					to,
					LayoutChannels.Shell | LayoutChannels.Divider,
					MotionTiming.PhaseMs,
					EasingMode.EaseIn));
			}
		}
		phases.Add(Motion.Do(() =>
		{
			if (open)
			{
				surface.OnParkedOpened(playPlay, chip);
			}
			else
			{
				if (completeDismiss)
				{
					surface.CompleteParkedDismiss();
				}
				surface.OnParkedClosed();
			}
		}));
		return phases;
	}

	public static IReadOnlyList<IMotionPhase> RightBase(
		LayoutFrame from,
		ILayoutSurface surface,
		ViewModels.RightChipBase state,
		bool animate)
	{
		double name = state == ViewModels.RightChipBase.PlayPlay
			? 0.0
			: surface.MeasureSourceName();
		LayoutFrame to = from.With(
			shellWidth: LayoutShellMath.RightBaseWidth(state),
			parkedReveal: 0.0,
			dividerReveal: 0.0,
			railReveal: 0.0,
			nameWidth: name,
			anchorRight: double.NaN);
		return animate
			? new[]
			{
				Motion.Lerp(
					to,
					LayoutChannels.Shell | LayoutChannels.Parked | LayoutChannels.Divider | LayoutChannels.Rail | LayoutChannels.Name,
					MotionTiming.PhaseMs),
			}
			: new[] { Motion.Snap(to) };
	}

	public static IReadOnlyList<IMotionPhase> RightBaseWithChip(
		LayoutFrame from,
		ILayoutSurface surface,
		ViewModels.RightChipBase state,
		double chipWidth)
	{
		LayoutFrame to = from.With(
			shellWidth: LayoutShellMath.Composite(state, chipWidth),
			parkedReveal: 1.0,
			parkedChipTarget: chipWidth,
			dividerReveal: 1.0,
			nameWidth: state == ViewModels.RightChipBase.PlayPlay
				? 0.0
				: surface.MeasureSourceName(),
			anchorRight: double.NaN);
		return new[]
		{
			Motion.Lerp(
				to,
				LayoutChannels.Shell | LayoutChannels.Name,
				MotionTiming.PhaseMs),
		};
	}

	public static IReadOnlyList<IMotionPhase> RightBaseWithDivider(
		LayoutFrame from,
		ILayoutSurface surface,
		ViewModels.RightChipBase state)
	{
		LayoutFrame to = from.With(
			shellWidth: LayoutShellMath.RightBaseWidth(state) + LayoutShellMath.DividerWidth,
			parkedReveal: 0.0,
			dividerReveal: 1.0,
			railReveal: 0.0,
			nameWidth: state == ViewModels.RightChipBase.PlayPlay
				? 0.0
				: surface.MeasureSourceName(),
			anchorRight: double.NaN);
		return new[]
		{
			Motion.Lerp(
				to,
				LayoutChannels.Shell | LayoutChannels.Name,
				MotionTiming.PhaseMs),
		};
	}

	public static IReadOnlyList<IMotionPhase> LeftChipMorph(
		LayoutFrame from,
		ILayoutSurface surface,
		bool expand,
		double chipFrom,
		double chipTo,
		double shellFrom,
		double shellTo)
	{
		return new[]
		{
			Motion.Do(() => surface.ApplyPlayPlaySideFrame(0.0, chipFrom, shellFrom)),
			Motion.Progress(MotionTiming.PlayPlayHalfMs * 2, t =>
			{
				double chip = chipFrom + (chipTo - chipFrom) * t;
				double shell = shellFrom + (shellTo - shellFrom) * t;
				surface.ApplyPlayPlaySideFrame(t, chip, shell);
			}, () =>
			{
				surface.ApplyPlayPlaySideFrame(1.0, chipTo, shellTo);
				surface.OnPlayPlayMorphCompleted(expand, chipTo);
			}),
			Motion.Snap(from.With(
				shellWidth: shellTo,
				parkedReveal: 1.0,
				parkedChipTarget: chipTo,
				dividerReveal: 1.0,
				anchorRight: double.NaN)),
		};
	}

	/// <summary>
	/// Matrix A5/A7/V7/V9: wait until lyrics are ready (unless already awaited during base shrink),
	/// ensure divider, then slide lyrics chip out. Right-base geometry is a prior matrix step.
	/// </summary>
	public static IReadOnlyList<IMotionPhase> ShowLyricsChip(
		LayoutFrame from,
		ILayoutSurface surface,
		LayoutHooks hooks,
		bool videoNotice,
		bool skipWait = false)
	{
		double primary = LayoutShellMath.RightBaseWidth(ViewModels.RightChipBase.PlayPlay);
		LayoutFrame atDivider = from.With(
			shellWidth: primary + LayoutShellMath.DividerWidth,
			parkedReveal: 0.0,
			dividerReveal: 1.0,
			railReveal: 0.0,
			nameWidth: 0.0,
			anchorRight: double.NaN);
		LayoutFrame railOpen = atDivider.With(
			shellWidth: LayoutShellMath.LyricsComposite(primary, 1.0),
			dividerReveal: 0.0,
			railReveal: 1.0);

		var phases = new List<IMotionPhase>
		{
			Motion.Do(async _ =>
			{
				if (videoNotice)
				{
					hooks.ShowVideoNoLyricsStatus?.Invoke();
				}
				else if (!skipWait && hooks.WaitForLyricsReadyAsync != null)
				{
					await hooks.WaitForLyricsReadyAsync();
				}
				if (!hooks.HasSession || !hooks.IsLyricsMode)
				{
					return;
				}
				surface.SyncLyricsText();
			}),
		};
		if (from.DividerReveal < 0.99 || from.RailReveal > 0.01)
		{
			phases.Add(Motion.Lerp(
				atDivider,
				LayoutChannels.Shell | LayoutChannels.Divider | LayoutChannels.Rail | LayoutChannels.Parked | LayoutChannels.Name,
				MotionTiming.PhaseMs,
				EasingMode.EaseOut));
			phases.Add(Motion.Gap());
		}
		phases.Add(Motion.Lerp(
			railOpen,
			LayoutChannels.Shell | LayoutChannels.Divider | LayoutChannels.Rail,
			MotionTiming.ParkedMs,
			EasingMode.EaseOut));
		return phases;
	}

	/// <summary>
	/// Matrix A6/A8: frozen lyrics (or notice) slides into the divider; then the divider hides
	/// unless another left chip follows (V9/V10/V12/V14 keep it).
	/// </summary>
	public static IReadOnlyList<IMotionPhase> HideLyricsChip(
		LayoutFrame from,
		ILayoutSurface surface,
		ViewModels.RightChipBase currentBase,
		bool keepDivider)
	{
		double baseWidth = LayoutShellMath.RightBaseWidth(currentBase);
		LayoutFrame atDivider = from.With(
			shellWidth: baseWidth + LayoutShellMath.DividerWidth,
			parkedReveal: 0.0,
			dividerReveal: 1.0,
			railReveal: 0.0,
			anchorRight: double.NaN);
		var phases = new List<IMotionPhase> { Motion.Do(surface.StopLyricsCube) };
		if (from.RailReveal > 0.01)
		{
			phases.Add(Motion.Lerp(
				atDivider,
				LayoutChannels.Shell | LayoutChannels.Divider | LayoutChannels.Rail | LayoutChannels.Parked,
				MotionTiming.PhaseMs,
				EasingMode.EaseIn));
		}
		if (!keepDivider)
		{
			if (from.RailReveal > 0.01)
			{
				phases.Add(Motion.Gap());
			}
			phases.Add(Motion.Lerp(
				atDivider.With(shellWidth: baseWidth, dividerReveal: 0.0),
				LayoutChannels.Shell | LayoutChannels.Divider,
				MotionTiming.PhaseMs,
				EasingMode.EaseIn));
		}
		return phases;
	}

	/// <summary>
	/// Matrix V13 visual body: notice slides from divider, holds, slides back. Caller restores pair after.
	/// </summary>
	public static IReadOnlyList<IMotionPhase> VideoNotice(
		LayoutFrame from,
		ILayoutSurface surface,
		LayoutHooks hooks)
	{
		double primary = LayoutShellMath.RightBaseWidth(ViewModels.RightChipBase.PlayPlay);
		LayoutFrame closed = from.With(
			shellWidth: primary + LayoutShellMath.DividerWidth,
			parkedReveal: 0.0,
			dividerReveal: 1.0,
			railReveal: 0.0,
			nameWidth: 0.0,
			anchorRight: double.NaN);
		LayoutFrame open = closed.With(
			shellWidth: LayoutShellMath.LyricsComposite(primary, 1.0),
			dividerReveal: 0.0,
			railReveal: 1.0);
		return new IMotionPhase[]
		{
			Motion.Do(() =>
			{
				hooks.ShowVideoNoLyricsStatus?.Invoke();
				surface.SyncLyricsText();
			}),
			Motion.Lerp(open, LayoutChannels.Shell | LayoutChannels.Divider | LayoutChannels.Rail, MotionTiming.ParkedMs, EasingMode.EaseOut),
			Motion.Gap(MotionTiming.VideoNoticeHoldMs),
			Motion.Lerp(closed, LayoutChannels.Shell | LayoutChannels.Divider | LayoutChannels.Rail, MotionTiming.PhaseMs, EasingMode.EaseIn),
			Motion.Do(async _ =>
			{
				// End lyrics mode so coordinator's next coalesced target restores pause/play pair (V14).
				if (hooks.SetLyricsModeAsync != null)
				{
					await hooks.SetLyricsModeAsync(false);
				}
			}),
		};
	}

	public static IReadOnlyList<IMotionPhase> PrepareLyricsHidden(
		LayoutFrame from,
		ILayoutSurface surface,
		LayoutHooks hooks)
	{
		double primary = surface.LyricsPrimaryShell;
		LayoutFrame ready = from.With(
			shellWidth: LayoutShellMath.LyricsComposite(primary, 1.0),
			parkedReveal: 0.0,
			dividerReveal: 0.0,
			railReveal: 1.0,
			nameWidth: 0.0,
			widgetReveal: 0.0,
			anchorRight: double.NaN);
		return new IMotionPhase[]
		{
			Motion.Do(async _ =>
			{
				if (hooks.WaitForLyricsReadyAsync != null)
				{
					await hooks.WaitForLyricsReadyAsync();
				}
				if (hooks.HasSession && hooks.IsLyricsMode && !hooks.IsVideo)
				{
					surface.SyncLyricsText();
				}
			}),
			Motion.Snap(ready),
		};
	}

	public static IReadOnlyList<IMotionPhase> WidgetWipe(LayoutFrame from, bool show)
	{
		if (Math.Abs((show ? 1.0 : 0.0) - from.WidgetReveal) < 0.01)
		{
			return Array.Empty<IMotionPhase>();
		}
		double toReveal = show ? 1.0 : 0.0;
		int ms = (int)(MotionTiming.WipeMs * Math.Max(0.4, Math.Abs(toReveal - from.WidgetReveal)));
		return new[]
		{
			Motion.Lerp(from.With(widgetReveal: toReveal, anchorRight: double.NaN),
				LayoutChannels.WidgetReveal, ms, show ? EasingMode.EaseOut : EasingMode.EaseInOut),
		};
	}

	/// <summary>Same-mode lyrics track change: collapse rail, swap text, reopen. Not a structural matrix route.</summary>
	public static IReadOnlyList<IMotionPhase> LyricsTrackRefresh(LayoutFrame from, ILayoutSurface surface, LayoutHooks hooks)
	{
		double primary = surface.LyricsPrimaryShell;
		LayoutFrame closed = from.With(shellWidth: primary, railReveal: 0.0, anchorRight: from.AnchorRight);
		LayoutFrame open = from.With(shellWidth: LayoutShellMath.LyricsComposite(primary, 1.0), railReveal: 1.0, anchorRight: from.AnchorRight);
		return new[]
		{
			Motion.Do(surface.StopLyricsCube),
			Motion.Lerp(closed, LayoutChannels.Shell | LayoutChannels.Rail, MotionTiming.RailRefreshMs, EasingMode.EaseIn),
			Motion.Do(async _ =>
			{
				if (!hooks.HasSession || !hooks.IsLyricsMode)
				{
					return;
				}
				if (hooks.WaitForLyricsReadyAsync != null)
				{
					await hooks.WaitForLyricsReadyAsync();
				}
				if (!hooks.HasSession || !hooks.IsLyricsMode)
				{
					return;
				}
				hooks.CommitDeferredLyricsDisplay?.Invoke();
				surface.SyncLyricsText();
			}),
			Motion.Lerp(open, LayoutChannels.Shell | LayoutChannels.Rail, MotionTiming.RailRefreshMs, EasingMode.EaseOut),
		};
	}
}
