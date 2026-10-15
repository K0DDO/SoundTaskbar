using SoundTaskbar.ViewModels;

namespace SoundTaskbar.Motion;

public enum TransitionIntent
{
	StateChanged,
	ColdStart,
	Demote,
	LyricsTrackRefresh,
	LyricsSourceRestart,
	Exit,
}

public enum TransitionPrimitive
{
	HideWholeWidget,
	ShowWholeWidget,
	ChangeRightBase,
	ChangeRightBaseWithDivider,
	ChangeRightBaseWithChip,
	MorphLeftChip,
	HideChip,
	ShowChip,
	SwapChipContentCube,
	ReplaceChipContent,
	HideLyricsChip,
	ShowLyricsChip,
	PrepareLyricsChip,
	ShowVideoNotice,
	Hold,
	HideVideoNotice,
	CommitState,
	SnapState,
	Gap,
}

public sealed record TransitionRequest(
	WidgetState Target,
	TransitionIntent Intent = TransitionIntent.StateChanged,
	bool Animate = true);

public sealed record TransitionPlan(
	WidgetState From,
	WidgetState To,
	IReadOnlyList<TransitionPrimitive> Steps,
	TransitionIntent Intent = TransitionIntent.StateChanged)
{
	public bool IsEmpty => Steps.Count == 0;
}
