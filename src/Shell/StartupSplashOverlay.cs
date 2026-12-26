using System.Drawing.Drawing2D;

namespace Dashboard.Shell;

internal sealed class StartupSplashOverlay : Control
{
    private const int IconSizeBase = 48;

    private static readonly Color LightSurface = Color.FromArgb(245, 245, 247);
    private static readonly Color DarkSurface = Color.FromArgb(24, 24, 27);

    private readonly Bitmap? _logoBitmap;
    private bool _isDark;

    public StartupSplashOverlay(bool isDark)
    {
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

        var iconRect = GetIconRect();
        if (_logoBitmap is not null && e.ClipRectangle.IntersectsWith(iconRect))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.DrawImage(_logoBitmap, iconRect);
        }
    }

    private Rectangle GetIconRect()
    {
        var scale = WindowLayoutHelper.GetScaleFactor(DeviceDpi);
        var iconSize = (int)Math.Round(IconSizeBase * scale, MidpointRounding.AwayFromZero);

        return new Rectangle(
            (int)Math.Round((ClientSize.Width - iconSize) / 2.0, MidpointRounding.AwayFromZero),
            (int)Math.Round((ClientSize.Height - iconSize) / 2.0, MidpointRounding.AwayFromZero),
            iconSize,
            iconSize);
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
                var preferred = (Width: -1, Offset: -1, Size: -1);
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
                        && bytes[offset + 2] == 0x4E && bytes[offset + 3] == 0x47)
                    {
                        if (width == 128)
                        {
                            preferred = (width, offset, size);
                        }

                        if (width > best.Width)
                        {
                            best = (width, offset, size);
                        }
                    }
                }

                var chosen = preferred.Offset >= 0 ? preferred : best;
                if (chosen.Offset >= 0)
                {
                    using var ms = new MemoryStream(bytes, chosen.Offset, chosen.Size, writable: false);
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
