using System.Windows.Media.Animation;

namespace SoundTaskbar.Motion;

public interface IMotionPhase
{
	Task ExecuteAsync(MotionContext context, CancellationToken cancellationToken);
}

public sealed class MotionContext
{
	public MotionContext(Action<LayoutFrame> apply, MotionClock clock)
	{
		Apply = apply;
		Clock = clock;
	}

	public Action<LayoutFrame> Apply { get; }
	public MotionClock Clock { get; }
	public LayoutFrame Current { get; set; }

	public void Write(LayoutFrame frame)
	{
		Current = frame;
		Apply(frame);
	}
}

public static class Motion
{
	public static IMotionPhase Lerp(LayoutFrame to, LayoutChannels channels, int? ms = null, EasingMode ease = EasingMode.EaseInOut) =>
		new LerpFramePhase { To = to, Channels = channels, DurationMs = ms ?? MotionTiming.PhaseMs, Easing = ease };

	public static IMotionPhase Snap(LayoutFrame to) => new SnapPhase { To = to };

	public static IMotionPhase Gap(int? ms = null) => new GapPhase { DurationMs = ms ?? MotionTiming.GapMs };

	public static IMotionPhase Do(Action action) => new ActionPhase
	{
		Action = _ =>
		{
			action();
			return Task.CompletedTask;
		},
	};

	public static IMotionPhase Do(Func<CancellationToken, Task> action) => new ActionPhase { Action = action };

	public static IMotionPhase Progress(int ms, Action<double> onProgress, Action? onCompleted = null, EasingMode ease = EasingMode.EaseInOut) =>
		new ProgressPhase { DurationMs = ms, OnProgress = onProgress, OnCompleted = onCompleted, Easing = ease };

	public static IMotionPhase Nested(Func<MotionContext, CancellationToken, Task<IReadOnlyList<IMotionPhase>>> build) =>
		new NestedPhasesPhase { Build = build };
}

public sealed class LerpFramePhase : IMotionPhase
{
	public required LayoutFrame To { get; init; }
	public LayoutChannels Channels { get; init; } = LayoutChannels.AllGeometry;
	public int DurationMs { get; init; } = MotionTiming.PhaseMs;
	public EasingMode Easing { get; init; } = EasingMode.EaseInOut;

	public async Task ExecuteAsync(MotionContext context, CancellationToken cancellationToken)
	{
		LayoutFrame from = context.Current;
		if (DurationMs <= 0)
		{
			context.Write(LayoutFrame.Resolve(from, To, Channels));
			return;
		}

		var ease = new CubicEase { EasingMode = Easing };
		await context.Clock.RunAsync(DurationMs, ease, t =>
		{
			context.Write(LayoutFrame.Lerp(from, To, t, Channels));
		}, cancellationToken);
		context.Write(LayoutFrame.Resolve(from, To, Channels));
	}
}

public sealed class SnapPhase : IMotionPhase
{
	public required LayoutFrame To { get; init; }

	public Task ExecuteAsync(MotionContext context, CancellationToken cancellationToken)
	{
		context.Write(To);
		return Task.CompletedTask;
	}
}

public sealed class GapPhase : IMotionPhase
{
	public int DurationMs { get; init; } = MotionTiming.GapMs;

	public Task ExecuteAsync(MotionContext context, CancellationToken cancellationToken) =>
		DurationMs <= 0 ? Task.CompletedTask : Task.Delay(DurationMs, cancellationToken);
}

public sealed class ActionPhase : IMotionPhase
{
	public required Func<CancellationToken, Task> Action { get; init; }

	public Task ExecuteAsync(MotionContext context, CancellationToken cancellationToken) =>
		Action(cancellationToken);
}

public sealed class ProgressPhase : IMotionPhase
{
	public int DurationMs { get; init; } = MotionTiming.PhaseMs;
	public EasingMode Easing { get; init; } = EasingMode.EaseInOut;
	public required Action<double> OnProgress { get; init; }
	public Action? OnCompleted { get; init; }

	public async Task ExecuteAsync(MotionContext context, CancellationToken cancellationToken)
	{
		var ease = new CubicEase { EasingMode = Easing };
		await context.Clock.RunAsync(DurationMs, ease, OnProgress, cancellationToken);
		OnCompleted?.Invoke();
	}
}

/// <summary>Build more phases at runtime (e.g. after VM refresh) and run them on the same queue/clock.</summary>
public sealed class NestedPhasesPhase : IMotionPhase
{
	public required Func<MotionContext, CancellationToken, Task<IReadOnlyList<IMotionPhase>>> Build { get; init; }

	public async Task ExecuteAsync(MotionContext context, CancellationToken cancellationToken)
	{
		IReadOnlyList<IMotionPhase> phases = await Build(context, cancellationToken).ConfigureAwait(true);
		foreach (IMotionPhase phase in phases)
		{
			cancellationToken.ThrowIfCancellationRequested();
			await phase.ExecuteAsync(context, cancellationToken).ConfigureAwait(true);
		}
	}
}
