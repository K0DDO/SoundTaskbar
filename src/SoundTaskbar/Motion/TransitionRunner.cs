using System;
using System.Threading.Tasks;
using SoundTaskbar.Abstractions;
using SoundTaskbar.ViewModels;

namespace SoundTaskbar.Motion;

/// <summary>Thin <see cref="ITransitionRunner"/> over <see cref="TransitionCoordinator"/>.</summary>
public sealed class TransitionRunner : ITransitionRunner
{
	private readonly TransitionCoordinator _coordinator;

	public TransitionRunner(WidgetState initial, Func<TransitionPlan, Task> run)
		: this(new TransitionCoordinator(initial, run))
	{
	}

	public TransitionRunner(TransitionCoordinator coordinator)
	{
		_coordinator = coordinator;
	}

	public WidgetState Committed => _coordinator.Committed;

	public WidgetState Desired => _coordinator.Desired;

	public bool IsBusy => _coordinator.IsBusy;

	public event EventHandler? BusyChanged
	{
		add => _coordinator.BusyChanged += value;
		remove => _coordinator.BusyChanged -= value;
	}

	public Task RequestAsync(TransitionRequest request) => _coordinator.RequestAsync(request);

	public void Snap(WidgetState state) => _coordinator.Snap(state);
}
