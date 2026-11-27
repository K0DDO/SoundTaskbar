using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SoundTaskbar.Native;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace SoundTaskbar.Services;

public sealed class TaskbarAppearanceService : Abstractions.ITaskbarAppearanceSource
{
	private readonly DispatcherTimer _timer;

	private readonly Window _window;

	private readonly UISettings _uiSettings = new UISettings();

	private bool _disposed;

	private TaskbarAppearance? _last;

	public TaskbarAppearance Current { get; private set; } = Create(isLight: false);

	public event EventHandler<TaskbarAppearance>? Changed;

	public TaskbarAppearanceService(Window window)
	{
		//IL_0039: Unknown result type (might be due to invalid IL or missing references)
		//IL_003e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0058: Expected Obj, but got Unknown
		_window = window;
		_timer = new DispatcherTimer
		{
			Interval = TimeSpan.FromMilliseconds(1500.0)
		};
		_timer.Tick += (object? _, EventArgs _) =>
		{
			Refresh();
		};
		SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
	}

	public void Start()
	{
		Refresh(force: true);
		_timer.Start();
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			_timer.Stop();
			SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
		}
	}

	private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
	{
		((DispatcherObject)_window).Dispatcher.BeginInvoke((Delegate)(Action)(() =>
		{
			Refresh(force: true);
		}), Array.Empty<object>());
	}

	private void Refresh(bool force = false)
	{
		if (!_disposed)
		{
			TaskbarAppearance taskbarAppearance = Detect();
			if (force || _last == null || !_last.Equals(taskbarAppearance))
			{
				_last = taskbarAppearance;
				Current = taskbarAppearance;
				Changed?.Invoke(this, taskbarAppearance);
			}
		}
	}

	private TaskbarAppearance Detect()
	{
		System.Windows.Media.Color? traySample = SampleTrayColor();
		bool isLight = (traySample.HasValue ? (PerceivedBrightness(traySample.Value) > 160.0) : IsLightTaskbar());
		return Create(isLight, GetAccentColor(isLight), traySample);
	}

	private static TaskbarAppearance Create(bool isLight, System.Windows.Media.Color? accent = null, System.Windows.Media.Color? traySample = null)
	{
		System.Windows.Media.Color progressFill = accent ?? System.Windows.Media.Color.FromRgb(0, 120, 212);
		return new TaskbarAppearance
		{
			Foreground = (isLight ? System.Windows.Media.Color.FromRgb(26, 26, 26) : System.Windows.Media.Color.FromRgb(245, 245, 245)),
			MutedForeground = (isLight ? System.Windows.Media.Color.FromRgb(74, 74, 74) : System.Windows.Media.Color.FromRgb(200, 205, 214)),
			ProgressTrack = (isLight ? System.Windows.Media.Color.FromArgb(85, 0, 0, 0) : System.Windows.Media.Color.FromArgb(85, byte.MaxValue, byte.MaxValue, byte.MaxValue)),
			ProgressFill = progressFill,
			IsLight = isLight,
			TraySample = traySample
		};
	}

	private System.Windows.Media.Color GetAccentColor(bool isLight)
	{
		try
		{
			Windows.UI.Color colorValue = _uiSettings.GetColorValue(isLight ? UIColorType.AccentDark1 : UIColorType.AccentLight2);
			if (colorValue.A == 0)
			{
				colorValue = _uiSettings.GetColorValue(UIColorType.Accent);
			}
			return System.Windows.Media.Color.FromArgb(colorValue.A, colorValue.R, colorValue.G, colorValue.B);
		}
		catch
		{
		}
		try
		{
			using RegistryKey registryKey = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\DWM");
			if (registryKey?.GetValue("AccentColor") is int num)
			{
				return System.Windows.Media.Color.FromRgb((byte)(num & 0xFF), (byte)((num >> 8) & 0xFF), (byte)((num >> 16) & 0xFF));
			}
		}
		catch
		{
		}
		return System.Windows.Media.Color.FromRgb(0, 120, 212);
	}

	private static System.Windows.Media.Color? SampleTrayColor()
	{
		nint num = NativeMethods.FindWindow("Shell_TrayWnd", null);
		if (num == IntPtr.Zero)
		{
			return null;
		}
		nint num2 = NativeMethods.FindWindowEx(num, IntPtr.Zero, "TrayNotifyWnd", null);
		if (num2 == IntPtr.Zero || !NativeMethods.GetWindowRect(num2, out var lpRect) || lpRect.Width < 8)
		{
			if (!NativeMethods.GetWindowRect(num, out var lpRect2))
			{
				return null;
			}
			return SampleScreenColor(lpRect2.Left + 16, lpRect2.Top + Math.Max(2, lpRect2.Height / 2));
		}
		int y = lpRect.Top + Math.Max(2, lpRect.Height / 2);
		return SampleScreenColor(lpRect.Left + 8, y);
	}

	private static System.Windows.Media.Color? SampleScreenColor(int x, int y)
	{
		nint dC = NativeMethods.GetDC(IntPtr.Zero);
		if (dC == IntPtr.Zero)
		{
			return null;
		}
		try
		{
			int pixel = NativeMethods.GetPixel(dC, x, y);
			if (pixel == -1)
			{
				return null;
			}
			return System.Windows.Media.Color.FromRgb((byte)(pixel & 0xFF), (byte)((pixel >> 8) & 0xFF), (byte)((pixel >> 16) & 0xFF));
		}
		finally
		{
			NativeMethods.ReleaseDC(IntPtr.Zero, dC);
		}
	}

	private static double PerceivedBrightness(System.Windows.Media.Color c)
	{
		return 0.299 * (double)(int)c.R + 0.587 * (double)(int)c.G + 0.114 * (double)(int)c.B;
	}

	private static bool IsLightTaskbar()
	{
		try
		{
			using RegistryKey registryKey = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize");
			return registryKey?.GetValue("SystemUsesLightTheme") is int num && num != 0;
		}
		catch
		{
			return false;
		}
	}
}
