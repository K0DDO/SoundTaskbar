namespace SoundTaskbar.Services;

public readonly record struct AppVolumeState(bool Found, float Volume, bool IsMuted, float Peak, bool IsActive = false)
{
	public static AppVolumeState Missing { get; } = new AppVolumeState(Found: false, 0f, IsMuted: false, 0f, IsActive: false);

	/// <summary>App is currently rendering audio (WASAPI Active and/or audible peak).</summary>
	public bool IsAudible => Found && !IsMuted && Volume > 0.001f && (IsActive || Peak > 0.02f);
}
