using SoundTaskbar.ViewModels;

namespace SoundTaskbar.Motion;

/// <summary>Maps state changes to the shared transition vocabulary.</summary>
public static class WidgetTransitionResolver
{
	public static TransitionPlan Resolve(WidgetState from, TransitionRequest request)
	{
		WidgetState to = request.Target;
		if (!request.Animate)
		{
			// Same geometry: skip snap. Spurious PresentationState notifies (session churn)
			// were resettling lyrics rail / parked volume steal and looking like lag.
			// PlayPlay expand repair is handled in MainWindow when Mode==PlayPlay && !IsPlayPlay
			// — do NOT SnapState on every equal PlayPlay notify (would remasure every SMTC poll
			// and snap-kill an open side volume slider).
			if (from == to && request.Intent == TransitionIntent.StateChanged)
			{
				return Plan(from, to, request.Intent);
			}
			// Keep Intent — LyricsTrackRefresh still must commit deferred text after snap.
			return Plan(from, to, request.Intent, TransitionPrimitive.SnapState);
		}

		if (request.Intent == TransitionIntent.Exit)
		{
			return Plan(from, to, request.Intent, TransitionPrimitive.HideWholeWidget, TransitionPrimitive.CommitState);
		}
		if (request.Intent == TransitionIntent.Demote)
		{
			bool relocate = from.Right?.SessionKey != to.Right?.SessionKey;
			return relocate
				? Plan(from, to, request.Intent,
					TransitionPrimitive.HideWholeWidget,
					TransitionPrimitive.CommitState,
					TransitionPrimitive.ChangeRightBase,
					TransitionPrimitive.ShowWholeWidget,
					TransitionPrimitive.ShowChip)
				: Plan(from, to, request.Intent,
					TransitionPrimitive.CommitState,
					TransitionPrimitive.MorphLeftChip,
					TransitionPrimitive.ChangeRightBaseWithChip);
		}
		if (request.Intent == TransitionIntent.LyricsTrackRefresh)
		{
			return Plan(from, to, request.Intent,
				TransitionPrimitive.HideLyricsChip,
				TransitionPrimitive.CommitState,
				TransitionPrimitive.ShowLyricsChip);
		}
		if (request.Intent == TransitionIntent.LyricsSourceRestart)
		{
			return FullRebuild(from, to) with { Intent = request.Intent };
		}

		if (from == to)
		{
			return Plan(from, to);
		}
		if (from.Mode == WidgetMode.Hidden)
		{
			var steps = new List<TransitionPrimitive>
			{
				TransitionPrimitive.CommitState,
			};
			if (to.Mode == WidgetMode.LyricsPlay
				&& to.Left?.ContentKind == ChipContentKind.Lyrics)
			{
				steps.Add(TransitionPrimitive.PrepareLyricsChip);
			}
			else
			{
				steps.Add(TransitionPrimitive.SnapState);
			}
			steps.Add(TransitionPrimitive.ShowWholeWidget);
			if (to.Left?.ContentKind == ChipContentKind.VideoNotice)
			{
				steps.Add(TransitionPrimitive.ShowVideoNotice);
			}
			return new TransitionPlan(from, to, steps);
		}
		if (to.Mode == WidgetMode.Hidden)
		{
			return Plan(from, to, TransitionPrimitive.HideWholeWidget, TransitionPrimitive.CommitState);
		}

		if (to.Mode == WidgetMode.LyricsPlay
			&& from.Mode != WidgetMode.LyricsPlay
			&& from.Right?.SessionKey != to.Right?.SessionKey)
		{
			return FullRebuild(from, to);
		}

		if (SameIdentitiesInSlots(from, to)
			&& from.Mode == WidgetMode.PausedPlay
			&& to.Mode == WidgetMode.PlayPlay)
		{
			return Plan(from, to,
				TransitionPrimitive.ChangeRightBaseWithChip,
				TransitionPrimitive.CommitState,
				TransitionPrimitive.MorphLeftChip);
		}
		if (SameIdentitiesInSlots(from, to)
			&& from.Mode == WidgetMode.PlayPlay
			&& to.Mode == WidgetMode.PausedPlay)
		{
			return Plan(from, to,
				TransitionPrimitive.CommitState,
				TransitionPrimitive.MorphLeftChip,
				TransitionPrimitive.ChangeRightBaseWithChip);
		}

		if (IsDifferentPlaybackRelocation(from, to))
		{
			return FullRebuild(from, to);
		}
		if (from.Mode == to.Mode && from.RightBase == to.RightBase && IsSamePlaybackSwap(from, to))
		{
			return Plan(from, to, TransitionPrimitive.SwapChipContentCube, TransitionPrimitive.CommitState);
		}

		if (from.RightBase != to.RightBase || from.Left.HasValue != to.Left.HasValue
			|| from.Mode == WidgetMode.LyricsPlay || to.Mode == WidgetMode.LyricsPlay)
		{
			var steps = new List<TransitionPrimitive>();
			AddLeftHide(steps, from);
			steps.Add(TransitionPrimitive.CommitState);
			steps.Add(from.Left.HasValue && to.Left.HasValue
				? TransitionPrimitive.ChangeRightBaseWithDivider
				: TransitionPrimitive.ChangeRightBase);
			AddLeftShow(steps, to);
			return new TransitionPlan(from, to, steps);
		}
		if (SameIdentitiesInSlots(from, to) && PlaybackChanged(from, to))
		{
			return Plan(from, to, TransitionPrimitive.CommitState);
		}
		if (!SameIdentitiesInSlots(from, to))
		{
			return Plan(from, to, TransitionPrimitive.ReplaceChipContent, TransitionPrimitive.CommitState);
		}

		return Plan(from, to, TransitionPrimitive.CommitState);
	}

	private static void AddLeftHide(List<TransitionPrimitive> steps, WidgetState state)
	{
		if (!state.Left.HasValue)
		{
			return;
		}
		steps.Add(state.Mode == WidgetMode.LyricsPlay
			? TransitionPrimitive.HideLyricsChip
			: TransitionPrimitive.HideChip);
	}

	private static void AddLeftShow(List<TransitionPrimitive> steps, WidgetState state)
	{
		if (!state.Left.HasValue)
		{
			return;
		}
		if (state.Left?.ContentKind == ChipContentKind.VideoNotice)
		{
			steps.Add(TransitionPrimitive.ShowVideoNotice);
			return;
		}
		steps.Add(state.Mode == WidgetMode.LyricsPlay
			? TransitionPrimitive.ShowLyricsChip
			: TransitionPrimitive.ShowChip);
	}

	private static TransitionPlan FullRebuild(WidgetState from, WidgetState to)
	{
		var steps = new List<TransitionPrimitive>
		{
			TransitionPrimitive.HideWholeWidget,
			TransitionPrimitive.CommitState,
		};
		if (to.Mode == WidgetMode.LyricsPlay
			&& to.Left?.ContentKind == ChipContentKind.Lyrics)
		{
			steps.Add(TransitionPrimitive.PrepareLyricsChip);
			steps.Add(TransitionPrimitive.ShowWholeWidget);
		}
		else
		{
			steps.Add(TransitionPrimitive.ChangeRightBase);
			steps.Add(TransitionPrimitive.ShowWholeWidget);
			AddLeftShow(steps, to);
		}
		return new TransitionPlan(from, to, steps);
	}

	private static bool IsSamePlaybackSwap(WidgetState from, WidgetState to) =>
		from.Left is { } fromLeft
		&& from.Right is { } fromRight
		&& to.Left is { } toLeft
		&& to.Right is { } toRight
		&& fromLeft.SessionKey == toRight.SessionKey
		&& fromRight.SessionKey == toLeft.SessionKey
		&& fromLeft.Playback == fromRight.Playback
		&& toLeft.Playback == toRight.Playback
		&& fromLeft.Playback == toLeft.Playback;

	private static bool IsDifferentPlaybackRelocation(WidgetState from, WidgetState to) =>
		from.Left is { } fromLeft
		&& from.Right is { } fromRight
		&& to.Left is { } toLeft
		&& to.Right is { } toRight
		&& fromLeft.SessionKey == toRight.SessionKey
		&& fromRight.SessionKey == toLeft.SessionKey
		&& (fromLeft.Playback != fromRight.Playback || toLeft.Playback != toRight.Playback);

	private static bool SameIdentitiesInSlots(WidgetState from, WidgetState to) =>
		from.Left?.SessionKey == to.Left?.SessionKey
		&& from.Right?.SessionKey == to.Right?.SessionKey;

	private static bool PlaybackChanged(WidgetState from, WidgetState to) =>
		from.Left?.Playback != to.Left?.Playback
		|| from.Right?.Playback != to.Right?.Playback;

	private static TransitionPlan Plan(
		WidgetState from,
		WidgetState to,
		params TransitionPrimitive[] steps) =>
		new(from, to, steps);

	private static TransitionPlan Plan(
		WidgetState from,
		WidgetState to,
		TransitionIntent intent,
		params TransitionPrimitive[] steps) =>
		new(from, to, steps, intent);
}
