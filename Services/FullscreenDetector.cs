using LiveCenterWallpaper.Native;

namespace LiveCenterWallpaper.Services;

public static class FullscreenDetector
{
    public static bool IsFullscreenAppActive(Win32.RECT targetMonitorBounds, IntPtr wallpaperHwnd)
    {
        // First check Windows shell notification state (catches exclusive D3D fullscreen games).
        if (Win32.SHQueryUserNotificationState(out var state) == 0)
        {
            if (state == Win32.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN ||
                state == Win32.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE)
            {
                return true;
            }
        }

        IntPtr foreground = Win32.GetForegroundWindow();
        if (foreground == IntPtr.Zero || foreground == wallpaperHwnd)
        {
            return false;
        }

        if (!Win32.IsWindowVisible(foreground) || Win32.IsIconic(foreground))
        {
            return false;
        }

        string className = Win32.GetClassNameString(foreground);
        if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "DV2ControlHost")
        {
            return false;
        }

        if (!Win32.GetWindowRect(foreground, out var rect))
        {
            return false;
        }

        // Check if foreground window covers the entire target monitor (within 2px tolerance for borderless fullscreen).
        const int tolerance = 2;
        bool coversMonitor =
            rect.Left <= targetMonitorBounds.Left + tolerance &&
            rect.Top <= targetMonitorBounds.Top + tolerance &&
            rect.Right >= targetMonitorBounds.Right - tolerance &&
            rect.Bottom >= targetMonitorBounds.Bottom - tolerance;

        return coversMonitor;
    }
}
