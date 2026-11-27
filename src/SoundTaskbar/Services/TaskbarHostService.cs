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

    private double _desiredWidgetWidthDip = 310.0;
    private double _revealFraction = 1.0;

    private nint _taskbar;
    private nint _tray;

    // Coalesce many DesiredWidgetWidthDip/RevealFraction writes into one Position per frame.
    private bool _regionDirty;
    private bool _renderHooked;

    // Skip Win32 geometry queries while animating width/reveal.
    private bool _geometryCached;
    private long _geometryCacheTick;
    private double _cachedDpiScale = 1.0;
    private NativeMethods.RECT _cachedTaskbarRect;
    private NativeMethods.RECT _cachedTrayRect;
    private NativeMethods.POINT _cachedTaskbarClient;
    private const int GeometryCacheMs = 120;

    public double DesiredWidgetWidthDip
    {
        get => _desiredWidgetWidthDip;
        set
        {
            var next = Math.Clamp(value, 220.0, 1100.0);
            if (Math.Abs(_desiredWidgetWidthDip - next) < 0.25)
            {
                return;
            }

            _desiredWidgetWidthDip = next;
            ScheduleRegionUpdate();
        }
    }

    public double RevealFraction
    {
        get => _revealFraction;
        set
        {
            var next = Math.Clamp(value, 0.0, 1.0);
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
            Interval = TimeSpan.FromMilliseconds(800)
        };
        _timer.Tick += (_, _) => AttachAndPosition(forceGeometry: true);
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

        AttachAndPosition(forceGeometry: true);
        NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);
        _timer.Start();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelScheduledRegionUpdate();
        _timer.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _geometryCached = false;

        if (_hwnd != IntPtr.Zero && NativeMethods.IsWindow(_hwnd))
        {
            NativeMethods.SetWindowRgn(_hwnd, IntPtr.Zero, bRedraw: true);
            NativeMethods.SetParent(_hwnd, IntPtr.Zero);
            var style = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_STYLE);
            style = (style & ~NativeMethods.WS_CHILD) | NativeMethods.WS_POPUP;
            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_STYLE, style);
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

        var taskbar = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero || !NativeMethods.IsWindow(taskbar))
        {
            return;
        }

        var style = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_STYLE);
        var wantStyle = (style & 0x7FFFFFFF & ~0x00C00000 & ~0x00040000 & ~0x00080000)
                        | NativeMethods.WS_CHILD
                        | NativeMethods.WS_VISIBLE;
        if (wantStyle != style)
        {
            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_STYLE, wantStyle);
        }

        var ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        var wantEx = ex | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW;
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
        var now = Environment.TickCount64;
        var cacheFresh = _geometryCached
                         && !forceGeometry
                         && now - _geometryCacheTick < GeometryCacheMs;

        NativeMethods.RECT taskbarRect;
        NativeMethods.RECT trayRect;
        double dpiScale;
        NativeMethods.POINT taskbarClient;

        if (cacheFresh)
        {
            taskbarRect = _cachedTaskbarRect;
            trayRect = _cachedTrayRect;
            dpiScale = _cachedDpiScale;
            taskbarClient = _cachedTaskbarClient;
        }
        else
        {
            if (!NativeMethods.GetWindowRect(taskbar, out taskbarRect))
            {
                return;
            }

            var dpi = NativeMethods.GetDpiForWindow(taskbar);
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

            _cachedTaskbarRect = taskbarRect;
            _cachedTrayRect = trayRect;
            _cachedDpiScale = dpiScale;
            _cachedTaskbarClient = taskbarClient;
            _geometryCacheTick = now;
            _geometryCached = true;
        }

        var gap = (int)Math.Round(6.0 * dpiScale);
        var wantPx = (int)Math.Round(_desiredWidgetWidthDip * dpiScale);
        var width = taskbarRect.Width;
        var height = taskbarRect.Height;
        if (width < height)
        {
            wantPx = width;
        }

        var maxPx = Math.Max(Scale(180, dpiScale), trayRect.Left - taskbarRect.Left - gap * 2);
        var regionWidth = Math.Clamp(wantPx, Scale(180, dpiScale), maxPx);
        var regionScreenLeft = trayRect.Left - gap - regionWidth;
        if (regionScreenLeft < taskbarRect.Left + gap)
        {
            regionScreenLeft = taskbarRect.Left + gap;
        }

        var regionClient = new NativeMethods.POINT
        {
            X = regionScreenLeft,
            Y = taskbarRect.Top
        };
        // Screen→client for region left only needs X; reuse cached taskbar Y base when possible.
        if (cacheFresh)
        {
            // taskbar client origin is cached; convert screen X relative to taskbar screen left.
            regionClient.X = taskbarClient.X + (regionScreenLeft - taskbarRect.Left);
            regionClient.Y = taskbarClient.Y;
        }
        else
        {
            NativeMethods.ScreenToClient(taskbar, ref regionClient);
        }

        var trayWidthPx = Math.Max(0, taskbarRect.Right - trayRect.Left);
        var sizeChanged = width != _lastWidth || height != _lastHeight;
        var regionChanged = regionClient.X != _lastRegionLeft || regionWidth != _lastRegionWidth;
        var revealWidth = (int)Math.Round(regionWidth * _revealFraction);
        var revealChanged = revealWidth != _lastRevealWidth;

        if (sizeChanged || _lastWidth == int.MinValue)
        {
            // Same flags as before: NOACTIVATE | FRAMECHANGED | SHOWWINDOW | ASYNCWINDOWPOS.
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

        _lastRegionLeft = regionClient.X;
        _lastRegionWidth = regionWidth;
        _lastRevealWidth = revealWidth;
        _lastWidth = width;
        _lastHeight = height;

        var regionRight = regionClient.X + regionWidth;
        var rgn = revealWidth <= 0
            ? NativeMethods.CreateRectRgn(0, 0, 0, 0)
            : NativeMethods.CreateRectRgn(regionRight - revealWidth, 0, regionRight, height);

        if (rgn != IntPtr.Zero && NativeMethods.SetWindowRgn(_hwnd, rgn, bRedraw: true) == 0)
        {
            NativeMethods.DeleteObject(rgn);
        }

        if (!regionChanged && !sizeChanged)
        {
            return;
        }

        var layout = new TaskbarLayout(
            dpiScale,
            width / dpiScale,
            height / dpiScale,
            regionClient.X / dpiScale,
            regionWidth / dpiScale,
            trayWidthPx / dpiScale);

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
