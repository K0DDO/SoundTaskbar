namespace SoundTaskbar.Services;

/// <param name="Peak">Raw session meter (pre app/master volume).</param>
/// <param name="MasterVolume">Windows endpoint master scalar (0..1).</param>
/// <param name="MasterMuted">Windows endpoint mute.</param>
public readonly record struct AppVolumeState(
	bool Found,
	float Volume,
	bool IsMuted,
	float Peak,
	bool IsActive = false,
	float MasterVolume = 1f,
	bool MasterMuted = false)
{
	public static AppVolumeState Missing { get; } = new AppVolumeState(
		Found: false, 0f, IsMuted: false, 0f, IsActive: false, MasterVolume: 1f, MasterMuted: false);

	/// <summary>App is currently rendering audio (WASAPI Active and/or audible peak).</summary>
	public bool IsAudible => Found && !IsMuted && Volume > 0.001f && (IsActive || Peak > 0.02f);
}
