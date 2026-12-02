using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SoundTaskbar.Native;

namespace SoundTaskbar.Services;

public sealed class TaskbarHostService : Abstractions.ITaskbarHost
{
	private readonly Window _window;
	private readonly DispatcherTimer _timer;

	private nint _hwnd;
	private bool _hooked;
	private bool _disposed;

	private int _lastWidth = int.MinValue;
	private int _lastHeight = int.MinValue;
	private int _lastRegionLeft = int.MinValue;
	private int _lastRegionWidth = int.MinValue;
	private int _lastRevealWidth = int.MinValue;
	private int _lastDiscordLeft = int.MinValue;
	private int _lastDiscordWidth = int.MinValue;
	private bool _lastSplit;

	private double _desiredMediaWidthDip = 310.0;
	private double _desiredDiscordWidthDip;
	private double _revealFraction = 1.0;

	private nint _taskbar;
	private nint _tray;

	private bool _regionDirty;
	private bool _renderHooked;

	private bool _geometryCached;
	private long _geometryCacheTick;
	private double _cachedDpiScale = 1.0;
	private NativeMethods.RECT _cachedTaskbarRect;
	private NativeMethods.RECT _cachedTrayRect;
	private NativeMethods.POINT _cachedTaskbarClient;
	private int _cachedCenterClusterLeft = int.MinValue;
	private bool _cachedCentered;
	private bool? _lastKnownCentered;
	private CancellationTokenSource? _alignWatchCts;
	private int _alignSettleEpoch;
	/// <summary>
	/// After left→center, Start HWND stays on the left for ~1s while Explorer animates.
	/// Prefer geometric center so we split immediately instead of overlapping the tray slot.
	/// </summary>
	private long _preferGeometricCenterUntilMs;
	private const int GeometryCacheMs = 120;

	public double DesiredMediaWidthDip
	{
		get => _desiredMediaWidthDip;
		set
		{
			double next = value <= 0.5 ? 0.0 : Math.Clamp(value, 120.0, 1100.0);
			if (Math.Abs(_desiredMediaWidthDip - next) < 0.25)
			{
				return;
			}
			_desiredMediaWidthDip = next;
			ScheduleRegionUpdate();
		}
	}

	public double DesiredDiscordWidthDip
	{
		get => _desiredDiscordWidthDip;
		set
		{
			double next = value <= 0.5 ? 0.0 : Math.Clamp(value, 40.0, 400.0);
			if (Math.Abs(_desiredDiscordWidthDip - next) < 0.25)
			{
				return;
			}
			_desiredDiscordWidthDip = next;
			ScheduleRegionUpdate();
		}
	}

	public double DesiredWidgetWidthDip
	{
		get => _desiredMediaWidthDip + _desiredDiscordWidthDip;
		set
		{
			// Legacy combined setter → media only (Discord driven separately).
			DesiredMediaWidthDip = value;
		}
	}

	public double RevealFraction
	{
		get => _revealFraction;
		set
		{
			double next = Math.Clamp(value, 0.0, 1.0);
			if (Math.Abs(_revealFraction - next) < 0.0005)
			{
				return;
			}
			_revealFraction = next;
			ScheduleRegionUpdate();
		}
	}

	public event EventHandler<TaskbarLayout>? LayoutChanged;

	public TaskbarHostService(Window window)
	{
		_window = window;
		_timer = new DispatcherTimer
		{
			// Keep probing while Explorer animates Start between left/center.
			Interval = TimeSpan.FromMilliseconds(350)
		};
		_timer.Tick += (_, _) => CheckAlignmentAndPosition();
		SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
	}

	public void FlushRegion()
	{
		CancelScheduledRegionUpdate();
		AttachAndPosition(forceGeometry: true);
	}

	public void Start()
	{
		_hwnd = new WindowInteropHelper(_window).EnsureHandle();
		if (!_hooked && PresentationSource.FromVisual(_window) is HwndSource hwndSource)
		{
			hwndSource.AddHook(WndProc);
			_hooked = true;
		}

		_lastKnownCentered = IsTaskbarAlignmentCentered();
		AttachAndPosition(forceGeometry: true);
		NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);
		_timer.Start();
		StartAlignmentRegistryWatch();
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}

		_disposed = true;
		_alignSettleEpoch++;
		CancelScheduledRegionUpdate();
		_timer.Stop();
		SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
		_geometryCached = false;
		try
		{
			_alignWatchCts?.Cancel();
			_alignWatchCts?.Dispose();
		}
		catch
		{
		}
		_alignWatchCts = null;

		if (_hwnd != IntPtr.Zero && NativeMethods.IsWindow(_hwnd))
		{
			NativeMethods.SetWindowRgn(_hwnd, IntPtr.Zero, bRedraw: true);
			NativeMethods.SetParent(_hwnd, IntPtr.Zero);
			int style = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_STYLE);
			style = (style & ~NativeMethods.WS_CHILD) | NativeMethods.WS_POPUP;
			NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_STYLE, style);
		}
	}

	private void CheckAlignmentAndPosition()
	{
		bool centered = IsTaskbarAlignmentCentered();
		bool changed = _lastKnownCentered != centered;
		_lastKnownCentered = centered;
		if (changed)
		{
			OnTaskbarAlignmentChanged();
			return;
		}
		AttachAndPosition(forceGeometry: true);
	}

	private void OnTaskbarAlignmentChanged()
	{
		_geometryCached = false;
		_lastWidth = int.MinValue;
		_lastRegionLeft = int.MinValue;
		_lastDiscordLeft = int.MinValue;
		_lastSplit = false;
		// left→center: Start button has not moved yet — don't wait on its HWND.
		if (_lastKnownCentered == true)
		{
			_preferGeometricCenterUntilMs = Environment.TickCount64 + 1400;
		}
		else
		{
			_preferGeometricCenterUntilMs = 0;
		}
		AttachAndPosition(forceGeometry: true);
		StartAlignmentSettleBurst();
	}

	private void StartAlignmentSettleBurst()
	{
		int epoch = ++_alignSettleEpoch;
		_ = Task.Run(async () =>
		{
			// Fast snaps first (left→center overlap window), then slower follow of Start.
			int[] delaysMs = { 40, 40, 50, 50, 70, 70, 90, 90, 110, 110, 130, 150, 150, 180 };
			foreach (int delay in delaysMs)
			{
				await Task.Delay(delay).ConfigureAwait(false);
				if (_disposed || epoch != _alignSettleEpoch)
				{
					return;
				}
				await _window.Dispatcher.InvokeAsync(() =>
				{
					if (_disposed || epoch != _alignSettleEpoch)
					{
						return;
					}
					_geometryCached = false;
					AttachAndPosition(forceGeometry: true);
				});
			}
		});
	}

	private void StartAlignmentRegistryWatch()
	{
		_alignWatchCts?.Cancel();
		_alignWatchCts?.Dispose();
		_alignWatchCts = new CancellationTokenSource();
		CancellationToken token = _alignWatchCts.Token;
		_ = Task.Run(() => WatchTaskbarAlignmentRegistry(token), token);
	}

	private void WatchTaskbarAlignmentRegistry(CancellationToken token)
	{
		while (!token.IsCancellationRequested && !_disposed)
		{
			try
			{
				using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
					@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
					writable: false);
				if (key?.Handle == null || key.Handle.IsInvalid)
				{
					if (token.WaitHandle.WaitOne(500))
					{
						return;
					}
					continue;
				}

				using var changed = new ManualResetEvent(false);
				int err = NativeMethods.RegNotifyChangeKeyValue(
					key.Handle.DangerousGetHandle(),
					bWatchSubtree: false,
					NativeMethods.REG_NOTIFY_CHANGE_NAME | NativeMethods.REG_NOTIFY_CHANGE_LAST_SET,
					changed.SafeWaitHandle.DangerousGetHandle(),
					fAsynchronous: true);
				if (err != 0)
				{
					if (token.WaitHandle.WaitOne(500))
					{
						return;
					}
					continue;
				}

				int signaled = WaitHandle.WaitAny(new[] { changed, token.WaitHandle });
				if (signaled != 0 || token.IsCancellationRequested || _disposed)
				{
					return;
				}

				_window.Dispatcher.BeginInvoke(new Action(() =>
				{
					if (_disposed)
					{
						return;
					}
					bool centered = IsTaskbarAlignmentCentered();
					if (_lastKnownCentered == centered)
					{
						// Value may be unchanged but Start is moving — still settle.
						_geometryCached = false;
						AttachAndPosition(forceGeometry: true);
						return;
					}
					_lastKnownCentered = centered;
					OnTaskbarAlignmentChanged();
				}));
			}
			catch
			{
				if (token.WaitHandle.WaitOne(500))
				{
					return;
				}
			}
		}
	}

	private void ScheduleRegionUpdate()
	{
		if (_disposed)
		{
			return;
		}

		_regionDirty = true;
		if (_renderHooked)
		{
			return;
		}

		_renderHooked = true;
		CompositionTarget.Rendering += OnCompositionRendering;
	}

	private void CancelScheduledRegionUpdate()
	{
		_regionDirty = false;
		if (!_renderHooked)
		{
			return;
		}

		CompositionTarget.Rendering -= OnCompositionRendering;
		_renderHooked = false;
	}

	private void OnCompositionRendering(object? sender, EventArgs e)
	{
		CompositionTarget.Rendering -= OnCompositionRendering;
		_renderHooked = false;
		if (!_regionDirty || _disposed)
		{
			return;
		}

		_regionDirty = false;
		UpdateRegion(forceGeometry: false);
	}

	private void OnDisplaySettingsChanged(object? sender, EventArgs e)
	{
		_geometryCached = false;
		_window.Dispatcher.BeginInvoke(new Action(() => AttachAndPosition(forceGeometry: true)));
	}

	private void AttachAndPosition(bool forceGeometry)
	{
		if (_disposed || _hwnd == IntPtr.Zero || !NativeMethods.IsWindow(_hwnd))
		{
			return;
		}

		nint taskbar = NativeMethods.FindWindow("Shell_TrayWnd", null);
		if (taskbar == IntPtr.Zero || !NativeMethods.IsWindow(taskbar))
		{
			return;
		}

		int style = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_STYLE);
		int wantStyle = (style & 0x7FFFFFFF & ~0x00C00000 & ~0x00040000 & ~0x00080000)
						| NativeMethods.WS_CHILD
						| NativeMethods.WS_VISIBLE;
		if (wantStyle != style)
		{
			NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_STYLE, wantStyle);
		}

		int ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
		int wantEx = ex | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW;
		if (wantEx != ex)
		{
			NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, wantEx);
		}

		if (NativeMethods.GetParent(_hwnd) != taskbar)
		{
			NativeMethods.SetParent(_hwnd, taskbar);
			_geometryCached = false;
		}

		_taskbar = taskbar;
		_tray = NativeMethods.FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
		Position(_taskbar, _tray, forceGeometry);
	}

	private void UpdateRegion(bool forceGeometry)
	{
		if (_disposed || _hwnd == IntPtr.Zero)
		{
			return;
		}

		if (_taskbar == IntPtr.Zero
			|| !NativeMethods.IsWindow(_taskbar)
			|| NativeMethods.GetParent(_hwnd) != _taskbar)
		{
			AttachAndPosition(forceGeometry: true);
			return;
		}

		Position(_taskbar, _tray, forceGeometry);
	}

	private void Position(nint taskbar, nint tray, bool forceGeometry)
	{
		long now = Environment.TickCount64;
		bool centeredNow = IsTaskbarAlignmentCentered();
		if (_lastKnownCentered != centeredNow)
		{
			_lastKnownCentered = centeredNow;
			forceGeometry = true;
			_geometryCached = false;
			if (centeredNow)
			{
				_preferGeometricCenterUntilMs = Environment.TickCount64 + 1400;
			}
			else
			{
				_preferGeometricCenterUntilMs = 0;
			}
			StartAlignmentSettleBurst();
		}

		bool cacheFresh = _geometryCached
						 && !forceGeometry
						 && now - _geometryCacheTick < GeometryCacheMs
						 && _cachedCentered == centeredNow;

		NativeMethods.RECT taskbarRect;
		NativeMethods.RECT trayRect;
		double dpiScale;
		NativeMethods.POINT taskbarClient;
		bool centered;
		int centerClusterLeft;

		if (cacheFresh)
		{
			taskbarRect = _cachedTaskbarRect;
			trayRect = _cachedTrayRect;
			dpiScale = _cachedDpiScale;
			taskbarClient = _cachedTaskbarClient;
			centered = _cachedCentered;
			centerClusterLeft = _cachedCenterClusterLeft;
		}
		else
		{
			if (!NativeMethods.GetWindowRect(taskbar, out taskbarRect))
			{
				return;
			}

			uint dpi = NativeMethods.GetDpiForWindow(taskbar);
			dpiScale = dpi == 0 ? 1.0 : dpi / 96.0;
			if (tray == IntPtr.Zero || !NativeMethods.GetWindowRect(tray, out trayRect))
			{
				trayRect = taskbarRect;
				trayRect.Left = taskbarRect.Right - Scale(160, dpiScale);
			}

			taskbarClient = new NativeMethods.POINT
			{
				X = taskbarRect.Left,
				Y = taskbarRect.Top
			};
			NativeMethods.ScreenToClient(taskbar, ref taskbarClient);

			centered = centeredNow;
			centerClusterLeft = centered
				? ResolveCenterClusterScreenLeft(
					taskbar,
					taskbarRect,
					dpiScale,
					preferGeometric: Environment.TickCount64 < _preferGeometricCenterUntilMs)
				: int.MinValue;

			_cachedTaskbarRect = taskbarRect;
			_cachedTrayRect = trayRect;
			_cachedDpiScale = dpiScale;
			_cachedTaskbarClient = taskbarClient;
			_cachedCentered = centered;
			_cachedCenterClusterLeft = centerClusterLeft;
			_geometryCacheTick = now;
			_geometryCached = true;
		}

		int gap = (int)Math.Round(6.0 * dpiScale);
		// Small air gap so seek buttons sit next to Start without covering it.
		int startClearance = (int)Math.Round(8.0 * dpiScale);
		int width = taskbarRect.Width;
		int height = taskbarRect.Height;
		bool vertical = width < height;

		int mediaWantPx = _desiredMediaWidthDip > 0.5
			? (int)Math.Round(_desiredMediaWidthDip * dpiScale)
			: 0;
		int discordWantPx = _desiredDiscordWidthDip > 0.5
			? (int)Math.Round(_desiredDiscordWidthDip * dpiScale)
			: 0;
		if (vertical)
		{
			mediaWantPx = mediaWantPx > 0 ? width : 0;
			discordWantPx = 0;
			centered = false;
		}

		// When TaskbarAl is centered, always split — never keep the tray-combined band
		// (that overlaps icons while Start animates from left → center).
		bool split = centered && !vertical && mediaWantPx > 0 && discordWantPx > 0;

		int mediaClientLeft = 0;
		int mediaRegionWidth = 0;
		int discordClientLeft = 0;
		int discordRegionWidth = 0;

		if (split)
		{
			// Media: right edge left of Start / center cluster with Start clearance.
			int mediaRightLimit = centerClusterLeft - startClearance;
			int mediaMax = Math.Max(Scale(80, dpiScale), mediaRightLimit - taskbarRect.Left - gap);
			mediaRegionWidth = Math.Clamp(mediaWantPx, Scale(80, dpiScale), mediaMax);
			int mediaScreenLeft = mediaRightLimit - mediaRegionWidth;
			if (mediaScreenLeft < taskbarRect.Left + gap)
			{
				mediaScreenLeft = taskbarRect.Left + gap;
				mediaRegionWidth = Math.Max(0, mediaRightLimit - mediaScreenLeft);
			}

			// Discord: classic spot left of tray.
			int discordMax = Math.Max(Scale(40, dpiScale), trayRect.Left - Math.Max(mediaScreenLeft + mediaRegionWidth, taskbarRect.Left) - gap * 3);
			discordRegionWidth = Math.Clamp(discordWantPx, Scale(40, dpiScale), Math.Max(Scale(40, dpiScale), trayRect.Left - taskbarRect.Left - gap * 2));
			int discordScreenLeft = trayRect.Left - gap - discordRegionWidth;
			if (discordScreenLeft < taskbarRect.Left + gap)
			{
				discordScreenLeft = taskbarRect.Left + gap;
			}
			// Keep clear of the center cluster / media.
			int minDiscordLeft = Math.Max(centerClusterLeft + gap, mediaScreenLeft + mediaRegionWidth + gap);
			if (discordScreenLeft < minDiscordLeft)
			{
				discordScreenLeft = minDiscordLeft;
				discordRegionWidth = Math.Max(0, trayRect.Left - gap - discordScreenLeft);
			}

			mediaClientLeft = taskbarClient.X + (mediaScreenLeft - taskbarRect.Left);
			discordClientLeft = taskbarClient.X + (discordScreenLeft - taskbarRect.Left);
			if (discordRegionWidth < Scale(36, dpiScale))
			{
				// Not enough room — fall back to combined tray placement.
				split = false;
			}
		}

		if (!split)
		{
			int combinedWant = mediaWantPx + discordWantPx;
			if (combinedWant <= 0)
			{
				combinedWant = Scale(180, dpiScale);
			}
			int maxPx = Math.Max(Scale(40, dpiScale), trayRect.Left - taskbarRect.Left - gap * 2);
			int minPx = discordWantPx > 0 && mediaWantPx <= 0
				? Scale(40, dpiScale)
				: Scale(120, dpiScale);
			mediaRegionWidth = Math.Clamp(combinedWant, minPx, maxPx);
			int regionScreenLeft = trayRect.Left - gap - mediaRegionWidth;
			if (regionScreenLeft < taskbarRect.Left + gap)
			{
				regionScreenLeft = taskbarRect.Left + gap;
			}
			mediaClientLeft = taskbarClient.X + (regionScreenLeft - taskbarRect.Left);
			discordClientLeft = 0;
			discordRegionWidth = 0;
			// In combined mode layout reports Discord docked at the right of the media widget.
		}

		int trayWidthPx = Math.Max(0, taskbarRect.Right - trayRect.Left);
		bool sizeChanged = width != _lastWidth || height != _lastHeight;
		bool regionChanged = mediaClientLeft != _lastRegionLeft
			|| mediaRegionWidth != _lastRegionWidth
			|| discordClientLeft != _lastDiscordLeft
			|| discordRegionWidth != _lastDiscordWidth
			|| split != _lastSplit;
		int revealMedia = (int)Math.Round(mediaRegionWidth * _revealFraction);
		int revealDiscord = (int)Math.Round(discordRegionWidth * _revealFraction);
		int revealWidth = revealMedia + revealDiscord;
		bool revealChanged = revealWidth != _lastRevealWidth;

		if (sizeChanged || _lastWidth == int.MinValue)
		{
			NativeMethods.SetWindowPos(
				_hwnd,
				NativeMethods.HWND_TOP,
				taskbarClient.X,
				taskbarClient.Y,
				width,
				height,
				NativeMethods.SWP_NOACTIVATE
				| NativeMethods.SWP_FRAMECHANGED
				| NativeMethods.SWP_SHOWWINDOW
				| NativeMethods.SWP_ASYNCWINDOWPOS);
		}

		if (!regionChanged && !sizeChanged && !revealChanged)
		{
			return;
		}

		_lastRegionLeft = mediaClientLeft;
		_lastRegionWidth = mediaRegionWidth;
		_lastDiscordLeft = discordClientLeft;
		_lastDiscordWidth = discordRegionWidth;
		_lastSplit = split;
		_lastRevealWidth = revealWidth;
		_lastWidth = width;
		_lastHeight = height;

		nint rgn = BuildRegion(mediaClientLeft, mediaRegionWidth, revealMedia, discordClientLeft, discordRegionWidth, revealDiscord, height);
		if (rgn != IntPtr.Zero && NativeMethods.SetWindowRgn(_hwnd, rgn, bRedraw: true) == 0)
		{
			NativeMethods.DeleteObject(rgn);
		}

		if (!regionChanged && !sizeChanged)
		{
			return;
		}

		double mediaLeftDip = mediaClientLeft / dpiScale;
		double mediaWidthDip = mediaRegionWidth / dpiScale;
		double discordLeftDip;
		double discordWidthDip;
		if (split)
		{
			discordLeftDip = discordClientLeft / dpiScale;
			discordWidthDip = discordRegionWidth / dpiScale;
		}
		else if (discordWantPx > 0 && mediaWantPx > 0)
		{
			// Combined: Discord occupies the right slice of the single widget band.
			discordWidthDip = _desiredDiscordWidthDip;
			discordLeftDip = mediaLeftDip + mediaWidthDip - discordWidthDip;
			mediaWidthDip = Math.Max(0.0, mediaWidthDip - discordWidthDip);
		}
		else if (discordWantPx > 0)
		{
			discordLeftDip = mediaLeftDip;
			discordWidthDip = mediaWidthDip;
			mediaLeftDip = 0.0;
			mediaWidthDip = 0.0;
		}
		else
		{
			discordLeftDip = 0.0;
			discordWidthDip = 0.0;
		}

		TaskbarLayout layout = new(
			dpiScale,
			width / dpiScale,
			height / dpiScale,
			mediaLeftDip,
			mediaWidthDip,
			trayWidthPx / dpiScale,
			split,
			discordLeftDip,
			discordWidthDip);

		if (Math.Abs(_window.Width - layout.WindowWidth) > 0.5)
		{
			_window.Width = layout.WindowWidth;
		}

		if (Math.Abs(_window.Height - layout.WindowHeight) > 0.5)
		{
			_window.Height = layout.WindowHeight;
		}

		LayoutChanged?.Invoke(this, layout);
	}

	private static nint BuildRegion(
		int mediaLeft,
		int mediaWidth,
		int mediaReveal,
		int discordLeft,
		int discordWidth,
		int discordReveal,
		int height)
	{
		nint mediaRgn = IntPtr.Zero;
		nint discordRgn = IntPtr.Zero;
		if (mediaWidth > 0 && mediaReveal > 0)
		{
			int right = mediaLeft + mediaWidth;
			mediaRgn = NativeMethods.CreateRectRgn(right - mediaReveal, 0, right, height);
		}
		if (discordWidth > 0 && discordReveal > 0)
		{
			int right = discordLeft + discordWidth;
			discordRgn = NativeMethods.CreateRectRgn(right - discordReveal, 0, right, height);
		}

		if (mediaRgn == IntPtr.Zero && discordRgn == IntPtr.Zero)
		{
			return NativeMethods.CreateRectRgn(0, 0, 0, 0);
		}
		if (mediaRgn == IntPtr.Zero)
		{
			return discordRgn;
		}
		if (discordRgn == IntPtr.Zero)
		{
			return mediaRgn;
		}

		nint combined = NativeMethods.CreateRectRgn(0, 0, 0, 0);
		NativeMethods.CombineRgn(combined, mediaRgn, discordRgn, NativeMethods.RGN_OR);
		NativeMethods.DeleteObject(mediaRgn);
		NativeMethods.DeleteObject(discordRgn);
		return combined;
	}

	private static bool IsTaskbarAlignmentCentered()
	{
		try
		{
			using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
				@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
			object? value = key?.GetValue("TaskbarAl");
			if (value is int i)
			{
				return i == 1;
			}
			// Win11 default is centered when the value is absent.
			return Environment.OSVersion.Version.Build >= 22000;
		}
		catch
		{
			return Environment.OSVersion.Version.Build >= 22000;
		}
	}

	/// <summary>
	/// Left screen edge of the centered Start button (media sits just to the left of this).
	/// Follow the live Start HWND so we stay close when settled and never cover it while it moves.
	/// </summary>
	private static int ResolveCenterClusterScreenLeft(
		nint taskbar,
		NativeMethods.RECT taskbarRect,
		double dpiScale,
		bool preferGeometric)
	{
		if (TryFindStartButtonLeft(taskbar, out int startLeft))
		{
			return startLeft;
		}

		// Fallback only when Start HWND is missing (rare).
		int halfCluster = Scale(preferGeometric ? 170 : 150, dpiScale);
		int mid = taskbarRect.Left + taskbarRect.Width / 2;
		return mid - halfCluster;
	}

	private static bool TryFindStartButtonLeft(nint taskbar, out int screenLeft)
	{
		screenLeft = 0;
		nint start = NativeMethods.FindWindowEx(taskbar, IntPtr.Zero, "Start", null);
		if (start != IntPtr.Zero
			&& NativeMethods.GetWindowRect(start, out NativeMethods.RECT startRect)
			&& startRect.Width > 0
			&& startRect.Height > 0)
		{
			screenLeft = startRect.Left;
			return true;
		}

		int bestLeft = int.MaxValue;
		bool found = false;
		NativeMethods.EnumChildWindows(taskbar, (hWnd, _) =>
		{
			var sb = new StringBuilder(64);
			if (NativeMethods.GetClassName(hWnd, sb, sb.Capacity) <= 0)
			{
				return true;
			}
			string name = sb.ToString();
			if (!name.Equals("Start", StringComparison.OrdinalIgnoreCase)
			    && !name.Contains("Start", StringComparison.OrdinalIgnoreCase)
			    && !name.Equals("MSTaskListWClass", StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
			if (!NativeMethods.GetWindowRect(hWnd, out NativeMethods.RECT r) || r.Width < 8 || r.Height < 8)
			{
				return true;
			}
			if (r.Left < bestLeft)
			{
				bestLeft = r.Left;
				found = true;
			}
			return true;
		}, IntPtr.Zero);

		if (!found)
		{
			return false;
		}
		screenLeft = bestLeft;
		return true;
	}

	private static int Scale(int value, double scale) => (int)Math.Round(value * scale);

	private static nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
	{
		if (msg == NativeMethods.WM_GETOBJECT)
		{
			handled = true;
			return IntPtr.Zero;
		}

		return IntPtr.Zero;
	}
}
