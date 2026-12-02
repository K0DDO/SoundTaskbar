using SoundTaskbar.Motion;
using SoundTaskbar.Services;
using SoundTaskbar.ViewModels;
using Xunit;

namespace SoundTaskbar.Tests;

public sealed class WidgetTransitionTests
{
	[Fact]
	public void PlannerNeverSelectsMoreThanOneSide()
	{
		MediaSessionSnapshot[] sessions =
		{
			Session("primary", playing: true),
			Session("side-a", playing: true),
			Session("side-b", playing: false),
		};

		MediaSessionSnapshot? side = WidgetStatePlanner.SelectSide(sessions, "primary");
		WidgetState state = WidgetStatePlanner.Plan(sessions[0], side, lyricsMode: false);

		Assert.Equal(2, state.VisibleChipCount);
		Assert.Equal("side-a", state.Left?.SessionKey);
	}

	[Fact]
	public void SamePlaybackSwapUsesCube()
	{
		WidgetState from = Pair("a", ChipPlayback.Playing, "b", ChipPlayback.Playing);
		WidgetState to = Pair("b", ChipPlayback.Playing, "a", ChipPlayback.Playing);

		TransitionPlan plan = WidgetTransitionResolver.Resolve(from, new TransitionRequest(to));

		Assert.Contains(TransitionPrimitive.SwapChipContentCube, plan.Steps);
		Assert.DoesNotContain(TransitionPrimitive.HideWholeWidget, plan.Steps);
	}

	[Fact]
	public void DifferentPlaybackRelocationRebuildsWholeWidget()
	{
		WidgetState from = Pair("a", ChipPlayback.Paused, "b", ChipPlayback.Playing);
		WidgetState to = Pair("b", ChipPlayback.Playing, "a", ChipPlayback.Paused);

		TransitionPlan plan = WidgetTransitionResolver.Resolve(from, new TransitionRequest(to));

		Assert.Equal(
			new[]
			{
				TransitionPrimitive.HideWholeWidget,
				TransitionPrimitive.CommitState,
				TransitionPrimitive.ChangeRightBase,
				TransitionPrimitive.ShowWholeWidget,
				TransitionPrimitive.ShowChip,
			},
			plan.Steps);
	}

	[Fact]
	public void PairAppearsOnlyAfterRightBaseTransition()
	{
		WidgetState from = Single("primary", ChipPlayback.Playing);
		WidgetState to = Pair("paused", ChipPlayback.Paused, "primary", ChipPlayback.Playing);

		TransitionPlan plan = WidgetTransitionResolver.Resolve(from, new TransitionRequest(to));

		Assert.Equal(
			new[]
			{
				TransitionPrimitive.CommitState,
				TransitionPrimitive.ChangeRightBase,
				TransitionPrimitive.ShowChip,
			},
			plan.Steps);
	}

	[Fact]
	public void TwoPausedSessionsUsePausedPlayGeometry()
	{
		WidgetState state = WidgetStatePlanner.Plan(
			Session("primary", playing: false),
			Session("side", playing: false),
			lyricsMode: false);

		Assert.Equal(WidgetMode.PausedPlay, state.Mode);
		Assert.Equal(RightChipBase.PausedPlay, state.RightBase);
		Assert.Equal("side", state.Left?.SessionKey);
	}

	[Fact]
	public void V5MorphsPairWithoutHidingLeftChip()
	{
		WidgetState from = Pair("side", ChipPlayback.Paused, "primary", ChipPlayback.Playing);
		WidgetState to = Pair("side", ChipPlayback.Playing, "primary", ChipPlayback.Playing);

		TransitionPlan plan = WidgetTransitionResolver.Resolve(from, new TransitionRequest(to));

		Assert.Equal(
			new[]
			{
				TransitionPrimitive.ChangeRightBaseWithChip,
				TransitionPrimitive.CommitState,
				TransitionPrimitive.MorphLeftChip,
			},
			plan.Steps);
	}

	[Fact]
	public void V6MorphsLeftBeforeExpandingRight()
	{
		WidgetState from = Pair("side", ChipPlayback.Playing, "primary", ChipPlayback.Playing);
		WidgetState to = Pair("side", ChipPlayback.Paused, "primary", ChipPlayback.Playing);

		TransitionPlan plan = WidgetTransitionResolver.Resolve(
			from,
			new TransitionRequest(to, TransitionIntent.Demote));

		Assert.Equal(
			new[]
			{
				TransitionPrimitive.CommitState,
				TransitionPrimitive.MorphLeftChip,
				TransitionPrimitive.ChangeRightBaseWithChip,
			},
			plan.Steps);
	}

	[Fact]
	public void V7ShrinksRightBaseBeforeLyricsChip()
	{
		WidgetState from = Single("music", ChipPlayback.Playing);
		WidgetState to = Lyrics("music");

		TransitionPlan plan = WidgetTransitionResolver.Resolve(from, new TransitionRequest(to));

		Assert.Equal(
			new[]
			{
				TransitionPrimitive.CommitState,
				TransitionPrimitive.ChangeRightBase,
				TransitionPrimitive.ShowLyricsChip,
			},
			plan.Steps);
	}

	[Fact]
	public void V8HidesLyricsThenExpandsRightBase()
	{
		WidgetState from = Lyrics("music");
		WidgetState to = Single("music", ChipPlayback.Playing);

		TransitionPlan plan = WidgetTransitionResolver.Resolve(from, new TransitionRequest(to));

		Assert.Equal(
			new[]
			{
				TransitionPrimitive.HideLyricsChip,
				TransitionPrimitive.CommitState,
				TransitionPrimitive.ChangeRightBase,
			},
			plan.Steps);
	}

	[Fact]
	public void V9KeepsDividerBetweenMediaAndLyricsChips()
	{
		WidgetState from = Pair("paused", ChipPlayback.Paused, "music", ChipPlayback.Playing);
		WidgetState to = Lyrics("music");

		TransitionPlan plan = WidgetTransitionResolver.Resolve(from, new TransitionRequest(to));

		Assert.Equal(
			new[]
			{
				TransitionPrimitive.HideChip,
				TransitionPrimitive.CommitState,
				TransitionPrimitive.ChangeRightBaseWithDivider,
				TransitionPrimitive.ShowLyricsChip,
			},
			plan.Steps);
	}

	[Fact]
	public void V11RebuildsWhenLyricsMovePlayingMusicToRight()
	{
		WidgetState from = Pair("music", ChipPlayback.Playing, "video", ChipPlayback.Playing);
		WidgetState to = Lyrics("music");

		TransitionPlan plan = WidgetTransitionResolver.Resolve(from, new TransitionRequest(to));

		Assert.Equal(
			new[]
			{
				TransitionPrimitive.HideWholeWidget,
				TransitionPrimitive.CommitState,
				TransitionPrimitive.PrepareLyricsChip,
				TransitionPrimitive.ShowWholeWidget,
			},
			plan.Steps);
	}

	[Fact]
	public void V10KeepsDividerWhileReturningFromLyrics()
	{
		WidgetState from = Lyrics("music");
		WidgetState to = Pair("paused", ChipPlayback.Paused, "music", ChipPlayback.Playing);

		TransitionPlan plan = WidgetTransitionResolver.Resolve(from, new TransitionRequest(to));

		Assert.Equal(
			new[]
			{
				TransitionPrimitive.HideLyricsChip,
				TransitionPrimitive.CommitState,
				TransitionPrimitive.ChangeRightBaseWithDivider,
				TransitionPrimitive.ShowChip,
			},
			plan.Steps);
	}

	[Fact]
	public void V13StartsOneAtomicVideoNoticePrimitive()
	{
		WidgetState from = Pair("paused", ChipPlayback.Paused, "video", ChipPlayback.Playing);
		WidgetState to = VideoNotice("video");

		TransitionPlan plan = WidgetTransitionResolver.Resolve(from, new TransitionRequest(to));

		Assert.Equal(
			new[]
			{
				TransitionPrimitive.HideChip,
				TransitionPrimitive.CommitState,
				TransitionPrimitive.ChangeRightBaseWithDivider,
				TransitionPrimitive.ShowVideoNotice,
			},
			plan.Steps);
	}

	[Fact]
	public void ColdStartRevealsFinalPairAtOnce()
	{
		WidgetState target = Pair("side", ChipPlayback.Playing, "primary", ChipPlayback.Playing);

		TransitionPlan plan = WidgetTransitionResolver.Resolve(
			WidgetState.Hidden,
			new TransitionRequest(target, TransitionIntent.ColdStart));

		Assert.Equal(
			new[]
			{
				TransitionPrimitive.CommitState,
				TransitionPrimitive.SnapState,
				TransitionPrimitive.ShowWholeWidget,
			},
			plan.Steps);
	}

	[Fact]
	public async Task CoordinatorFinishesCurrentThenUsesLatestTarget()
	{
		var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var startedFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var plans = new List<TransitionPlan>();
		var coordinator = new TransitionCoordinator(WidgetState.Hidden, async plan =>
		{
			plans.Add(plan);
			if (plans.Count == 1)
			{
				startedFirst.SetResult();
				await releaseFirst.Task;
			}
		});
		WidgetState first = Single("a", ChipPlayback.Paused);
		WidgetState latest = Single("b", ChipPlayback.Playing);

		Task pump = coordinator.RequestAsync(new TransitionRequest(first));
		await startedFirst.Task;
		_ = coordinator.RequestAsync(new TransitionRequest(latest));
		releaseFirst.SetResult();
		await pump;

		Assert.Equal(latest, coordinator.Committed);
		Assert.Equal(2, plans.Count);
	}

	[Fact]
	public void PlayPlaySameStateSkipsSnapWhenAnimationsOff()
	{
		WidgetState playPlay = Pair("side", ChipPlayback.Playing, "primary", ChipPlayback.Playing);

		TransitionPlan plan = WidgetTransitionResolver.Resolve(
			playPlay,
			new TransitionRequest(playPlay, TransitionIntent.StateChanged, Animate: false));

		Assert.True(plan.IsEmpty);
	}

	[Fact]
	public async Task CoordinatorAppliesStateChangedFollowUpAfterDemote()
	{
		var releaseDemote = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var startedDemote = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var plans = new List<TransitionPlan>();
		WidgetState pausedPlay = Pair("side", ChipPlayback.Paused, "primary", ChipPlayback.Playing);
		WidgetState playPlay = Pair("side", ChipPlayback.Playing, "primary", ChipPlayback.Playing);
		var coordinator = new TransitionCoordinator(playPlay, async plan =>
		{
			plans.Add(plan);
			if (plan.Intent == TransitionIntent.Demote)
			{
				startedDemote.SetResult();
				await releaseDemote.Task;
			}
		});

		Task pump = coordinator.RequestAsync(new TransitionRequest(pausedPlay, TransitionIntent.Demote));
		await startedDemote.Task;
		_ = coordinator.RequestAsync(new TransitionRequest(playPlay, TransitionIntent.StateChanged));
		releaseDemote.SetResult();
		await pump;

		Assert.Equal(playPlay, coordinator.Committed);
		Assert.Contains(plans, p => p.Intent == TransitionIntent.Demote);
		Assert.Contains(plans, p => p.To == playPlay && p.Intent == TransitionIntent.StateChanged);
	}

	private static MediaSessionSnapshot Session(string key, bool playing) => new()
	{
		HasSession = true,
		IsParkable = true,
		SessionKey = key,
		AppId = key,
		IsPlaying = playing,
	};

	private static WidgetState Single(string key, ChipPlayback playback) =>
		new(WidgetMode.Single, RightChipBase.Single, null, new ChipState(key, ChipSlot.Right, playback));

	private static WidgetState Pair(
		string leftKey,
		ChipPlayback leftPlayback,
		string rightKey,
		ChipPlayback rightPlayback) =>
		new(
			leftPlayback == ChipPlayback.Playing ? WidgetMode.PlayPlay : WidgetMode.PausedPlay,
			leftPlayback == ChipPlayback.Playing ? RightChipBase.PlayPlay : RightChipBase.PausedPlay,
			new ChipState(leftKey, ChipSlot.Left, leftPlayback),
			new ChipState(rightKey, ChipSlot.Right, rightPlayback));

	private static WidgetState Lyrics(string key) =>
		new(
			WidgetMode.LyricsPlay,
			RightChipBase.PlayPlay,
			new ChipState(key, ChipSlot.Left, ChipPlayback.Playing, ChipContentKind.Lyrics),
			new ChipState(key, ChipSlot.Right, ChipPlayback.Playing));

	private static WidgetState VideoNotice(string key) =>
		new(
			WidgetMode.LyricsPlay,
			RightChipBase.PlayPlay,
			new ChipState(key, ChipSlot.Left, ChipPlayback.Playing, ChipContentKind.VideoNotice),
			new ChipState(key, ChipSlot.Right, ChipPlayback.Playing));
}
