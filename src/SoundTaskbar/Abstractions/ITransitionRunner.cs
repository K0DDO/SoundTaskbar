using System;
using System.Threading.Tasks;
using SoundTaskbar.Motion;
using SoundTaskbar.ViewModels;

namespace SoundTaskbar.Abstractions;

/// <summary>
/// Structural transition seam. Requests are strictly sequential; while one runs,
/// newer requests coalesce into the latest desired state.
/// </summary>
public interface ITransitionRunner
{
	WidgetState Committed { get; }

	WidgetState Desired { get; }

	bool IsBusy { get; }

	event EventHandler? BusyChanged;

	Task RequestAsync(TransitionRequest request);

	void Snap(WidgetState state);
}
