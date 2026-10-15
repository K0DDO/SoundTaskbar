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
			return Plan(from, to, TransitionPrimitive.SnapState);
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
					TransitionPrimitive.ShowWholeWidget)
				: Plan(from, to, request.Intent,
					TransitionPrimitive.CommitState,
					TransitionPrimitive.ChangeChipPlayback);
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
			return to.Mode == WidgetMode.LyricsPlay
				? Plan(from, to,
					TransitionPrimitive.CommitState,
					TransitionPrimitive.ShowWholeWidget,
					to.Left?.ContentKind == ChipContentKind.VideoNotice
						? TransitionPrimitive.ShowVideoNotice
						: TransitionPrimitive.ShowLyricsChip)
				: Plan(from, to, TransitionPrimitive.CommitState, TransitionPrimitive.ShowWholeWidget);
		}
		if (to.Mode == WidgetMode.Hidden)
		{
			return Plan(from, to, TransitionPrimitive.HideWholeWidget, TransitionPrimitive.CommitState);
		}

		if (IsDifferentPlaybackRelocation(from, to))
		{
			return FullRebuild(from, to);
		}
		if (IsSamePlaybackSwap(from, to))
		{
			return Plan(from, to, TransitionPrimitive.SwapChipContentCube, TransitionPrimitive.CommitState);
		}

		if (from.Mode == WidgetMode.LyricsPlay || to.Mode == WidgetMode.LyricsPlay)
		{
			return ResolveLyrics(from, to);
		}
		if (from.VisibleChipCount != to.VisibleChipCount)
		{
			return from.VisibleChipCount < to.VisibleChipCount
				? Plan(from, to, TransitionPrimitive.CommitState, TransitionPrimitive.ShowChip)
				: Plan(from, to, TransitionPrimitive.HideChip, TransitionPrimitive.CommitState);
		}
		if (SameIdentitiesInSlots(from, to) && PlaybackChanged(from, to))
		{
			return Plan(from, to, TransitionPrimitive.ChangeChipPlayback, TransitionPrimitive.CommitState);
		}
		if (!SameIdentitiesInSlots(from, to))
		{
			return Plan(from, to, TransitionPrimitive.ReplaceChipContent, TransitionPrimitive.CommitState);
		}

		return Plan(from, to, TransitionPrimitive.CommitState);
	}

	private static TransitionPlan ResolveLyrics(WidgetState from, WidgetState to)
	{
		if (to.Mode == WidgetMode.LyricsPlay)
		{
			if (to.Left?.ContentKind == ChipContentKind.VideoNotice)
			{
				return Plan(from, to,
					TransitionPrimitive.HideChip,
					TransitionPrimitive.CommitState,
					TransitionPrimitive.ShowVideoNotice,
					TransitionPrimitive.Hold,
					TransitionPrimitive.HideVideoNotice);
			}
			return from.Mode == WidgetMode.PlayPlay
				? FullRebuild(from, to)
				: Plan(from, to,
					TransitionPrimitive.HideChip,
					TransitionPrimitive.CommitState,
					TransitionPrimitive.ShowLyricsChip);
		}

		return Plan(from, to,
			TransitionPrimitive.HideLyricsChip,
			TransitionPrimitive.CommitState,
			to.HasPair ? TransitionPrimitive.ShowChip : TransitionPrimitive.Gap);
	}

	private static TransitionPlan FullRebuild(WidgetState from, WidgetState to) =>
		to.Mode == WidgetMode.LyricsPlay
			? Plan(from, to,
				TransitionPrimitive.HideWholeWidget,
				TransitionPrimitive.CommitState,
				TransitionPrimitive.ShowWholeWidget,
				to.Left?.ContentKind == ChipContentKind.VideoNotice
					? TransitionPrimitive.ShowVideoNotice
					: TransitionPrimitive.ShowLyricsChip)
			: Plan(from, to,
				TransitionPrimitive.HideWholeWidget,
				TransitionPrimitive.CommitState,
				TransitionPrimitive.ShowWholeWidget);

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
