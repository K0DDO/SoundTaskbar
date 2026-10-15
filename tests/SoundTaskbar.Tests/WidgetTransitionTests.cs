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
		WidgetState from = Pair("a", ChipPlayback.Paused, "b", ChipPlayback.Paused);
		WidgetState to = Pair("b", ChipPlayback.Paused, "a", ChipPlayback.Paused);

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

	private static MediaSessionSnapshot Session(string key, bool playing) => new()
	{
		HasSession = true,
		IsParkable = true,
		SessionKey = key,
		AppId = key,
		IsPlaying = playing,
	};

	private static WidgetState Single(string key, ChipPlayback playback) =>
		new(WidgetMode.Single, null, new ChipState(key, ChipSlot.Right, playback));

	private static WidgetState Pair(
		string leftKey,
		ChipPlayback leftPlayback,
		string rightKey,
		ChipPlayback rightPlayback) =>
		new(
			leftPlayback == rightPlayback
				? (leftPlayback == ChipPlayback.Playing ? WidgetMode.PlayPlay : WidgetMode.PausedPaused)
				: WidgetMode.PausedPlay,
			new ChipState(leftKey, ChipSlot.Left, leftPlayback),
			new ChipState(rightKey, ChipSlot.Right, rightPlayback));
}
