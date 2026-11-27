using System.ComponentModel;
using System.Windows.Input;
using SoundTaskbar.Abstractions.Timeline;

namespace SoundTaskbar.Abstractions;

/// <summary>
/// Common read-only slice shared by every chip presenter: the primary <c>MediaViewModel</c>,
/// parked <c>SideSessionViewModel</c> and the <c>DiscordViewModel</c> strip. Volume state is exposed
/// through <see cref="VolumePresenter"/> (VolumeLevel / PeakLevel / IsMuted / IsVolumeEditorOpen).
/// </summary>
public interface IChipPresenter : INotifyPropertyChanged
{
	/// <summary>SMTC session identity. <c>null</c> for chips without a session (Discord, idle primary).</summary>
	string? SessionKey { get; }

	/// <summary>Process/app identity used for per-app volume (Discord: <c>Discord.exe</c>).</summary>
	string? AppId { get; }

	/// <summary>Display name (track title for media chips, "Discord" for Discord).</summary>
	string Title { get; }

	/// <summary>Media: playback state. Discord: speaking.</summary>
	bool IsPlaying { get; }

	/// <summary>Play/pause (media) toggle, or <c>null</c> when the chip has none (Discord).</summary>
	ICommand? PlayPauseCommand { get; }

	/// <summary>Shared per-chip volume behavior and state.</summary>
	IChipVolumePresenter VolumePresenter { get; }

	/// <summary>Timeline pipeline for media chips; <c>null</c> for Discord.</summary>
	IMediaTimelinePipeline? Timeline { get; }
}
