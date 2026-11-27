using System;
using System.Windows.Threading;
using SoundTaskbar.Abstractions;

namespace SoundTaskbar.Helpers;

/// <summary>
/// Coalesces WASAPI volume writes so slider drag stays on the UI thread without
/// calling Core Audio on every mouse move.
/// </summary>
public sealed class DeferredAppVolume : IDisposable
{
	private readonly IAppVolumeGateway _volume;
	private readonly DispatcherTimer _timer;
	private readonly Func<string?, float, bool>? _trySet;
	private string? _appId;
	private float _pending;
	private bool _hasPending;
	private bool _disposed;

	public DeferredAppVolume(IAppVolumeGateway volume, Func<string?, float, bool>? trySet = null)
	{
		_volume = volume;
		_trySet = trySet;
		_timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(24) };
		_timer.Tick += (_, _) => Flush();
	}

	public long LastWriteTicks { get; private set; }

	public void Queue(string? appId, float volume)
	{
		if (_disposed)
		{
			return;
		}
		_appId = appId;
		_pending = Math.Clamp(volume, 0f, 1f);
		_hasPending = true;
		LastWriteTicks = Environment.TickCount64;
		if (!_timer.IsEnabled)
		{
			_timer.Start();
		}
	}

	public void Flush()
	{
		if (_disposed)
		{
			return;
		}
		_timer.Stop();
		while (_hasPending)
		{
			_hasPending = false;
			string? appId = _appId;
			float volume = _pending;
			LastWriteTicks = Environment.TickCount64;
			if (_trySet != null)
			{
				_trySet(appId, volume);
			}
			else
			{
				_volume.TrySetVolume(appId, volume);
			}
		}
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		Flush();
		_timer.Stop();
	}
}
