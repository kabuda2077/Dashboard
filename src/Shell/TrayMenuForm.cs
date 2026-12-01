using System.Drawing.Drawing2D;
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
    private const int CsDropShadow = 0x00020000;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;

    private static readonly bool IsWindows11OrGreater = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    private readonly IReadOnlyList<TrayMenuItem> _items;
    private readonly TrayMenuMetrics _metrics;
    private readonly bool _darkTheme;
    private readonly Font _menuFont;
    private int _hoverIndex = -1;
    private Bitmap? _menuBuffer;
    private bool _bufferDirty = true;

    public TrayMenuForm(IReadOnlyList<TrayMenuItem> items, bool darkTheme)
    {
        _items = items;
        _darkTheme = darkTheme;
        _metrics = WindowLayoutHelper.CalculateTrayMenuMetrics(DeviceDpi);
        _menuFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular, GraphicsUnit.Point);

        AutoScaleMode = AutoScaleMode.None;
        BackColor = GetPalette(darkTheme).Background;
        DoubleBuffered = true;
        Font = _menuFont;
        FormBorderStyle = FormBorderStyle.None;
        KeyPreview = true;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;

        var width = CalculateMenuWidth();
        var height = WindowLayoutHelper.CalculateTrayMenuHeight(_metrics, _items.Select(i => i.IsSeparator));
        Size = new Size(width, height);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            if (!IsWindows11OrGreater)
            {
                cp.ClassStyle |= CsDropShadow;
            }

            return cp;
        }
    }

    protected override unsafe void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (IsWindows11OrGreater)
        {
            var darkMode = _darkTheme ? 1 : 0;
            _ = DwmSetWindowAttribute(Handle, DwmwaUseImmersiveDarkMode, &darkMode, sizeof(int));

            var preference = DwmwcpRound;
            _ = DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, &preference, sizeof(int));

            var borderColor = ToColorRef(GetPalette(_darkTheme).Border);
            _ = DwmSetWindowAttribute(Handle, DwmwaBorderColor, &borderColor, sizeof(int));
        }
    }

    public void ShowNear(Point point)
    {
        var workArea = Screen.FromPoint(point).WorkingArea;
        Location = WindowLayoutHelper.CalculateTrayMenuLocation(point, Size, workArea, _metrics.ScreenEdgeMargin);
        Show();
        Activate();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Close();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (!IsWindows11OrGreater)
        {
            var diameter = _metrics.CornerRadius * 2;
            var hrgn = CreateRoundRectRgn(0, 0, Width + 1, Height + 1, diameter, diameter);
            if (hrgn != IntPtr.Zero)
            {
                try
                {
                    Region?.Dispose();
                    Region = Region.FromHrgn(hrgn);
                }
                finally
                {
                    _ = DeleteObject(hrgn);
                }
            }
        }

        _bufferDirty = true;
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
        _bufferDirty = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverIndex == -1) return;
        _hoverIndex = -1;
        _bufferDirty = true;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;

        var index = HitTest(e.Location);
        if (index >= 0) InvokeItem(index);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_menuBuffer is null || _bufferDirty)
        {
            _menuBuffer?.Dispose();
            _menuBuffer = new Bitmap(Width, Height);
            using var g = Graphics.FromImage(_menuBuffer);
            ConfigureGraphics(g);
            RenderMenu(g, drawOuterBorder: !IsWindows11OrGreater);
            _bufferDirty = false;
        }

        e.Graphics.DrawImageUnscaled(_menuBuffer, 0, 0);
    }

    internal Bitmap RenderPreviewBitmap(int hoverIndex = -1)
    {
        var previousHover = _hoverIndex;
        _hoverIndex = hoverIndex;
        try
        {
            var bmp = new Bitmap(Width, Height);
            using var g = Graphics.FromImage(bmp);
            ConfigureGraphics(g);
            RenderMenu(g, drawOuterBorder: true);
            return bmp;
        }
        finally
        {
            _hoverIndex = previousHover;
        }
    }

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
                _bufferDirty = true;
                Invalidate();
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

    private void RenderMenu(Graphics g, bool drawOuterBorder)
    {
        var palette = GetPalette(_darkTheme);

        using (var bgBrush = new SolidBrush(palette.Background))
        {
            g.FillRectangle(bgBrush, 0, 0, Width, Height);
        }

        var y = _metrics.OuterPadding;
        var previousWasItem = false;
        var strokeWidth = Math.Max(1.25f, (float)(1.35 * WindowLayoutHelper.GetScaleFactor(DeviceDpi)));

        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (item.IsSeparator)
            {
                using var pen = new Pen(palette.Separator, 1f);
                var lineY = y + _metrics.SeparatorHeight / 2;
                var inset = _metrics.OuterPadding + _metrics.ItemHorizontalPadding / 2;
                g.DrawLine(pen, inset, lineY, Width - inset, lineY);
                y += _metrics.SeparatorHeight;
                previousWasItem = false;
                continue;
            }

            if (previousWasItem) y += _metrics.ItemGap;

            var bounds = new Rectangle(_metrics.OuterPadding, y, Width - _metrics.OuterPadding * 2, _metrics.ItemHeight);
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
                bounds.Top,
                Math.Max(1, textRight - textLeft),
                bounds.Height);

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

        if (drawOuterBorder)
        {
            using var borderPen = new Pen(palette.Border, 1f);
            using var borderPath = RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), _metrics.CornerRadius);
            g.DrawPath(borderPen, borderPath);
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
        if (point.X < _metrics.OuterPadding || point.X >= Width - _metrics.OuterPadding) return -1;

        var y = _metrics.OuterPadding;
        var previousWasItem = false;
        for (var i = 0; i < _items.Count; i++)
        {
            if (_items[i].IsSeparator)
            {
                if (point.Y >= y && point.Y < y + _metrics.SeparatorHeight) return -1;
                y += _metrics.SeparatorHeight;
                previousWasItem = false;
                continue;
            }

            if (previousWasItem) y += _metrics.ItemGap;
            if (point.Y >= y && point.Y < y + _metrics.ItemHeight)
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
            Border: Color.FromArgb(63, 63, 70),
            HoverBackground: Color.FromArgb(50, 50, 56),
            DangerHoverBackground: Color.FromArgb(63, 35, 38),
            Text: Color.FromArgb(244, 244, 245),
            Icon: Color.FromArgb(161, 161, 170),
            DangerText: Color.FromArgb(248, 113, 113),
            DisabledText: Color.FromArgb(100, 100, 108),
            Separator: Color.FromArgb(54, 54, 60))
        : new TrayMenuPalette(
            Background: Color.FromArgb(255, 255, 255),
            Border: Color.FromArgb(228, 228, 231),
            HoverBackground: Color.FromArgb(244, 244, 245),
            DangerHoverBackground: Color.FromArgb(254, 242, 242),
            Text: Color.FromArgb(24, 24, 27),
            Icon: Color.FromArgb(82, 82, 91),
            DangerText: Color.FromArgb(220, 38, 38),
            DisabledText: Color.FromArgb(161, 161, 170),
            Separator: Color.FromArgb(228, 228, 231));

    private static int ToColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);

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
            _menuBuffer?.Dispose();
        }

        base.Dispose(disposing);
    }

    private readonly record struct TrayMenuPalette(
        Color Background,
        Color Border,
        Color HoverBackground,
        Color DangerHoverBackground,
        Color Text,
        Color Icon,
        Color DangerText,
        Color DisabledText,
        Color Separator);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(IntPtr hObject);

    [LibraryImport("dwmapi.dll")]
    private static unsafe partial int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, int* pvAttribute, int cbAttribute);
}
