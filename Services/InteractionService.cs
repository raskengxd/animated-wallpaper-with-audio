using System.Runtime.InteropServices;
using System.Windows.Threading;
using LiveCenterWallpaper.Native;

namespace LiveCenterWallpaper.Services;

public sealed record MonitorHitTarget(int MonitorIndex, IntPtr WallpaperHwnd, IntPtr HostHwnd, Win32.RECT MediaRect);

public sealed class InteractionService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Win32.LowLevelMouseProc _hookProc;
    private readonly DispatcherTimer _hoverTimer;
    private readonly Func<IReadOnlyList<MonitorHitTarget>> _getTargets;

    private IntPtr _hookHandle = IntPtr.Zero;
    private bool _disposed;

    public int? HoveredMonitorIndex { get; private set; }

    public event Action<int?>? HoverStateChanged;
    public event Action<int>? MediaLeftClicked;

    public InteractionService(
        Dispatcher dispatcher,
        Func<IReadOnlyList<MonitorHitTarget>> getTargets)
    {
        _dispatcher = dispatcher;
        _getTargets = getTargets;
        _hookProc = MouseHookCallback;

        _hoverTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _hoverTimer.Tick += OnHoverTick;
    }

    public void Start()
    {
        if (_hookHandle == IntPtr.Zero)
        {
            using var curProcess = System.Diagnostics.Process.GetCurrentProcess();
            using var curModule = curProcess.MainModule;
            IntPtr modHandle = curModule != null ? Win32.GetModuleHandle(curModule.ModuleName) : IntPtr.Zero;
            _hookHandle = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, _hookProc, modHandle, 0);
        }

        if (!_hoverTimer.IsEnabled)
        {
            _hoverTimer.Start();
        }
    }

    public void Stop()
    {
        _hoverTimer.Stop();

        if (_hookHandle != IntPtr.Zero)
        {
            Win32.UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }

    private void OnHoverTick(object? sender, EventArgs e)
    {
        if (!Win32.GetCursorPos(out var pt))
        {
            return;
        }

        int? hoveredMonitor = FindTargetUnderCursor(pt);
        if (hoveredMonitor != HoveredMonitorIndex)
        {
            HoveredMonitorIndex = hoveredMonitor;
            HoverStateChanged?.Invoke(hoveredMonitor);
        }
    }

    /// <summary>
    /// Non-blocking WH_MOUSE_LL callback: never performs heavy work and never suppresses clicks.
    /// </summary>
    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == (IntPtr)Win32.WM_LBUTTONDOWN)
        {
            var hookStruct = Marshal.PtrToStructure<Win32.MSLLHOOKSTRUCT>(lParam);
            Win32.POINT pt = hookStruct.pt;

            // Dispatch check asynchronously so the OS mouse hook returns immediately.
            _dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => HandleLeftClick(pt)));
        }

        return Win32.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private void HandleLeftClick(Win32.POINT pt)
    {
        int? clickedMonitor = FindTargetUnderCursor(pt);
        if (clickedMonitor.HasValue)
        {
            MediaLeftClicked?.Invoke(clickedMonitor.Value);
        }
    }

    private int? FindTargetUnderCursor(Win32.POINT pt)
    {
        var targets = _getTargets();
        for (int i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            if (t.MediaRect.Width > 0 &&
                t.MediaRect.Height > 0 &&
                t.MediaRect.Contains(pt) &&
                IsDesktopUnderCursor(pt, targets))
            {
                return t.MonitorIndex;
            }
        }

        return null;
    }

    public bool IsDesktopUnderCursor(Win32.POINT pt, IReadOnlyList<MonitorHitTarget> targets)
    {
        IntPtr hwnd = Win32.WindowFromPoint(pt);
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        for (int i = 0; i < targets.Count; i++)
        {
            if (hwnd == targets[i].WallpaperHwnd || hwnd == targets[i].HostHwnd)
            {
                return true;
            }
        }

        string className = Win32.GetClassNameString(hwnd);
        if (className is "Progman" or "WorkerW" or "SHELLDLL_DefView" or "SysListView32")
        {
            IntPtr root = Win32.GetAncestor(hwnd, Win32.GA_ROOT);
            for (int i = 0; i < targets.Count; i++)
            {
                if (root == targets[i].WallpaperHwnd || root == targets[i].HostHwnd)
                {
                    return true;
                }
            }

            string rootClass = Win32.GetClassNameString(root);
            return rootClass is "Progman" or "WorkerW";
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
