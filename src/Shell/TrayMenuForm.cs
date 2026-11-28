using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Dashboard.Shell;

internal sealed record TrayMenuItem(string Text, Action? Action = null, bool Enabled = true, bool IsSeparator = false)
{
    public static TrayMenuItem Separator() => new("", IsSeparator: true);
}

internal sealed partial class TrayMenuForm : Form
{
    private const int CsDropShadow = 0x00020000;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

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
        BackColor = darkTheme ? Color.FromArgb(32, 32, 36) : Color.White;
        DoubleBuffered = true;
        Font = _menuFont;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;

        var height = WindowLayoutHelper.CalculateTrayMenuHeight(_metrics, _items.Select(i => i.IsSeparator));
        Size = new Size(_metrics.MenuWidth, height);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= CsDropShadow;
            return cp;
        }
    }

    protected override unsafe void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            var preference = DwmwcpRound;
            _ = DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, &preference, sizeof(int));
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
        var hrgn = CreateRoundRectRgn(0, 0, Width + 1, Height + 1, _metrics.CornerRadius, _metrics.CornerRadius);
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

        _bufferDirty = true;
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
        if (index < 0 || index >= _items.Count || !_items[index].Enabled || _items[index].IsSeparator) return;

        var action = _items[index].Action;
        Close();
        action?.Invoke();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_menuBuffer is null || _bufferDirty)
        {
            _menuBuffer?.Dispose();
            _menuBuffer = new Bitmap(Width, Height);
            using var g = Graphics.FromImage(_menuBuffer);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            RenderMenu(g);
            _bufferDirty = false;
        }

        e.Graphics.DrawImageUnscaled(_menuBuffer, 0, 0);
    }

    private void RenderMenu(Graphics g)
    {
        var bg = _darkTheme ? Color.FromArgb(32, 32, 36) : Color.White;
        var hoverBg = _darkTheme ? Color.FromArgb(48, 48, 54) : Color.FromArgb(243, 244, 246);
        var textColor = _darkTheme ? Color.FromArgb(244, 244, 245) : Color.FromArgb(24, 24, 27);
        var disabledColor = _darkTheme ? Color.FromArgb(113, 113, 122) : Color.FromArgb(161, 161, 170);
        var separatorColor = _darkTheme ? Color.FromArgb(56, 56, 62) : Color.FromArgb(229, 232, 236);

        using (var bgBrush = new SolidBrush(bg))
        {
            g.FillRectangle(bgBrush, 0, 0, Width, Height);
        }

        var y = _metrics.OuterPadding;
        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (item.IsSeparator)
            {
                using var pen = new Pen(separatorColor);
                var lineY = y + _metrics.SeparatorHeight / 2;
                g.DrawLine(pen, _metrics.OuterPadding, lineY, Width - _metrics.OuterPadding, lineY);
                y += _metrics.SeparatorHeight;
                continue;
            }

            var bounds = new Rectangle(_metrics.OuterPadding, y, Width - _metrics.OuterPadding * 2, _metrics.ItemHeight);
            var itemBg = bg;
            if (i == _hoverIndex && item.Enabled)
            {
                itemBg = hoverBg;
                using var hoverBrush = new SolidBrush(itemBg);
                using var path = RoundedRect(bounds, _metrics.HoverCornerRadius);
                g.FillPath(hoverBrush, path);
            }

            var textRect = new Rectangle(
                bounds.Left + _metrics.TextHorizontalPadding,
                bounds.Top,
                bounds.Width - _metrics.TextHorizontalPadding * 2,
                bounds.Height);

            TextRenderer.DrawText(
                g,
                item.Text,
                Font,
                textRect,
                item.Enabled ? textColor : disabledColor,
                itemBg,
                TextFormatFlags.Left
                    | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.NoPrefix
                    | TextFormatFlags.PreserveGraphicsClipping);

            y += _metrics.ItemHeight;
        }
    }

    private int HitTest(Point point)
    {
        if (point.X < _metrics.OuterPadding || point.X >= Width - _metrics.OuterPadding) return -1;

        var y = _metrics.OuterPadding;
        for (var i = 0; i < _items.Count; i++)
        {
            var height = _items[i].IsSeparator ? _metrics.SeparatorHeight : _metrics.ItemHeight;
            if (point.Y >= y && point.Y < y + height)
            {
                return _items[i].IsSeparator ? -1 : i;
            }

            y += height;
        }

        return -1;
    }

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Max(2, radius * 2);
        var arc = new Rectangle(bounds.Location, new Size(diameter, diameter));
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

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(IntPtr hObject);

    [LibraryImport("dwmapi.dll")]
    private static unsafe partial int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, int* pvAttribute, int cbAttribute);
}
