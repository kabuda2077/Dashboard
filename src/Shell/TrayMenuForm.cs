using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Dashboard.Shell;

internal enum TrayMenuIcon
{
    None,
    ShowWindow,
    Start,
    Restart,
    Stop,
    Exit
}

internal sealed record TrayMenuItem(
    string Text,
    Action? Action = null,
    bool Enabled = true,
    bool IsSeparator = false,
    TrayMenuIcon Icon = TrayMenuIcon.None,
    bool IsDanger = false)
{
    public static TrayMenuItem Separator() => new("", IsSeparator: true);
}

internal sealed partial class TrayMenuForm : Form
{
    private const int WsExLayered = 0x00080000;
    private const int WsExToolWindow = 0x00000080;
    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;
    private const uint UlwAlpha = 0x00000002;

    private readonly IReadOnlyList<TrayMenuItem> _items;
    private readonly TrayMenuMetrics _metrics;
    private readonly bool _darkTheme;
    private readonly Font _menuFont;
    private readonly float[] _shadowMask;
    private int _hoverIndex = -1;

    public TrayMenuForm(IReadOnlyList<TrayMenuItem> items, bool darkTheme)
    {
        _items = items;
        _darkTheme = darkTheme;
        _metrics = WindowLayoutHelper.CalculateTrayMenuMetrics(DeviceDpi);
        _menuFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular, GraphicsUnit.Point);

        AutoScaleMode = AutoScaleMode.None;
        BackColor = GetPalette(darkTheme).Background;
        Font = _menuFont;
        FormBorderStyle = FormBorderStyle.None;
        KeyPreview = true;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;

        var cardWidth = CalculateMenuWidth();
        var cardHeight = WindowLayoutHelper.CalculateTrayMenuHeight(_metrics, _items.Select(i => i.IsSeparator));
        CardSize = new Size(cardWidth, cardHeight);
        Size = new Size(cardWidth + _metrics.ShadowMargin * 2, cardHeight + _metrics.ShadowMargin * 2);
        _shadowMask = BuildShadowMask(Width, Height, CardSize, _metrics, _darkTheme, DeviceDpi);
    }

    internal Size CardSize { get; }

    internal Rectangle CardBounds => new(_metrics.ShadowMargin, _metrics.ShadowMargin, CardSize.Width, CardSize.Height);

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExLayered | WsExToolWindow;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateLayeredSurface();
    }

    public void ShowNear(Point point)
    {
        var workArea = Screen.FromPoint(point).WorkingArea;
        var cardLocation = WindowLayoutHelper.CalculateTrayMenuLocation(point, CardSize, workArea, _metrics.ScreenEdgeMargin);
        Location = new Point(cardLocation.X - _metrics.ShadowMargin, cardLocation.Y - _metrics.ShadowMargin);
        Show();
        UpdateLayeredSurface();
        Activate();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Close();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        if (e.KeyCode is Keys.Down or Keys.Up)
        {
            e.Handled = true;
            MoveHighlight(e.KeyCode == Keys.Down ? 1 : -1);
            return;
        }

        if (e.KeyCode is Keys.Enter or Keys.Space && _hoverIndex >= 0)
        {
            e.Handled = true;
            InvokeItem(_hoverIndex);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var next = HitTest(e.Location);
        if (next == _hoverIndex) return;
        _hoverIndex = next;
        UpdateLayeredSurface();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverIndex == -1) return;
        _hoverIndex = -1;
        UpdateLayeredSurface();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!CardBounds.Contains(e.Location))
        {
            Close();
            return;
        }

        if (e.Button != MouseButtons.Left) return;

        var index = HitTest(e.Location);
        if (index >= 0) InvokeItem(index);
    }

    internal Bitmap RenderPreviewBitmap(int hoverIndex = -1)
    {
        var previousHover = _hoverIndex;
        _hoverIndex = hoverIndex;
        try
        {
            return RenderLayeredSurface();
        }
        finally
        {
            _hoverIndex = previousHover;
        }
    }

    private unsafe void UpdateLayeredSurface()
    {
        if (!IsHandleCreated || IsDisposed || Width <= 0 || Height <= 0) return;

        using var surface = RenderLayeredSurface();
        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;

        var memDc = IntPtr.Zero;
        var hBitmap = IntPtr.Zero;
        var oldBitmap = IntPtr.Zero;
        try
        {
            memDc = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return;

            hBitmap = surface.GetHbitmap(Color.FromArgb(0));
            oldBitmap = SelectObject(memDc, hBitmap);

            var dstPoint = Location;
            var size = Size;
            var srcPoint = Point.Empty;
            var blend = new BlendFunction
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AcSrcAlpha
            };

            _ = UpdateLayeredWindow(Handle, screenDc, &dstPoint, &size, memDc, &srcPoint, 0, &blend, UlwAlpha);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero) _ = SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero) _ = DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero) _ = DeleteDC(memDc);
            _ = ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private unsafe Bitmap RenderLayeredSurface()
    {
        using var cardBmp = new Bitmap(CardSize.Width, CardSize.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(cardBmp))
        {
            ConfigureGraphics(g);
            RenderCard(g);
        }

        var surface = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
        var palette = GetPalette(_darkTheme);
        var hairlineR = (float)palette.Hairline.R;
        var hairlineG = (float)palette.Hairline.G;
        var hairlineB = (float)palette.Hairline.B;
        var hairlineAlpha = palette.Hairline.A / 255f;

        var margin = _metrics.ShadowMargin;
        var cardW = CardSize.Width;
        var cardH = CardSize.Height;
        var cx = margin + cardW * 0.5f;
        var cy = margin + cardH * 0.5f;
        var hx = cardW * 0.5f;
        var hy = cardH * 0.5f;
        var radius = (float)_metrics.CornerRadius;

        var cardRect = new Rectangle(0, 0, cardW, cardH);
        var surfaceRect = new Rectangle(0, 0, Width, Height);
        var cardData = cardBmp.LockBits(cardRect, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        var surfaceData = surface.LockBits(surfaceRect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);

        try
        {
            var cardPtr = (byte*)cardData.Scan0;
            var surfacePtr = (byte*)surfaceData.Scan0;
            var cardStride = cardData.Stride;
            var surfaceStride = surfaceData.Stride;

            for (var y = 0; y < Height; y++)
            {
                var py = y + 0.5f;
                var rowOffset = y * Width;
                var dstRow = surfacePtr + y * surfaceStride;
                var cardY = Math.Clamp(y - margin, 0, cardH - 1);
                var srcRow = cardPtr + cardY * cardStride;

                for (var x = 0; x < Width; x++)
                {
                    var dst = dstRow + x * 4;
                    var d = RoundedRectSdf(x + 0.5f - cx, py - cy, hx, hy, radius);
                    var shadow = _shadowMask[rowOffset + x];

                    if (d >= 0.5f)
                    {
                        dst[0] = 0;
                        dst[1] = 0;
                        dst[2] = 0;
                        dst[3] = ToByte(shadow * 255f);
                        continue;
                    }

                    var cardX = Math.Clamp(x - margin, 0, cardW - 1);
                    var src = srcRow + cardX * 4;
                    var cb = src[0];
                    var cg = src[1];
                    var cr = src[2];

                    if (d <= -1.5f)
                    {
                        dst[0] = cb;
                        dst[1] = cg;
                        dst[2] = cr;
                        dst[3] = 255;
                        continue;
                    }

                    var cardCov = Math.Clamp(0.5f - d, 0f, 1f);
                    var innerCov = Math.Clamp(-0.5f - d, 0f, 1f);
                    var ringCov = Math.Max(0f, cardCov - innerCov);

                    var outA = cardCov + shadow * (1f - cardCov);
                    var outR = cr * cardCov;
                    var outG = cg * cardCov;
                    var outB = cb * cardCov;

                    var aH = hairlineAlpha * ringCov;
                    var invH = 1f - aH;
                    var finalA = aH + outA * invH;
                    var finalR = hairlineR * aH + outR * invH;
                    var finalG = hairlineG * aH + outG * invH;
                    var finalB = hairlineB * aH + outB * invH;

                    dst[0] = ToByte(finalB);
                    dst[1] = ToByte(finalG);
                    dst[2] = ToByte(finalR);
                    dst[3] = ToByte(finalA * 255f);
                }
            }
        }
        finally
        {
            cardBmp.UnlockBits(cardData);
            surface.UnlockBits(surfaceData);
        }

        return surface;
    }

    private static float[] BuildShadowMask(
        int width,
        int height,
        Size cardSize,
        TrayMenuMetrics metrics,
        bool darkTheme,
        int deviceDpi)
    {
        var mask = new float[width * height];
        var scale = (float)WindowLayoutHelper.GetScaleFactor(deviceDpi);
        var cx = metrics.ShadowMargin + cardSize.Width * 0.5f;
        var cy = metrics.ShadowMargin + cardSize.Height * 0.5f;
        var hx = cardSize.Width * 0.5f;
        var hy = cardSize.Height * 0.5f;
        var radius = (float)metrics.CornerRadius;

        var ambientOffsetY = (darkTheme ? 4.0f : 3.0f) * scale;
        var ambientSigma = (darkTheme ? 6.0f : 5.5f) * scale;
        var ambientOpacity = darkTheme ? 0.34f : 0.085f;

        var contactOffsetY = (darkTheme ? 1.5f : 1.0f) * scale;
        var contactSigma = (darkTheme ? 2.0f : 1.6f) * scale;
        var contactOpacity = darkTheme ? 0.22f : 0.05f;

        var edgeTaper = MathF.Max(2f, 3f * scale);

        for (var y = 0; y < height; y++)
        {
            var py = y + 0.5f;
            var rowOffset = y * width;
            var edgeY = MathF.Min(py, height - py);

            for (var x = 0; x < width; x++)
            {
                var px = x + 0.5f;
                var d1 = RoundedRectSdf(px - cx, py - (cy + ambientOffsetY), hx, hy, radius);
                var d2 = RoundedRectSdf(px - cx, py - (cy + contactOffsetY), hx, hy, radius);

                var a1 = ambientOpacity / (1f + MathF.Exp(1.702f * d1 / ambientSigma));
                var a2 = contactOpacity / (1f + MathF.Exp(1.702f * d2 / contactSigma));
                var combined = 1f - (1f - a1) * (1f - a2);

                var edgeDist = MathF.Min(MathF.Min(px, width - px), edgeY);
                if (edgeDist < edgeTaper)
                {
                    combined *= Math.Clamp(edgeDist / edgeTaper, 0f, 1f);
                }

                mask[rowOffset + x] = combined;
            }
        }

        return mask;
    }

    private static float RoundedRectSdf(float dx, float dy, float hx, float hy, float radius)
    {
        var qx = MathF.Abs(dx) - (hx - radius);
        var qy = MathF.Abs(dy) - (hy - radius);
        var outX = MathF.Max(qx, 0f);
        var outY = MathF.Max(qy, 0f);
        return MathF.Sqrt(outX * outX + outY * outY) + MathF.Min(MathF.Max(qx, qy), 0f) - radius;
    }

    private static byte ToByte(float value) => (byte)Math.Clamp((int)MathF.Round(value), 0, 255);

    private static void ConfigureGraphics(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
    }

    private int CalculateMenuWidth()
    {
        var maxTextWidth = 0;
        const TextFormatFlags measureFlags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        foreach (var item in _items)
        {
            if (item.IsSeparator || string.IsNullOrEmpty(item.Text)) continue;
            var measured = TextRenderer.MeasureText(item.Text, _menuFont, Size.Empty, measureFlags).Width;
            if (measured > maxTextWidth) maxTextWidth = measured;
        }

        return WindowLayoutHelper.CalculateTrayMenuWidth(_metrics, maxTextWidth);
    }

    private void MoveHighlight(int direction)
    {
        if (_items.Count == 0) return;
        var start = _hoverIndex < 0
            ? (direction > 0 ? -1 : _items.Count)
            : _hoverIndex;

        for (var step = 1; step <= _items.Count; step++)
        {
            var candidate = (start + direction * step + _items.Count) % _items.Count;
            if (!_items[candidate].IsSeparator && _items[candidate].Enabled)
            {
                _hoverIndex = candidate;
                UpdateLayeredSurface();
                return;
            }
        }
    }

    private void InvokeItem(int index)
    {
        if (index < 0 || index >= _items.Count || !_items[index].Enabled || _items[index].IsSeparator) return;

        var action = _items[index].Action;
        Close();
        action?.Invoke();
    }

    private void RenderCard(Graphics g)
    {
        var palette = GetPalette(_darkTheme);
        var scale = WindowLayoutHelper.GetScaleFactor(DeviceDpi);

        using (var bgBrush = new SolidBrush(palette.Background))
        {
            g.FillRectangle(bgBrush, 0, 0, CardSize.Width, CardSize.Height);
        }

        var y = _metrics.OuterPaddingY;
        var previousWasItem = false;
        var strokeWidth = Math.Max(1.25f, (float)(1.35 * scale));
        var textOffsetY = Math.Max(0, (int)Math.Round(0.5 * scale, MidpointRounding.AwayFromZero));

        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (item.IsSeparator)
            {
                using var pen = new Pen(palette.Separator, 1f);
                var lineY = y + _metrics.SeparatorHeight / 2;
                var inset = _metrics.OuterPaddingX + _metrics.ItemHorizontalPadding;
                g.DrawLine(pen, inset, lineY, CardSize.Width - inset, lineY);
                y += _metrics.SeparatorHeight;
                previousWasItem = false;
                continue;
            }

            if (previousWasItem) y += _metrics.ItemGap;

            var bounds = new Rectangle(
                _metrics.OuterPaddingX,
                y,
                CardSize.Width - _metrics.OuterPaddingX * 2,
                _metrics.ItemHeight);
            var isHovered = i == _hoverIndex && item.Enabled;
            var itemBg = isHovered
                ? (item.IsDanger ? palette.DangerHoverBackground : palette.HoverBackground)
                : palette.Background;

            if (isHovered)
            {
                using var hoverBrush = new SolidBrush(itemBg);
                using var path = RoundedRect(bounds, _metrics.HoverCornerRadius);
                g.FillPath(hoverBrush, path);
            }

            var fgColor = !item.Enabled
                ? palette.DisabledText
                : (isHovered && item.IsDanger ? palette.DangerText : palette.Text);
            var iconColor = !item.Enabled
                ? palette.DisabledText
                : (isHovered
                    ? (item.IsDanger ? palette.DangerText : palette.Text)
                    : palette.Icon);

            var iconX = bounds.Left + _metrics.ItemHorizontalPadding;
            var iconY = bounds.Top + (bounds.Height - _metrics.IconSize) / 2f;
            var iconBounds = new RectangleF(iconX, iconY, _metrics.IconSize, _metrics.IconSize);
            DrawMenuIcon(g, item.Icon, iconBounds, iconColor, strokeWidth);

            var textLeft = iconX + _metrics.IconSize + _metrics.IconTextGap;
            var textRight = bounds.Right - _metrics.ItemTrailingPadding;
            var textRect = new Rectangle(
                textLeft,
                bounds.Top + textOffsetY,
                Math.Max(1, textRight - textLeft),
                Math.Max(1, bounds.Height - textOffsetY));

            TextRenderer.DrawText(
                g,
                item.Text,
                Font,
                textRect,
                fgColor,
                itemBg,
                TextFormatFlags.Left
                    | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.NoPrefix
                    | TextFormatFlags.NoPadding
                    | TextFormatFlags.PreserveGraphicsClipping);

            y += _metrics.ItemHeight;
            previousWasItem = true;
        }
    }

    private static void DrawMenuIcon(Graphics g, TrayMenuIcon icon, RectangleF bounds, Color color, float strokeWidth)
    {
        if (icon == TrayMenuIcon.None) return;

        using var pen = new Pen(color, strokeWidth)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        var x = bounds.X;
        var y = bounds.Y;
        var w = bounds.Width;
        var h = bounds.Height;

        switch (icon)
        {
            case TrayMenuIcon.ShowWindow:
                {
                    var rect = new RectangleF(x + w * 0.10f, y + h * 0.16f, w * 0.80f, h * 0.68f);
                    using var frame = RoundedRectF(rect, w * 0.16f);
                    g.DrawPath(pen, frame);
                    var headerY = rect.Top + rect.Height * 0.34f;
                    g.DrawLine(pen, rect.Left + 0.5f, headerY, rect.Right - 0.5f, headerY);
                    break;
                }

            case TrayMenuIcon.Restart:
                {
                    var arcRect = new RectangleF(x + w * 0.14f, y + h * 0.14f, w * 0.72f, h * 0.72f);
                    g.DrawArc(pen, arcRect, 40f, 285f);
                    var tipX = x + w * 0.84f;
                    var tipY = y + h * 0.34f;
                    g.DrawLines(pen, [
                        new PointF(tipX - w * 0.22f, tipY - h * 0.04f),
                        new PointF(tipX, tipY),
                        new PointF(tipX + w * 0.02f, tipY - h * 0.22f)
                    ]);
                    break;
                }

            case TrayMenuIcon.Start:
                {
                    var points = new PointF[]
                    {
                        new(x + w * 0.28f, y + h * 0.18f),
                        new(x + w * 0.82f, y + h * 0.50f),
                        new(x + w * 0.28f, y + h * 0.82f)
                    };
                    g.DrawPolygon(pen, points);
                    break;
                }

            case TrayMenuIcon.Stop:
                {
                    var rect = new RectangleF(x + w * 0.20f, y + h * 0.20f, w * 0.60f, h * 0.60f);
                    using var square = RoundedRectF(rect, w * 0.16f);
                    g.DrawPath(pen, square);
                    break;
                }

            case TrayMenuIcon.Exit:
                {
                    // Left door frame
                    g.DrawLines(pen, [
                        new PointF(x + w * 0.50f, y + h * 0.16f),
                        new PointF(x + w * 0.22f, y + h * 0.16f),
                        new PointF(x + w * 0.22f, y + h * 0.84f),
                        new PointF(x + w * 0.50f, y + h * 0.84f)
                    ]);
                    // Right exit arrow
                    var midY = y + h * 0.50f;
                    g.DrawLine(pen, x + w * 0.44f, midY, x + w * 0.84f, midY);
                    g.DrawLines(pen, [
                        new PointF(x + w * 0.66f, y + h * 0.32f),
                        new PointF(x + w * 0.84f, midY),
                        new PointF(x + w * 0.66f, y + h * 0.68f)
                    ]);
                    break;
                }
        }
    }

    private int HitTest(Point point)
    {
        var cardX = point.X - _metrics.ShadowMargin;
        var cardY = point.Y - _metrics.ShadowMargin;
        if (cardX < _metrics.OuterPaddingX || cardX >= CardSize.Width - _metrics.OuterPaddingX) return -1;

        var y = _metrics.OuterPaddingY;
        var previousWasItem = false;
        for (var i = 0; i < _items.Count; i++)
        {
            if (_items[i].IsSeparator)
            {
                if (cardY >= y && cardY < y + _metrics.SeparatorHeight) return -1;
                y += _metrics.SeparatorHeight;
                previousWasItem = false;
                continue;
            }

            if (previousWasItem) y += _metrics.ItemGap;
            if (cardY >= y && cardY < y + _metrics.ItemHeight)
            {
                return i;
            }

            y += _metrics.ItemHeight;
            previousWasItem = true;
        }

        return -1;
    }

    private static TrayMenuPalette GetPalette(bool darkTheme) => darkTheme
        ? new TrayMenuPalette(
            Background: Color.FromArgb(35, 35, 39),
            Hairline: Color.FromArgb(22, 255, 255, 255),
            HoverBackground: Color.FromArgb(50, 50, 56),
            DangerHoverBackground: Color.FromArgb(63, 35, 38),
            Text: Color.FromArgb(244, 244, 245),
            Icon: Color.FromArgb(161, 161, 170),
            DangerText: Color.FromArgb(248, 113, 113),
            DisabledText: Color.FromArgb(100, 100, 108),
            Separator: Color.FromArgb(56, 56, 62))
        : new TrayMenuPalette(
            Background: Color.FromArgb(255, 255, 255),
            Hairline: Color.FromArgb(15, 0, 0, 0),
            HoverBackground: Color.FromArgb(244, 244, 245),
            DangerHoverBackground: Color.FromArgb(254, 242, 242),
            Text: Color.FromArgb(24, 24, 27),
            Icon: Color.FromArgb(82, 82, 91),
            DangerText: Color.FromArgb(220, 38, 38),
            DisabledText: Color.FromArgb(161, 161, 170),
            Separator: Color.FromArgb(236, 236, 239));

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius) =>
        RoundedRectF(new RectangleF(bounds.X, bounds.Y, bounds.Width, bounds.Height), radius);

    private static GraphicsPath RoundedRectF(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Max(1f, Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height)));
        var arc = new RectangleF(bounds.Location, new SizeF(diameter, diameter));
        path.AddArc(arc, 180, 90);
        arc.X = bounds.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = bounds.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = bounds.Left;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _menuFont.Dispose();
        }

        base.Dispose(disposing);
    }

    private readonly record struct TrayMenuPalette(
        Color Background,
        Color Hairline,
        Color HoverBackground,
        Color DangerHoverBackground,
        Color Text,
        Color Icon,
        Color DangerText,
        Color DisabledText,
        Color Separator);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetDC(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool UpdateLayeredWindow(
        IntPtr hwnd,
        IntPtr hdcDst,
        Point* pptDst,
        Size* psize,
        IntPtr hdcSrc,
        Point* pptSrc,
        uint crKey,
        BlendFunction* pblend,
        uint dwFlags);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr CreateCompatibleDC(IntPtr hDC);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(IntPtr hDC);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(IntPtr hObject);
}
