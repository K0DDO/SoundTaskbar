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
		double shellTo = playPlay
			? LayoutShellMath.PlayPlayComposite(chip)
			: (open
				? LayoutShellMath.PausePlayComposite(1.0, chip)
				: LayoutShellMath.RightBaseWidth(closedBase));
		LayoutFrame to = from.With(
			shellWidth: !open && keepDividerOnClose
				? LayoutShellMath.RightBaseWidth(closedBase) + LayoutShellMath.DividerWidth
				: shellTo,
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

	public static IReadOnlyList<IMotionPhase> HideLyricsChip(
		LayoutFrame from,
		ILayoutSurface surface,
		ViewModels.RightChipBase targetBase)
	{
		LayoutFrame to = from.With(
			shellWidth: LayoutShellMath.RightBaseWidth(targetBase) + LayoutShellMath.DividerWidth,
			parkedReveal: 0.0,
			dividerReveal: 1.0,
			railReveal: 0.0,
			nameWidth: targetBase == ViewModels.RightChipBase.PlayPlay
				? 0.0
				: surface.MeasureSourceName(),
			anchorRight: double.NaN);
		return new IMotionPhase[]
		{
			Motion.Do(surface.StopLyricsCube),
			Motion.Lerp(
				to,
				LayoutChannels.Shell | LayoutChannels.Divider | LayoutChannels.Rail | LayoutChannels.Parked | LayoutChannels.Name,
				MotionTiming.PhaseMs,
				EasingMode.EaseIn),
		};
	}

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
			Motion.Lerp(open, LayoutChannels.Shell | LayoutChannels.Divider | LayoutChannels.Rail, MotionTiming.PhaseMs, EasingMode.EaseOut),
			Motion.Gap(MotionTiming.VideoNoticeHoldMs),
			Motion.Lerp(closed, LayoutChannels.Shell | LayoutChannels.Divider | LayoutChannels.Rail, MotionTiming.PhaseMs, EasingMode.EaseIn),
			Motion.Do(async _ =>
			{
				if (hooks.SetLyricsModeAsync != null)
				{
					await hooks.SetLyricsModeAsync(false);
				}
				if (hooks.AfterLyricsModeOff != null)
				{
					await hooks.AfterLyricsModeOff();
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

	public static IReadOnlyList<IMotionPhase> LyricsEnter(LayoutFrame from, ILayoutSurface surface, LayoutHooks hooks)
	{
		if (hooks.FromPlayPlay)
		{
			return LyricsEnterWipe(from, surface, hooks);
		}
		return LyricsEnterInPlace(from, surface, hooks, videoNotice: hooks.IsVideo);
	}

	public static IReadOnlyList<IMotionPhase> LyricsEnterWipe(LayoutFrame from, ILayoutSurface surface, LayoutHooks hooks)
	{
		double primary = surface.LyricsPrimaryShell;
		var phases = new List<IMotionPhase>
		{
			Motion.Lerp(from.With(widgetReveal: 0.0, anchorRight: double.NaN),
				LayoutChannels.WidgetReveal, MotionTiming.WipeMs, EasingMode.EaseInOut),
			Motion.Do(async ct =>
			{
				if (!hooks.HasSession || hooks.SetLyricsModeAsync == null)
				{
					return;
				}
				if (hooks.IsVideo)
				{
					hooks.ShowVideoNoLyricsStatus?.Invoke();
				}
				else if (hooks.WaitForLyricsReadyAsync != null)
				{
					await Task.WhenAny(hooks.WaitForLyricsReadyAsync(), Task.Delay(MotionTiming.LyricsReadyCapMs, ct));
				}
				surface.SyncLyricsText();
				surface.CompleteParkedDismiss();
				surface.OnParkedClosed();
			}),
		};

		LayoutFrame hidden = new LayoutFrame
		{
			ShellWidth = LayoutShellMath.LyricsComposite(primary, 1.0),
			AnchorRight = double.NaN,
			ParkedReveal = 0.0,
			ParkedChipTarget = 0.0,
			RailReveal = 1.0,
			NameWidth = 0.0,
			WidgetReveal = 0.0,
		};
		phases.Add(Motion.Snap(hidden));
		phases.Add(Motion.Lerp(hidden.With(widgetReveal: 1.0), LayoutChannels.WidgetReveal, MotionTiming.WipeMs, EasingMode.EaseOut));

		if (hooks.IsVideo)
		{
			phases.Add(Motion.Gap(MotionTiming.VideoNoticeHoldMs));
			phases.AddRange(LyricsExit(hidden.With(widgetReveal: 1.0), surface, hooks));
		}
		return phases;
	}

	public static IReadOnlyList<IMotionPhase> LyricsEnterInPlace(LayoutFrame from, ILayoutSurface surface, LayoutHooks hooks, bool videoNotice)
	{
		double primary = surface.LyricsPrimaryShell;
		double anchor = !double.IsNaN(from.AnchorRight) ? from.AnchorRight : double.NaN;
		if (double.IsNaN(anchor))
		{
			// host will pin on first Apply with computed left; scenarios may pass NaN
		}
		double chip = from.ParkedChipTarget > 1.0 ? from.ParkedChipTarget : Math.Max(1.0, surface.MeasureParkedChip());
		LayoutFrame settled = from.With(
			shellWidth: primary + (from.DividerReveal > 0.5 ? LayoutShellMath.DividerWidth : 0.0),
			parkedReveal: 0.0,
			parkedChipTarget: chip,
			railReveal: 0.0,
			nameWidth: 0.0,
			anchorRight: from.AnchorRight);

		var phases = new List<IMotionPhase>();
		if (from.ParkedReveal > 0.01 || hooks.FromParked)
		{
			phases.Add(Motion.Lerp(
				from.With(parkedReveal: 0.0, parkedChipTarget: chip, anchorRight: from.AnchorRight),
				LayoutChannels.Parked, MotionTiming.PhaseMs));
			phases.Add(Motion.Gap());
			phases.Add(Motion.Do(() =>
			{
				surface.CompleteParkedDismiss();
				surface.OnParkedClosed();
			}));
		}

		phases.Add(Motion.Lerp(settled, LayoutChannels.Shell | LayoutChannels.Name | LayoutChannels.Parked, MotionTiming.PhaseMs));
		phases.Add(Motion.Gap());
		phases.Add(Motion.Do(async _ =>
		{
			if (videoNotice)
			{
				hooks.ShowVideoNoLyricsStatus?.Invoke();
			}
			else if (hooks.WaitForLyricsReadyAsync != null)
			{
				await hooks.WaitForLyricsReadyAsync();
			}
			if (!hooks.HasSession || !hooks.IsLyricsMode)
			{
				return;
			}
			surface.SyncLyricsText();
		}));

		LayoutFrame railOpen = settled.With(
			shellWidth: LayoutShellMath.LyricsComposite(primary, 1.0),
			dividerReveal: 0.0,
			railReveal: 1.0,
			anchorRight: settled.AnchorRight);
		phases.Add(Motion.Lerp(
			railOpen,
			LayoutChannels.Shell | LayoutChannels.Divider | LayoutChannels.Rail,
			MotionTiming.PhaseMs,
			EasingMode.EaseOut));

		if (videoNotice)
		{
			phases.Add(Motion.Gap(MotionTiming.VideoNoticeHoldMs));
			phases.AddRange(LyricsExit(railOpen, surface, hooks));
		}
		return phases;
	}

	public static IReadOnlyList<IMotionPhase> LyricsExit(LayoutFrame from, ILayoutSurface surface, LayoutHooks hooks)
	{
		double primary = surface.LyricsPrimaryShell;
		double nameFull = surface.MeasureSourceName();
		double anchor = from.AnchorRight;

		return new IMotionPhase[]
		{
			Motion.Lerp(
				from.With(shellWidth: primary, railReveal: 0.0, nameWidth: 0.0, parkedReveal: 0.0, anchorRight: anchor),
				LayoutChannels.Shell | LayoutChannels.Rail | LayoutChannels.Parked,
				MotionTiming.PhaseMs, EasingMode.EaseIn),
			Motion.Do(surface.StopLyricsCube),
			Motion.Gap(),
			Motion.Lerp(
				from.With(
					shellWidth: LayoutShellMath.SoloWidth,
					railReveal: 0.0,
					nameWidth: nameFull,
					parkedReveal: 0.0,
					parkedChipTarget: 0.0,
					anchorRight: anchor),
				LayoutChannels.Shell | LayoutChannels.Name | LayoutChannels.Rail | LayoutChannels.Parked,
				MotionTiming.PhaseMs),
			Motion.Do(async _ =>
			{
				if (hooks.SetLyricsModeAsync != null)
				{
					await hooks.SetLyricsModeAsync(false);
				}
				if (hooks.AfterLyricsModeOff != null)
				{
					await hooks.AfterLyricsModeOff();
				}
			}),
			Motion.Gap(),
			Motion.Nested((ctx, ct) =>
			{
				var live = hooks.Now();
				if (!live.ShowParkedRail || !live.HasSession)
				{
					return Task.FromResult<IReadOnlyList<IMotionPhase>>(Array.Empty<IMotionPhase>());
				}
				double chip = Math.Max(1.0, surface.MeasureParkedChip());
				bool playPlay = live.IsPlayPlay;
				surface.PrepareParkedChrome(playPlay);
				double shell = playPlay
					? LayoutShellMath.PlayPlayComposite(chip)
					: LayoutShellMath.PausePlayComposite(1.0, chip);
				LayoutFrame open = ctx.Current.With(
					shellWidth: shell,
					parkedReveal: 1.0,
					parkedChipTarget: chip,
					railReveal: 0.0,
					nameWidth: playPlay ? 0.0 : Math.Max(ctx.Current.NameWidth, nameFull),
					anchorRight: double.NaN);
				return Task.FromResult<IReadOnlyList<IMotionPhase>>(new IMotionPhase[]
				{
					Motion.Lerp(open, LayoutChannels.Shell | LayoutChannels.Parked | LayoutChannels.Name,
						MotionTiming.ParkedMs, EasingMode.EaseOut),
					Motion.Do(() => surface.OnParkedOpened(playPlay, chip)),
				});
			}),
		};
	}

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

	public static IReadOnlyList<IMotionPhase> LyricsSourceRestart(LayoutFrame from, ILayoutSurface surface, LayoutHooks hooks)
	{
		double primary = surface.LyricsPrimaryShell;
		var phases = new List<IMotionPhase>();
		if (from.RailReveal > 0.01)
		{
			phases.Add(Motion.Lerp(
				from.With(shellWidth: primary, railReveal: 0.0, anchorRight: from.AnchorRight),
				LayoutChannels.Shell | LayoutChannels.Rail, MotionTiming.PhaseMs, EasingMode.EaseIn));
		}
		phases.Add(Motion.Do(() =>
		{
			hooks.CommitLyricsSourceRestart?.Invoke();
			surface.ResetSwapVisuals();
		}));
		phases.Add(Motion.Nested((ctx, ct) =>
		{
			var live = hooks.Now();
			if (!live.HasSession || !live.IsLyricsMode)
			{
				return Task.FromResult<IReadOnlyList<IMotionPhase>>(Array.Empty<IMotionPhase>());
			}
			if (live.IsVideo)
			{
				surface.StopLyricsCube();
				return Task.FromResult(LyricsExit(ctx.Current, surface, hooks));
			}
			surface.SyncLyricsText();
			LayoutFrame open = ctx.Current.With(
				shellWidth: LayoutShellMath.LyricsComposite(primary, 1.0),
				railReveal: 1.0,
				nameWidth: 0.0,
				parkedReveal: 0.0,
				anchorRight: ctx.Current.AnchorRight);
			return Task.FromResult<IReadOnlyList<IMotionPhase>>(new[]
			{
				Motion.Lerp(open, LayoutChannels.Shell | LayoutChannels.Rail | LayoutChannels.Name | LayoutChannels.Parked,
					MotionTiming.PhaseMs, EasingMode.EaseOut),
			});
		}));
		return phases;
	}

	public static IReadOnlyList<IMotionPhase> DemoteWipe(LayoutFrame from, ILayoutSurface surface, LayoutHooks hooks)
	{
		return new[]
		{
			Motion.Lerp(from.With(widgetReveal: 0.0, anchorRight: double.NaN),
				LayoutChannels.WidgetReveal, MotionTiming.WipeMs, EasingMode.EaseInOut),
			Motion.Do(() =>
			{
				hooks.CommitDemoteLayout?.Invoke();
				surface.ResetSwapVisuals();
				surface.SettleColdStart();
			}),
			Motion.Nested((ctx, _) =>
			{
				LayoutFrame mid = ctx.Current.With(widgetReveal: 0.0, anchorRight: double.NaN);
				LayoutFrame shown = mid.With(widgetReveal: 1.0);
				return Task.FromResult<IReadOnlyList<IMotionPhase>>(new[]
				{
					Motion.Snap(mid),
					Motion.Lerp(shown, LayoutChannels.WidgetReveal, MotionTiming.WipeMs, EasingMode.EaseOut),
				});
			}),
		};
	}

	public static IReadOnlyList<IMotionPhase> PlayPlayMorph(
		LayoutFrame from,
		ILayoutSurface surface,
		bool expand,
		bool animate,
		double chipFrom,
		double chipTo,
		double shellFrom,
		double shellTo)
	{
		if (!animate || chipFrom < 1.0)
		{
			return ParkedToggle(from, surface, new LayoutHooks { IsPlayPlay = expand }, open: true, animate);
		}

		double midChip = (chipFrom + chipTo) * 0.5;
		double midShell = (shellFrom + shellTo) * 0.5;
		return new[]
		{
			Motion.Progress(MotionTiming.PlayPlayHalfMs, t =>
			{
				double chip = chipFrom + (midChip - chipFrom) * t;
				double shell = shellFrom + (midShell - shellFrom) * t;
				surface.ApplyPlayPlaySideFrame(t * 0.5, chip, shell);
			}),
			Motion.Do(() => surface.AnimatePairName(collapse: expand)),
			Motion.Progress(MotionTiming.PlayPlayHalfMs, t =>
			{
				double chip = midChip + (chipTo - midChip) * t;
				double shell = midShell + (shellTo - midShell) * t;
				surface.ApplyPlayPlaySideFrame(0.5 + t * 0.5, chip, shell);
			}, () =>
			{
				surface.ApplyPlayPlaySideFrame(1.0, chipTo, shellTo);
				surface.OnPlayPlayMorphCompleted(expand, chipTo);
			}),
		};
	}
}
