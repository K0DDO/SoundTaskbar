using System.Threading.Tasks;
using SoundTaskbar.ViewModels;

namespace SoundTaskbar.Abstractions;

/// <summary>
/// Content-morph seam (title/artwork/time/lyrics inside a block). Distinct from structural
/// layout transitions, which go through <see cref="ITransitionRunner"/>.
/// </summary>
public interface IContentAnimator
{
	/// <summary>Same-playback primary chip swap (cube transition).</summary>
	Task RunPrimarySwapAsync(PrimarySwapEventArgs e);

	/// <summary>Build ghost faces for the upcoming track skip.</summary>
	void PrepareTrackSkip(TrackSkipEventArgs e);

	/// <summary>Start the track-skip slide plus timeline slash-morph.</summary>
	void CommitTrackSkip(TrackSkipEventArgs e);

	void CancelTrackSkip();

	/// <summary>Animate the synced lyrics line change (cube advance).</summary>
	void ChangeLyricsLine();

	void StopLyricsCube(bool removeGhost);

	void AnimateVolumeEditor(bool open);

	void AnimateDiscordVolumeEditor(bool open);
}
