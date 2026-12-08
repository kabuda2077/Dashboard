using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace Dashboard.Shell;

internal sealed class StartupSplashOverlay : Control
{
    private const int IconSizeBase = 48;
    private const int BarGapBase = 16;
    private const int BarWidthBase = 88;
    private const int BarHeightBase = 3;
    private const double CycleDurationMs = 1250.0;

    private static readonly Color LightSurface = Color.FromArgb(245, 245, 247);
    private static readonly Color DarkSurface = Color.FromArgb(24, 24, 27);
    private static readonly Color LightTrack = Color.FromArgb(20, 24, 24, 27);
    private static readonly Color DarkTrack = Color.FromArgb(26, 255, 255, 255);
    private static readonly Color LightPill = Color.FromArgb(87, 24, 24, 27);
    private static readonly Color DarkPill = Color.FromArgb(107, 255, 255, 255);

    private readonly Bitmap? _logoBitmap;
    private readonly System.Windows.Forms.Timer _animationTimer;

    private bool _isDark;
    private long _animationStartTimestamp;

    public StartupSplashOverlay(bool isDark)
    {
        _isDark = isDark;
        _logoBitmap = LoadLogoBitmap();
        _animationTimer = new System.Windows.Forms.Timer { Interval = 8 };
        _animationTimer.Tick += OnAnimationTick;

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

    public double CurrentPhase =>
        !SystemInformation.UIEffectsEnabled || _animationStartTimestamp == 0
            ? 0.5
            : (Stopwatch.GetElapsedTime(_animationStartTimestamp).TotalMilliseconds % CycleDurationMs) / CycleDurationMs;

    public void SetDarkTheme(bool isDark)
    {
        if (_isDark == isDark) return;
        _isDark = isDark;
        BackColor = isDark ? DarkSurface : LightSurface;
        Invalidate();
    }

    public void ShowOverlay()
    {
        _animationStartTimestamp = Stopwatch.GetTimestamp();
        if (!Visible)
        {
            Visible = true;
        }

        BringToFront();
        if (SystemInformation.UIEffectsEnabled)
        {
            _animationTimer.Start();
        }

        Invalidate();
    }

    public void HideOverlay()
    {
        _animationTimer.Stop();
        if (Visible)
        {
            Visible = false;
        }
    }

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        if (!Visible || IsDisposed)
        {
            _animationTimer.Stop();
            return;
        }

        var (_, barRect) = GetLayoutRects();
        barRect.Inflate(2, 2);
        Invalidate(barRect);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var bgBrush = new SolidBrush(_isDark ? DarkSurface : LightSurface))
        {
            g.FillRectangle(bgBrush, e.ClipRectangle);
        }

        var (iconRect, barRect) = GetLayoutRects();

        if (_logoBitmap is not null && e.ClipRectangle.IntersectsWith(iconRect))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.DrawImage(_logoBitmap, iconRect);
        }

        if (e.ClipRectangle.IntersectsWith(barRect))
        {
            PaintProgressBar(g, barRect);
        }
    }

    private void PaintProgressBar(Graphics g, Rectangle barRect)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        using var trackPath = CreateCapsulePath(barRect);
        using var trackBrush = new SolidBrush(_isDark ? DarkTrack : LightTrack);
        g.FillPath(trackBrush, trackPath);

        var state = g.Save();
        g.SetClip(trackPath, CombineMode.Intersect);
        try
        {
            RectangleF pillRect;
            if (!SystemInformation.UIEffectsEnabled)
            {
                var staticWidth = barRect.Width * 0.42f;
                pillRect = new RectangleF(
                    barRect.X + (barRect.Width - staticWidth) / 2f,
                    barRect.Y,
                    staticWidth,
                    barRect.Height);
            }
            else
            {
                var phase = CurrentPhase;
                var eased = phase < 0.5
                    ? 2.0 * phase * phase
                    : 1.0 - Math.Pow(-2.0 * phase + 2.0, 2.0) / 2.0;

                var widthRatio = 0.28 + 0.18 * Math.Sin(phase * Math.PI);
                var pillWidth = (float)(barRect.Width * widthRatio);
                var travel = barRect.Width + pillWidth;
                var pillX = barRect.X - pillWidth + (float)(travel * eased);
                pillRect = new RectangleF(pillX, barRect.Y, pillWidth, barRect.Height);
            }

            using var pillPath = CreateCapsulePath(pillRect);
            using var pillBrush = new SolidBrush(_isDark ? DarkPill : LightPill);
            g.FillPath(pillBrush, pillPath);
        }
        finally
        {
            g.Restore(state);
        }
    }

    private (Rectangle IconRect, Rectangle BarRect) GetLayoutRects()
    {
        var scale = WindowLayoutHelper.GetScaleFactor(DeviceDpi);
        var iconSize = (int)Math.Round(IconSizeBase * scale, MidpointRounding.AwayFromZero);
        var gap = (int)Math.Round(BarGapBase * scale, MidpointRounding.AwayFromZero);
        var barWidth = (int)Math.Round(BarWidthBase * scale, MidpointRounding.AwayFromZero);
        var barHeight = Math.Max(2, (int)Math.Round(BarHeightBase * scale, MidpointRounding.AwayFromZero));
        var totalHeight = iconSize + gap + barHeight;

        var top = (int)Math.Round((ClientSize.Height - totalHeight) / 2.0, MidpointRounding.AwayFromZero);
        var iconRect = new Rectangle(
            (int)Math.Round((ClientSize.Width - iconSize) / 2.0, MidpointRounding.AwayFromZero),
            top,
            iconSize,
            iconSize);
        var barRect = new Rectangle(
            (int)Math.Round((ClientSize.Width - barWidth) / 2.0, MidpointRounding.AwayFromZero),
            top + iconSize + gap,
            barWidth,
            barHeight);

        return (iconRect, barRect);
    }

    private static GraphicsPath CreateCapsulePath(RectangleF rect)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(rect.Width, rect.Height);
        if (diameter <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }

        path.AddArc(rect.X, rect.Y, diameter, diameter, 90, 180);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 180);
        path.CloseFigure();
        return path;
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
            _animationTimer.Stop();
            _animationTimer.Dispose();
            _logoBitmap?.Dispose();
        }

        base.Dispose(disposing);
    }
}
