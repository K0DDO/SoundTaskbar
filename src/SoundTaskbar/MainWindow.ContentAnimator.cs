using System.Threading.Tasks;
using SoundTaskbar.Abstractions;
using SoundTaskbar.ViewModels;

namespace SoundTaskbar;

/// <summary>
/// IContentAnimator adapter: explicit interface members that delegate to the existing
/// content-morph methods in MainWindow.xaml.cs (bodies intentionally not moved).
/// </summary>
public partial class MainWindow : IContentAnimator
{
	private IContentAnimator ContentAnimator => this;

	Task IContentAnimator.RunPrimarySwapAsync(PrimarySwapEventArgs e) => RunPrimarySwapAnimationAsync(e);

	void IContentAnimator.PrepareTrackSkip(TrackSkipEventArgs e) => OnTrackSkipPreparing(this, e);

	void IContentAnimator.CommitTrackSkip(TrackSkipEventArgs e) => OnTrackSkipping(this, e);

	void IContentAnimator.CancelTrackSkip() => OnTrackSkipCancelled(this, System.EventArgs.Empty);

	void IContentAnimator.ChangeLyricsLine() =>
		OnLyricsLineChanging(this, Abstractions.LyricsLineChangingEventArgs.Full);

	void IContentAnimator.StopLyricsCube(bool removeGhost) => StopLyricsCube(removeGhost);

	void IContentAnimator.AnimateVolumeEditor(bool open) => AnimateVolumeEditor(open);

	void IContentAnimator.AnimateDiscordVolumeEditor(bool open) => AnimateDiscordVolumeEditor(open);
}
