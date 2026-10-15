using SoundTaskbar.ViewModels;

namespace SoundTaskbar.Motion;

/// <summary>
/// Common animation contract for the distinct left and right WPF templates.
/// Transition code addresses slots, never template controls.
/// </summary>
public interface IChipSurface
{
	ChipSlot Slot { get; }
	void SetReveal(double progress);
	void SetPlaybackProgress(double progress);
}
