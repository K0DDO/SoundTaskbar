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
	/// <summary>
	/// StateChanged that arrived while a Demote request is still unsettled.
	/// Must not replace _desired (would skip Demote); applied right after Demote settles.
	/// Dropping it left play+play stuck as paused+play when both sources resumed mid-demote.
	/// </summary>
	private TransitionRequest? _followUp;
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
				return _followUp?.Target ?? _desired?.Target ?? Committed;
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
			// Only while a Demote is still pending (not yet settled). After settle, _desired
			// still holds the Demote request — blocking StateChanged here permanently broke
			// pause+play → play+play (left chip never expanded).
			bool demotePending = _desired?.Intent == TransitionIntent.Demote
				&& _settledVersion != _desiredVersion;
			if (demotePending && request.Intent == TransitionIntent.StateChanged)
			{
				_followUp = request;
				return _pump;
			}
			_desired = request;
			_desiredVersion++;
			_followUp = null;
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
			_followUp = null;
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
					if (_followUp != null)
					{
						_desired = _followUp;
						_followUp = null;
						_desiredVersion++;
					}
					if (_settledVersion == _desiredVersion)
					{
						_desired = null;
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
