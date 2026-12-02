using System;
using System.Windows.Threading;
using SoundTaskbar.Abstractions;

namespace SoundTaskbar.Helpers;

/// <summary>
/// Coalesces WASAPI volume writes: first change applies immediately so the OS mixer
/// tracks the thumb; later moves throttle to ~16ms so the UI thread stays smooth.
/// </summary>
public sealed class DeferredAppVolume : IDisposable
{
	private const int MinIntervalMs = 16;

	private readonly IAppVolumeGateway _volume;
	private readonly DispatcherTimer _timer;
	private readonly Func<string?, float, bool>? _trySet;
	private string? _appId;
	private float _pending;
	private bool _hasPending;
	private long _lastAppliedTicks;
	private bool _disposed;

	public DeferredAppVolume(IAppVolumeGateway volume, Func<string?, float, bool>? trySet = null)
	{
		_volume = volume;
		_trySet = trySet;
		_timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(MinIntervalMs) };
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

		long sinceApply = Environment.TickCount64 - _lastAppliedTicks;
		if (_lastAppliedTicks == 0 || sinceApply >= MinIntervalMs)
		{
			Flush();
			return;
		}
		if (!_timer.IsEnabled)
		{
			_timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, MinIntervalMs - sinceApply));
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
			_lastAppliedTicks = LastWriteTicks;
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
