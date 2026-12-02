using System;
using System.ComponentModel;
using System.Windows.Threading;
using SoundTaskbar.Abstractions;
using SoundTaskbar.Helpers;
using SoundTaskbar.Services;

namespace SoundTaskbar.Domain.Volume;

public sealed class ChipVolumePresenter : IChipVolumePresenter
{
	private const long DragGuardMs = 450;
	private const long WriteGraceMs = 280;
	private const float SyncEpsilon = 0.004f;
	private const float ChangeEpsilon = 0.0005f;
	private const float MuteEpsilon = 0.001f;
	/// <summary>
	/// WASAPI session peaks for music rarely hit 1.0; scale so loud content can reach
	/// the yellow/red band when app + Windows master are maxed.
	/// </summary>
	private const float PeakDisplayGain = 2.2f;

	private readonly IAppVolumeGateway _volume;
	private readonly DeferredAppVolume _write;
	private readonly DispatcherTimer _hideTimer;
	private readonly bool _unmuteOnVolumeRaise;
	private float _volumeLevel = 1f;
	private double _peakLevel;
	private bool _isMuted;
	private bool _canControlVolume;
	private bool _isVolumeEditorOpen;
	private long _writeTicks;
	private bool _disposed;

	/// <param name="trySet">Optional custom writer (Discord multi-exe fallback); same contract as <see cref="DeferredAppVolume"/>.</param>
	/// <param name="unmuteOnVolumeRaise">Clear <see cref="IsMuted"/> locally when the user raises the slider above zero.</param>
	public ChipVolumePresenter(
		IAppVolumeGateway volume,
		Func<string?, float, bool>? trySet = null,
		bool unmuteOnVolumeRaise = true)
	{
		_volume = volume ?? throw new ArgumentNullException(nameof(volume));
		_unmuteOnVolumeRaise = unmuteOnVolumeRaise;
		_write = new DeferredAppVolume(volume, trySet);
		_hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
		_hideTimer.Tick += (_, _) =>
		{
			_hideTimer.Stop();
			IsVolumeEditorOpen = false;
		};
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	public float VolumeLevel => _volumeLevel;

	public double PeakLevel => _peakLevel;

	public bool IsMuted => _isMuted;

	public bool CanControlVolume => _canControlVolume;

	public bool IsVolumeEditorOpen
	{
		get => _isVolumeEditorOpen;
		set
		{
			if (_isVolumeEditorOpen == value)
			{
				return;
			}
			_isVolumeEditorOpen = value;
			Raise(nameof(IsVolumeEditorOpen));
			if (value)
			{
				BounceHideTimer();
			}
			else
			{
				_hideTimer.Stop();
			}
		}
	}

	public bool IsDragGuardActive => _isVolumeEditorOpen && Environment.TickCount64 - _writeTicks < DragGuardMs;

	public void Refresh(string? appId, bool force = false, bool? editorOpen = null)
	{
		if (editorOpen.HasValue)
		{
			IsVolumeEditorOpen = editorOpen.Value;
		}
		if (_disposed || string.IsNullOrWhiteSpace(appId))
		{
			SetCanControl(false);
			SetPeak(0.0);
			return;
		}
		// Skip WASAPI reads while the user is dragging — keeps the thumb sticky.
		if (!force && IsDragGuardActive)
		{
			return;
		}
		ApplyState(appId, _volume.GetState(appId), force);
	}

	public void ApplyState(string? appId, AppVolumeState state, bool force = false)
	{
		if (_disposed)
		{
			return;
		}
		SetCanControl(state.Found);
		if (!state.Found)
		{
			SetPeak(0.0);
			CloseEditor();
			return;
		}
		if (force || (Environment.TickCount64 - _writeTicks >= WriteGraceMs && Math.Abs(state.Volume - _volumeLevel) > SyncEpsilon))
		{
			SetVolumeLevel(state.Volume);
		}
		SetMuted(state.IsMuted);
		// Audible ≈ session peak × per-app volume × Windows master (not the old 0.2+0.8 hack).
		if (state.IsMuted || state.MasterMuted || state.Volume <= MuteEpsilon || state.MasterVolume <= MuteEpsilon)
		{
			SetPeak(0.0);
		}
		else
		{
			float audible = state.Peak * state.Volume * state.MasterVolume;
			SetPeak(Math.Clamp(audible * PeakDisplayGain, 0f, 1f));
		}
	}

	public bool ToggleMute(string? appId)
	{
		if (_disposed || !_canControlVolume || string.IsNullOrWhiteSpace(appId) || !_volume.TryToggleMute(appId))
		{
			return false;
		}
		_writeTicks = Environment.TickCount64;
		Refresh(appId);
		if (_isVolumeEditorOpen)
		{
			BounceHideTimer();
		}
		return true;
	}

	public void QueueVolume(string? appId, float volume)
	{
		float level = Math.Clamp(volume, 0f, 1f);
		if (Math.Abs(_volumeLevel - level) < ChangeEpsilon)
		{
			return;
		}
		if (!_disposed && _canControlVolume && !string.IsNullOrWhiteSpace(appId))
		{
			_write.Queue(appId, level);
			_writeTicks = _write.LastWriteTicks;
		}
		SetVolumeLevel(level);
		if (_unmuteOnVolumeRaise && _volumeLevel > MuteEpsilon)
		{
			SetMuted(false);
		}
		if (_isVolumeEditorOpen)
		{
			BounceHideTimer();
		}
	}

	public void CloseEditor()
	{
		if (_isVolumeEditorOpen)
		{
			IsVolumeEditorOpen = false;
		}
	}

	public void ClearPeak() => SetPeak(0.0);

	public void BounceHideTimer()
	{
		if (_disposed)
		{
			return;
		}
		_hideTimer.Stop();
		_hideTimer.Start();
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		_hideTimer.Stop();
		_write.Dispose();
	}

	private void SetVolumeLevel(float level)
	{
		level = Math.Clamp(level, 0f, 1f);
		if (Math.Abs(_volumeLevel - level) < ChangeEpsilon)
		{
			return;
		}
		_volumeLevel = level;
		Raise(nameof(VolumeLevel));
	}

	private void SetMuted(bool muted)
	{
		if (_isMuted == muted)
		{
			return;
		}
		_isMuted = muted;
		Raise(nameof(IsMuted));
	}

	private void SetCanControl(bool value)
	{
		if (_canControlVolume == value)
		{
			return;
		}
		_canControlVolume = value;
		Raise(nameof(CanControlVolume));
	}

	private void SetPeak(double value)
	{
		if (_peakLevel.Equals(value))
		{
			return;
		}
		_peakLevel = value;
		Raise(nameof(PeakLevel));
	}

	private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
