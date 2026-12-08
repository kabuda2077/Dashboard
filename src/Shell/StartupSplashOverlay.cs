using System.Drawing.Drawing2D;

namespace Dashboard.Shell;

internal sealed class StartupSplashOverlay : Control
{
    private const int IconSizeBase = 48;

    private static readonly Color LightSurface = Color.FromArgb(245, 245, 247);
    private static readonly Color DarkSurface = Color.FromArgb(24, 24, 27);

    private readonly Action _onDragWindow;
    private readonly Bitmap? _logoBitmap;
    private bool _isDark;

    public StartupSplashOverlay(Action onDragWindow, bool isDark)
    {
        _onDragWindow = onDragWindow;
        _isDark = isDark;
        _logoBitmap = LoadLogoBitmap();

        Dock = DockStyle.Fill;
        TabStop = false;
        BackColor = isDark ? DarkSurface : LightSurface;

        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.UserPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw,
            true);
    }

    public void SetDarkTheme(bool isDark)
    {
        if (_isDark == isDark) return;
        _isDark = isDark;
        BackColor = isDark ? DarkSurface : LightSurface;
        Invalidate();
    }

    public void ShowOverlay()
    {
        if (!Visible)
        {
            Visible = true;
        }

        BringToFront();
        Invalidate();
    }

    public void HideOverlay()
    {
        if (Visible)
        {
            Visible = false;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var bgBrush = new SolidBrush(_isDark ? DarkSurface : LightSurface))
        {
            g.FillRectangle(bgBrush, e.ClipRectangle);
        }

        if (_logoBitmap is null) return;

        var size = WindowLayoutHelper.ScalePixels(IconSizeBase, DeviceDpi);
        var rect = new Rectangle(
            (ClientSize.Width - size) / 2,
            (ClientSize.Height - size) / 2,
            size,
            size);

        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(_logoBitmap, rect);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            _onDragWindow();
        }
    }

    private static Bitmap? LoadLogoBitmap()
    {
        var path = Path.Combine(AppSettings.ResourcesDirectory, "app.ico");
        if (!File.Exists(path)) return null;

        try
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 6)
            {
                var count = BitConverter.ToUInt16(bytes, 4);
                var best = (Width: -1, Offset: -1, Size: -1);
                for (var i = 0; i < count; i++)
                {
                    var entry = 6 + (i * 16);
                    if (entry + 16 > bytes.Length) break;

                    var width = bytes[entry] == 0 ? 256 : bytes[entry];
                    var size = BitConverter.ToInt32(bytes, entry + 8);
                    var offset = BitConverter.ToInt32(bytes, entry + 12);
                    if (size <= 8 || offset < 0 || offset + size > bytes.Length) continue;

                    if (bytes[offset] == 0x89 && bytes[offset + 1] == 0x50
                        && bytes[offset + 2] == 0x4E && bytes[offset + 3] == 0x47
                        && width > best.Width)
                    {
                        best = (width, offset, size);
                    }
                }

                if (best.Offset >= 0)
                {
                    using var ms = new MemoryStream(bytes, best.Offset, best.Size, writable: false);
                    using var img = Image.FromStream(ms);
                    return new Bitmap(img);
                }
            }

            using var icon = new Icon(path, 64, 64);
            return icon.ToBitmap();
        }
        catch
        {
            return null;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _logoBitmap?.Dispose();
        }

        base.Dispose(disposing);
    }
}
