using System.ComponentModel;
using SoundTaskbar.ViewModels;

namespace SoundTaskbar.Abstractions;

/// <summary>
/// Read side of the layout pipeline: exposes the single desired <see cref="WidgetState"/> produced by
/// <see cref="WidgetStatePlanner"/>. <see cref="INotifyPropertyChanged.PropertyChanged"/> raises with
/// property name <c>PresentationState</c> whenever the desired layout may have changed; consumers
/// (MainWindow → TransitionCoordinator) must re-read <see cref="PresentationState"/> and coalesce.
/// </summary>
public interface IWidgetStateSource : INotifyPropertyChanged
{
	/// <summary>Planner output for the current moment (never cached; computed from live view-model state).</summary>
	WidgetState PresentationState { get; }
}
