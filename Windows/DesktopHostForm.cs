using System.Drawing;
using LiveCenterWallpaper.Native;
using Forms = System.Windows.Forms;

namespace LiveCenterWallpaper.Windows;

/// <summary>
/// Lightweight black host window created natively with WS_EX_LAYERED so DWM on
/// Windows 11 24H2/25H2 (where Progman has WS_EX_NOREDIRECTIONBITMAP) composites
/// the child WPF wallpaper window visibly between SHELLDLL_DefView and WorkerW.
/// </summary>
public sealed class DesktopHostForm : Forms.Form
{
    public DesktopHostForm()
    {
        FormBorderStyle = Forms.FormBorderStyle.None;
        ShowInTaskbar = false;
        BackColor = Color.Black;
        StartPosition = Forms.FormStartPosition.Manual;
        Bounds = new Rectangle(0, 0, 100, 100);
        TopMost = false;
        Enabled = false;
    }

    protected override bool ShowWithoutActivation => true;

    protected override Forms.CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Win32.SetLayeredWindowAttributes(Handle, 0, 255, Win32.LWA_ALPHA);
    }
}
