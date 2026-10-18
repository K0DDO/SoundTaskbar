using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SoundTaskbar.Helpers;
using SoundTaskbar.Services;

namespace SoundTaskbar.ViewModels;

public sealed class DiscordViewModel : INotifyPropertyChanged, IDisposable
{
	public const double ChromeWidth = 98.0;
	/// <summary>Volume steals mic+deafen in-place — shell width must not grow.</summary>
	public const double VolumeExtraWidth = 0.0;
	/// <summary>Equal visual slots for mic / headphones / volume (full hitbox).</summary>
	public const double ButtonSlotWidth = 26.0;
	public const double MicHostWidth = ButtonSlotWidth;
	public const double DeafenHostWidth = ButtonSlotWidth;
	public const double VolumeClosedWidth = ButtonSlotWidth;
	public const double VolumeOpenWidth = MicHostWidth + DeafenHostWidth + VolumeClosedWidth;
	/// <summary>Primary-chip style: slider left of pinned speaker button.</summary>
	public const double VolumeSliderWidth = 50.0;

	private static readonly Brush IdleBrush = CreateBrush(0xF2, 0xF4, 0xF7);
	private static readonly Brush DangerBrush = CreateBrush(0xEF, 0x44, 0x44);

	private readonly DiscordRpcService _rpc = new();
	private readonly AppVolumeService _volume;
	private readonly DispatcherTimer _processTimer;
	private readonly DispatcherTimer _volumeTicker;
	private readonly DispatcherTimer _volumeHideTimer;
	private bool _disposed;
	private bool _processRunning;
	private bool _showPreferred;
	private bool _isMuted;
	private bool _isDeafened;
	private bool _isSpeaking;
	private float _discordAppVolume = 1f;
	private bool _isAppMuted;
	private bool _isVolumeEditorOpen;
	private bool _canControlVolume;
	private bool _suppressVolumeWrite;
	private long _volumeWriteTicks;

	public DiscordViewModel(AppVolumeService volume)
	{
		_volume = volume;
		_showPreferred = LoadShowPreference();
		ToggleMuteCommand = new RelayCommand(async _ => await _rpc.ToggleMuteAsync(), _ => IsVisible && _rpc.IsConnected);
		ToggleDeafenCommand = new RelayCommand(async _ => await _rpc.ToggleDeafenAsync(), _ => IsVisible && _rpc.IsConnected);
		ToggleVolumeCommand = new RelayCommand(_ =>
		{
			IsVolumeEditorOpen = !IsVolumeEditorOpen;
		}, _ => IsVisible && CanControlVolume);
		ToggleAppMuteCommand = new RelayCommand(_ =>
		{
			if (_volume.TryToggleMute("Discord.exe"))
			{
				RefreshAppVolume(force: true);
				BounceVolumeHideTimer();
			}
		}, _ => IsVisible && CanControlVolume);
		_processTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
		_processTimer.Tick += (_, _) => RefreshProcessRunning();
		_volumeTicker = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
		_volumeTicker.Tick += (_, _) => RefreshAppVolume(force: false);
		_volumeHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
		_volumeHideTimer.Tick += (_, _) =>
		{
			_volumeHideTimer.Stop();
			IsVolumeEditorOpen = false;
		};
		_rpc.StateChanged += OnRpcStateChanged;
	}

	public event PropertyChangedEventHandler? PropertyChanged;
	public event EventHandler? VisibilityChanged;

	public ICommand ToggleMuteCommand { get; }
	public ICommand ToggleDeafenCommand { get; }
	public ICommand ToggleVolumeCommand { get; }
	public ICommand ToggleAppMuteCommand { get; }

	public bool IsVisible => _processRunning && _showPreferred;

	public bool ShowDiscord
	{
		get => _showPreferred;
		set
		{
			if (!Set(ref _showPreferred, value))
			{
				return;
			}
			SaveShowPreference(value);
			OnPropertyChanged(nameof(IsVisible));
			OnPropertyChanged(nameof(Chrome));
			if (!value && IsVolumeEditorOpen)
			{
				IsVolumeEditorOpen = false;
			}
			VisibilityChanged?.Invoke(this, EventArgs.Empty);
			CommandManager.InvalidateRequerySuggested();
		}
	}

	public bool IsMuted
	{
		get => _isMuted;
		private set
		{
			if (Set(ref _isMuted, value))
			{
				OnPropertyChanged(nameof(MuteGlyph));
				OnPropertyChanged(nameof(MuteColor));
			}
		}
	}

	public bool IsDeafened
	{
		get => _isDeafened;
		private set
		{
			if (Set(ref _isDeafened, value))
			{
				OnPropertyChanged(nameof(DeafenGlyph));
				OnPropertyChanged(nameof(DeafenBrush));
				OnPropertyChanged(nameof(MuteColor));
			}
		}
	}

	public bool IsSpeaking
	{
		get => _isSpeaking;
		private set
		{
			if (Set(ref _isSpeaking, value))
			{
				OnPropertyChanged(nameof(MuteColor));
			}
		}
	}

	public float DiscordAppVolume
	{
		get => _discordAppVolume;
		set
		{
			float v = Math.Clamp(value, 0f, 1f);
			if (Math.Abs(_discordAppVolume - v) < 0.001f)
			{
				return;
			}
			_discordAppVolume = v;
			OnPropertyChanged();
			OnPropertyChanged(nameof(VolumeGlyph));
			OnPropertyChanged(nameof(AppMuteGlyph));
			OnPropertyChanged(nameof(IsEffectivelyMuted));
			if (!_suppressVolumeWrite)
			{
				_volumeWriteTicks = Environment.TickCount64;
				_volume.TrySetVolume("Discord.exe", v);
				if (IsVolumeEditorOpen)
				{
					BounceVolumeHideTimer();
				}
			}
		}
	}

	public bool IsVolumeEditorOpen
	{
		get => _isVolumeEditorOpen;
		set
		{
			if (!Set(ref _isVolumeEditorOpen, value))
			{
				return;
			}
			if (value)
			{
				BounceVolumeHideTimer();
			}
			else
			{
				_volumeHideTimer.Stop();
			}
			// Width stays constant (steal mic/deafen) — do not nudge the media shell.
		}
	}

	public bool CanControlVolume
	{
		get => _canControlVolume;
		private set => Set(ref _canControlVolume, value);
	}

	public bool IsEffectivelyMuted => _isAppMuted || DiscordAppVolume <= 0.001f;

	public string MuteGlyph => IsMuted ? "\uE720" : "\uE1D6"; // MicOff / Microphone
	public string DeafenGlyph => "\uE7F6"; // Headphones
	/// <summary>Same speaker glyphs as the primary (right) chip.</summary>
	public string VolumeGlyph
	{
		get
		{
			if (!CanControlVolume)
			{
				return "\uE767";
			}
			if (IsEffectivelyMuted)
			{
				return "\uE74F";
			}
			return DiscordAppVolume < 0.35f ? "\uE993" : "\uE994";
		}
	}
	public string AppMuteGlyph => IsEffectivelyMuted ? "\uE74F" : "\uE767";
	public Color MuteColor
	{
		get
		{
			if (IsMuted || IsDeafened)
			{
				return Color.FromRgb(0xEF, 0x44, 0x44);
			}
			if (IsSpeaking)
			{
				return Color.FromRgb(0x57, 0xF2, 0x87);
			}
			return Color.FromRgb(0xF2, 0xF4, 0xF7);
		}
	}

	public Brush DeafenBrush => IsDeafened ? DangerBrush : IdleBrush;

	public double Chrome => IsVisible
		? ChromeWidth + (IsVolumeEditorOpen ? VolumeExtraWidth : 0.0)
		: 0.0;

	public async Task InitializeAsync()
	{
		RefreshProcessRunning();
		_processTimer.Start();
		_volumeTicker.Start();
		await _rpc.StartAsync();
	}

	private void OnRpcStateChanged(object? sender, EventArgs e)
	{
		Application current = Application.Current;
		Dispatcher? dispatcher = current?.Dispatcher;
		if (dispatcher == null)
		{
			return;
		}
		dispatcher.InvokeAsync(() =>
		{
			IsMuted = _rpc.IsMuted;
			IsDeafened = _rpc.IsDeafened;
			IsSpeaking = _rpc.IsSpeaking;
			CommandManager.InvalidateRequerySuggested();
		});
	}

	private void RefreshProcessRunning()
	{
		bool running = IsDiscordProcessRunning();
		if (running == _processRunning)
		{
			return;
		}
		_processRunning = running;
		OnPropertyChanged(nameof(IsVisible));
		OnPropertyChanged(nameof(Chrome));
		VisibilityChanged?.Invoke(this, EventArgs.Empty);
		CommandManager.InvalidateRequerySuggested();
	}

	private void RefreshAppVolume(bool force)
	{
		if (!IsVisible)
		{
			CanControlVolume = false;
			return;
		}

		AppVolumeState state = _volume.GetState("Discord.exe");
		CanControlVolume = state.Found;
		if (!state.Found)
		{
			if (IsVolumeEditorOpen)
			{
				IsVolumeEditorOpen = false;
			}
			return;
		}

		bool mutedChanged = _isAppMuted != state.IsMuted;
		_isAppMuted = state.IsMuted;
		if (force || Environment.TickCount64 - _volumeWriteTicks >= 280 && Math.Abs(state.Volume - _discordAppVolume) > 0.004f)
		{
			_suppressVolumeWrite = true;
			try
			{
				DiscordAppVolume = state.Volume;
			}
			finally
			{
				_suppressVolumeWrite = false;
			}
		}
		if (mutedChanged)
		{
			OnPropertyChanged(nameof(VolumeGlyph));
			OnPropertyChanged(nameof(AppMuteGlyph));
			OnPropertyChanged(nameof(IsEffectivelyMuted));
		}
		else
		{
			OnPropertyChanged(nameof(VolumeGlyph));
		}
	}

	private static bool IsDiscordProcessRunning()
	{
		try
		{
			foreach (string name in new[] { "Discord", "DiscordPTB", "DiscordCanary", "DiscordDevelopment" })
			{
				Process[] list = Process.GetProcessesByName(name);
				try
				{
					if (list.Length > 0)
					{
						return true;
					}
				}
				finally
				{
					foreach (Process p in list)
					{
						p.Dispose();
					}
				}
			}
		}
		catch
		{
		}
		return false;
	}

	private static Brush CreateBrush(byte r, byte g, byte b)
	{
		SolidColorBrush brush = new(Color.FromRgb(r, g, b));
		brush.Freeze();
		return brush;
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		_processTimer.Stop();
		_volumeTicker.Stop();
		_volumeHideTimer.Stop();
		_rpc.StateChanged -= OnRpcStateChanged;
		_rpc.Dispose();
	}

	private void BounceVolumeHideTimer()
	{
		_volumeHideTimer.Stop();
		_volumeHideTimer.Start();
	}

	private static bool LoadShowPreference()
	{
		try
		{
			string path = ShowSettingsPath();
			if (!File.Exists(path))
			{
				return true;
			}
			return !string.Equals(File.ReadAllText(path).Trim(), "0", StringComparison.Ordinal);
		}
		catch
		{
			return true;
		}
	}

	private static void SaveShowPreference(bool enabled)
	{
		try
		{
			string path = ShowSettingsPath();
			string? dir = Path.GetDirectoryName(path);
			if (!string.IsNullOrEmpty(dir))
			{
				Directory.CreateDirectory(dir);
			}
			File.WriteAllText(path, enabled ? "1" : "0");
		}
		catch
		{
		}
	}

	private static string ShowSettingsPath() =>
		Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoundTaskbar", "discord_show");

	private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
	{
		if (Equals(field, value))
		{
			return false;
		}
		field = value;
		OnPropertyChanged(name);
		return true;
	}

	private void OnPropertyChanged([CallerMemberName] string? name = null) =>
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
