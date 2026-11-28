using System.Runtime.InteropServices;

namespace Dashboard;

internal static class DesktopUiHelper
{
    internal const int DwmwaNcRenderingPolicy = 2;
    internal const int DwmwaWindowCornerPreference = 33;
    internal const int DwmncrpEnabled = 2;
    internal const int DwmwcpDoNotRound = 1;
    internal const int DwmwcpRound = 2;

    internal static Icon LoadAppIcon()
    {
        var iconPath = Path.Combine(AppSettings.AppDirectory, "resources", "app.ico");
        return File.Exists(iconPath)
            ? new Icon(iconPath)
            : Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? (Icon)SystemIcons.Application.Clone();
    }

    internal static void RunOnUiThread(Control control, Action action, bool requireHandle = false)
    {
        if (control.IsDisposed) return;
        try
        {
            if (requireHandle && !control.IsHandleCreated) return;
            if (control.InvokeRequired)
            {
                control.BeginInvoke(action);
                return;
            }
            action();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    internal static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref DwmMargins margins);

    [StructLayout(LayoutKind.Sequential)]
    internal struct DwmMargins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;

        public DwmMargins(int width)
        {
            Left = width;
            Right = width;
            Top = width;
            Bottom = width;
        }

        public static DwmMargins Empty => new();
    }
}
