using System;
using System.ComponentModel;
using SoundTaskbar.Services;

namespace SoundTaskbar.Abstractions;

/// <summary>
/// Shared per-chip volume UI behavior: WASAPI state sampling, drag-guarded writes,
/// peak meter and slider auto-hide. View models own one presenter and forward its
/// <see cref="INotifyPropertyChanged.PropertyChanged"/> events to their bindable surface.
/// Raised property names: <c>VolumeLevel</c>, <c>PeakLevel</c>, <c>IsMuted</c>,
/// <c>CanControlVolume</c>, <c>IsVolumeEditorOpen</c>.
/// </summary>
public interface IChipVolumePresenter : INotifyPropertyChanged, IDisposable
{
	float VolumeLevel { get; }

	double PeakLevel { get; }

	bool IsMuted { get; }

	bool CanControlVolume { get; }

	bool IsVolumeEditorOpen { get; set; }

	/// <summary>True while the editor is open and a user write happened moments ago (WASAPI reads are skipped).</summary>
	bool IsDragGuardActive { get; }

	/// <summary>
	/// Samples the gateway for <paramref name="appId"/> (skipped while the user is dragging
	/// unless <paramref name="force"/>). When <paramref name="editorOpen"/> is provided the
	/// editor state is synced to it first.
	/// </summary>
	void Refresh(string? appId, bool force = false, bool? editorOpen = null);

	/// <summary>
	/// Applies an already-sampled state (for callers that resolve the app id themselves,
	/// e.g. Discord exe variants) with the same logic as <see cref="Refresh"/>.
	/// </summary>
	void ApplyState(string? appId, AppVolumeState state, bool force = false);

	/// <summary>Toggles app mute; returns true when the gateway accepted it.</summary>
	bool ToggleMute(string? appId);

	/// <summary>User-driven volume change (slider): updates level and queues a coalesced write.</summary>
	void QueueVolume(string? appId, float volume);

	void CloseEditor();

	/// <summary>Zeroes the peak meter without touching volume/mute state.</summary>
	void ClearPeak();

	void BounceHideTimer();
}
