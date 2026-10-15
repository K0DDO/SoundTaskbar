using SoundTaskbar.ViewModels;

namespace SoundTaskbar.Motion;

/// <summary>
/// Serializes structural transitions. A transition is never cancelled; updates received
/// while it runs are coalesced into the latest desired request.
/// </summary>
public sealed class TransitionCoordinator
{
	private readonly Func<TransitionPlan, Task> _run;
	private readonly object _gate = new();
	private TransitionRequest? _desired;
	private Task _pump = Task.CompletedTask;
	private long _desiredVersion;
	private long _settledVersion;

	public TransitionCoordinator(WidgetState initial, Func<TransitionPlan, Task> run)
	{
		Committed = initial;
		_run = run;
	}

	public WidgetState Committed { get; private set; }

	public WidgetState Desired
	{
		get
		{
			lock (_gate)
			{
				return _desired?.Target ?? Committed;
			}
		}
	}

	public bool IsBusy
	{
		get
		{
			lock (_gate)
			{
				return !_pump.IsCompleted;
			}
		}
	}

	public event EventHandler? BusyChanged;

	public Task RequestAsync(TransitionRequest request)
	{
		lock (_gate)
		{
			_desired = request;
			_desiredVersion++;
			if (_pump.IsCompleted)
			{
				_pump = PumpAsync();
			}
			return _pump;
		}
	}

	public void Snap(WidgetState state)
	{
		lock (_gate)
		{
			if (!_pump.IsCompleted)
			{
				throw new InvalidOperationException("Cannot snap widget state during a transition.");
			}
			Committed = state;
			_desired = null;
			_settledVersion = _desiredVersion;
		}
	}

	private async Task PumpAsync()
	{
		BusyChanged?.Invoke(this, EventArgs.Empty);
		try
		{
			while (true)
			{
				TransitionRequest request;
				long version;
				lock (_gate)
				{
					if (_desired == null || _settledVersion == _desiredVersion)
					{
						return;
					}
					request = _desired;
					version = _desiredVersion;
				}

				TransitionPlan plan = WidgetTransitionResolver.Resolve(Committed, request);
				if (!plan.IsEmpty)
				{
					await _run(plan);
				}
				Committed = request.Target;

				lock (_gate)
				{
					_settledVersion = version;
					if (_settledVersion == _desiredVersion)
					{
						return;
					}
				}
			}
		}
		finally
		{
			BusyChanged?.Invoke(this, EventArgs.Empty);
		}
	}
}
