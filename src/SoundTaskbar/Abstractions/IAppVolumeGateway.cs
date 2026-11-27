using System;
using SoundTaskbar.Services;

namespace SoundTaskbar.Abstractions;

public interface IAppVolumeGateway : IDisposable
{
	AppVolumeState GetState(string? appId, bool forceRefresh = false);

	bool TrySetVolume(string? appId, float volume);

	bool TryToggleMute(string? appId);

	bool IsAppRunning(string? appId);
}