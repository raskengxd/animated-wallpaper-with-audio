using LiveCenterWallpaper.Native;

namespace LiveCenterWallpaper.Services;

public sealed class DesktopWallpaperService
{
    public IntPtr HostParentHwnd { get; private set; } = IntPtr.Zero;
    public IntPtr ShellViewHwnd { get; private set; } = IntPtr.Zero;
    public IntPtr SystemWorkerWHwnd { get; private set; } = IntPtr.Zero;
    public bool IsRaisedDesktopMode { get; private set; }

    /// <summary>
    /// Detects the desktop window hierarchy for both Windows 11 24H2/25H2 (Raised Desktop)
    /// and classic Windows 10 / 11 pre-24H2 WorkerW topologies.
    /// </summary>
    public (IntPtr parentHwnd, IntPtr shellViewHwnd, bool isRaisedDesktop) ResolveDesktopTargets()
    {
        IntPtr progman = Win32.FindWindow("Progman", null);
        if (progman == IntPtr.Zero)
        {
            return (IntPtr.Zero, IntPtr.Zero, false);
        }

        // Request Progman to split/raise the desktop layers.
        Win32.SendMessageTimeout(
            progman,
            Win32.WM_SPAWN_WORKER,
            new IntPtr(0xD),
            new IntPtr(0x1),
            Win32.SMTO_NORMAL,
            1000,
            out _);

        Win32.SendMessageTimeout(
            progman,
            Win32.WM_SPAWN_WORKER,
            IntPtr.Zero,
            IntPtr.Zero,
            Win32.SMTO_NORMAL,
            1000,
            out _);

        // Strategy 1: Windows 11 24H2+ / 25H2 (Build 26100+):
        // Both SHELLDLL_DefView and WorkerW are direct children of Progman.
        // We MUST parent our window to Progman and insert it right BELOW SHELLDLL_DefView
        // (and above the system WorkerW wallpaper).
        IntPtr progmanShellView = Win32.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        IntPtr progmanWorkerW = Win32.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
        if (progmanShellView != IntPtr.Zero && progmanWorkerW != IntPtr.Zero)
        {
            return (progman, progmanShellView, true);
        }

        // Strategy 2: Classic Windows 10 / 11 pre-24H2 topology:
        // A top-level WorkerW holds SHELLDLL_DefView, and a sibling WorkerW sits behind it.
        IntPtr siblingWorkerW = IntPtr.Zero;
        IntPtr foundShellView = IntPtr.Zero;

        Win32.EnumWindows((topHandle, _) =>
        {
            IntPtr shellView = Win32.FindWindowEx(topHandle, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (shellView != IntPtr.Zero)
            {
                foundShellView = shellView;
                IntPtr worker = Win32.FindWindowEx(IntPtr.Zero, topHandle, "WorkerW", null);
                if (worker != IntPtr.Zero)
                {
                    siblingWorkerW = worker;
                }
            }
            return true;
        }, IntPtr.Zero);

        if (siblingWorkerW != IntPtr.Zero)
        {
            return (siblingWorkerW, foundShellView, false);
        }

        // Strategy 3: Fallback to Progman directly behind SHELLDLL_DefView if present.
        if (progmanShellView != IntPtr.Zero)
        {
            return (progman, progmanShellView, true);
        }

        return (progman, IntPtr.Zero, false);
    }

    public bool AttachWindow(IntPtr windowHwnd, Win32.RECT monitorBounds)
    {
        if (windowHwnd == IntPtr.Zero)
        {
            return false;
        }

        var (parentHwnd, shellViewHwnd, isRaised) = ResolveDesktopTargets();
        HostParentHwnd = parentHwnd;
        ShellViewHwnd = shellViewHwnd;
        IsRaisedDesktopMode = isRaised;
        SystemWorkerWHwnd = isRaised && parentHwnd != IntPtr.Zero
            ? Win32.FindWindowEx(parentHwnd, IntPtr.Zero, "WorkerW", null)
            : IntPtr.Zero;

        if (parentHwnd == IntPtr.Zero)
        {
            long fallbackExStyle = Win32.GetWindowLongPtr(windowHwnd, Win32.GWL_EXSTYLE);
            fallbackExStyle |= Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TRANSPARENT;
            Win32.SetWindowLongPtr(windowHwnd, Win32.GWL_EXSTYLE, fallbackExStyle);

            Win32.SetWindowPos(
                windowHwnd,
                Win32.HWND_BOTTOM,
                monitorBounds.Left,
                monitorBounds.Top,
                monitorBounds.Width,
                monitorBounds.Height,
                Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER | Win32.SWP_FRAMECHANGED | Win32.SWP_SHOWWINDOW);
            return false;
        }

        // Create a clean WS_EX_LAYERED host container (WPF Window forbids adding WS_EX_LAYERED
        // dynamically when AllowsTransparency=false, causing DWM to hide it inside Progman).
        long hostStyle = Win32.GetWindowLongPtr(windowHwnd, Win32.GWL_STYLE);
        hostStyle &= ~(Win32.WS_POPUP | 0x00080000L);
        hostStyle |= Win32.WS_CHILD;
        Win32.SetWindowLongPtr(windowHwnd, Win32.GWL_STYLE, hostStyle);

        long hostExStyle = Win32.GetWindowLongPtr(windowHwnd, Win32.GWL_EXSTYLE);
        hostExStyle &= ~Win32.WS_EX_TRANSPARENT;
        hostExStyle |= Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_LAYERED;
        Win32.SetWindowLongPtr(windowHwnd, Win32.GWL_EXSTYLE, hostExStyle);

        IntPtr prevParent = Win32.SetParent(windowHwnd, parentHwnd);
        Win32.SetLayeredWindowAttributes(windowHwnd, 0, 255, Win32.LWA_ALPHA);

        PositionWindowInParent(windowHwnd, parentHwnd, monitorBounds, frameChanged: true);
        return prevParent != IntPtr.Zero || parentHwnd != IntPtr.Zero;
    }

    public void PositionWindowInParent(IntPtr windowHwnd, IntPtr parentHwnd, Win32.RECT monitorBounds, bool frameChanged = false)
    {
        if (windowHwnd == IntPtr.Zero) return;

        int x = monitorBounds.Left;
        int y = monitorBounds.Top;

        if (parentHwnd != IntPtr.Zero)
        {
            var pt = new Win32.POINT { X = monitorBounds.Left, Y = monitorBounds.Top };
            if (Win32.ScreenToClient(parentHwnd, ref pt))
            {
                x = pt.X;
                y = pt.Y;
            }
        }

        IntPtr zOrder = IntPtr.Zero;
        uint flags = Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER | Win32.SWP_SHOWWINDOW;
        if (frameChanged)
        {
            flags |= Win32.SWP_FRAMECHANGED;
        }

        if (IsRaisedDesktopMode && ShellViewHwnd != IntPtr.Zero)
        {
            // Sandwich strictly BELOW SHELLDLL_DefView (icons) and ABOVE the system WorkerW wallpaper.
            zOrder = ShellViewHwnd;
        }
        else if (parentHwnd != IntPtr.Zero && Win32.GetClassNameString(parentHwnd) == "Progman")
        {
            zOrder = Win32.HWND_BOTTOM;
        }
        else
        {
            flags |= Win32.SWP_NOZORDER;
        }

        Win32.SetWindowPos(windowHwnd, zOrder, x, y, monitorBounds.Width, monitorBounds.Height, flags);

        // Keep the system WorkerW wallpaper strictly at the very bottom (HWND_BOTTOM)
        // so ALL monitor host windows stay visible above it on Windows 11 24H2+.
        if (IsRaisedDesktopMode && SystemWorkerWHwnd != IntPtr.Zero && SystemWorkerWHwnd != windowHwnd)
        {
            Win32.SetWindowPos(
                SystemWorkerWHwnd,
                Win32.HWND_BOTTOM,
                0, 0, 0, 0,
                Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
        }
    }

    public void DetachWindowOnly(IntPtr windowHwnd)
    {
        if (windowHwnd != IntPtr.Zero)
        {
            Win32.SetParent(windowHwnd, IntPtr.Zero);
        }
    }

    public void DetachAndRefreshDesktop(IntPtr windowHwnd)
    {
        if (windowHwnd != IntPtr.Zero)
        {
            Win32.SetParent(windowHwnd, IntPtr.Zero);
        }

        HostParentHwnd = IntPtr.Zero;
        ShellViewHwnd = IntPtr.Zero;
        SystemWorkerWHwnd = IntPtr.Zero;
        IsRaisedDesktopMode = false;

        // Ask Windows to repaint the standard desktop wallpaper cleanly.
        Win32.SystemParametersInfo(
            Win32.SPI_SETDESKWALLPAPER,
            0,
            null,
            Win32.SPIF_UPDATEINIFILE | Win32.SPIF_SENDCHANGE);
    }
}
