using System;
using SoundTaskbar.Services;

namespace SoundTaskbar.Abstractions;

public interface ITaskbarAppearanceSource : IDisposable
{
	TaskbarAppearance Current { get; }

	event EventHandler<TaskbarAppearance>? Changed;

	void Start();
}