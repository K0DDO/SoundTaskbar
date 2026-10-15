using System.Windows;
using System.Windows.Media.Animation;

namespace SoundTaskbar.Motion;

/// <summary>Reusable 0..1 tween. Safe cancel (no HoldEnd flash).</summary>
public sealed class MotionClock : Animatable
{
	public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
		nameof(Value), typeof(double), typeof(MotionClock),
		new PropertyMetadata(0.0, (d, e) => ((MotionClock)d).ProgressChanged?.Invoke((double)e.NewValue)));

	private Action<double>? ProgressChanged;
	private bool _cancelled;
	private TaskCompletionSource? _tcs;
	private CancellationTokenRegistration _reg;

	public double Value
	{
		get => (double)GetValue(ValueProperty);
		set => SetValue(ValueProperty, value);
	}

	protected override Freezable CreateInstanceCore() => new MotionClock();

	public void Cancel()
	{
		_cancelled = true;
		ProgressChanged = null;
		BeginAnimation(ValueProperty, null);
		_reg.Dispose();
		_tcs?.TrySetCanceled();
		_tcs = null;
	}

	public Task RunAsync(int durationMs, IEasingFunction? ease, Action<double> onProgress, CancellationToken cancellationToken = default)
	{
		Cancel();
		_cancelled = false;
		var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		_tcs = tcs;
		ProgressChanged = onProgress;
		BeginAnimation(ValueProperty, null);
		Value = 0.0;

		if (cancellationToken.CanBeCanceled)
		{
			_reg = cancellationToken.Register(Cancel);
		}

		var anim = new DoubleAnimation
		{
			From = 0.0,
			To = 1.0,
			Duration = TimeSpan.FromMilliseconds(Math.Max(1, durationMs)),
			EasingFunction = ease,
			FillBehavior = FillBehavior.HoldEnd,
		};
		anim.Completed += (_, _) =>
		{
			_reg.Dispose();
			if (_cancelled)
			{
				tcs.TrySetCanceled();
				return;
			}
			Action<double>? progress = ProgressChanged;
			ProgressChanged = null;
			BeginAnimation(ValueProperty, null);
			Value = 1.0;
			ProgressChanged = progress;
			progress?.Invoke(1.0);
			if (_tcs == tcs)
			{
				_tcs = null;
			}
			tcs.TrySetResult();
		};
		BeginAnimation(ValueProperty, anim);
		return tcs.Task;
	}
}
