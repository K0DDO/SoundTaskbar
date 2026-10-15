namespace SoundTaskbar.Services;

public readonly record struct AppVolumeState(bool Found, float Volume, bool IsMuted, float Peak)
{
	public static AppVolumeState Missing { get; } = new AppVolumeState(Found: false, 0f, IsMuted: false, 0f);
}
