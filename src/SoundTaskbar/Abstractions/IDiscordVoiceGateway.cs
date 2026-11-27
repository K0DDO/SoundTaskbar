using System;
using System.Threading.Tasks;

namespace SoundTaskbar.Abstractions;

public interface IDiscordVoiceGateway : IDisposable
{
	bool IsConnected { get; }

	bool IsMuted { get; }

	bool IsDeafened { get; }

	bool IsSpeaking { get; }

	string? LastError { get; }

	event EventHandler? StateChanged;

	Task StartAsync();

	Task ToggleMuteAsync();

	Task ToggleDeafenAsync();

	void NudgeAuthorize();

	Task SetOutputVolumeAsync(float volume);
}