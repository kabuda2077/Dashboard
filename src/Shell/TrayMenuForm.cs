using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Dashboard.Shell;

internal sealed record TrayMenuItem(
    string Text,
    Action? Action = null,
    bool Enabled = true,
    bool IsSeparator = false,
    bool IsDanger = false)
{
    public static TrayMenuItem Separator() => new("", IsSeparator: true);
}

internal sealed partial class TrayMenuForm : Form
{
    private const int CsDropShadow = 0x00020000;
    private const int WsExToolWindow = 0x00000080;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;

    private readonly IReadOnlyList<TrayMenuItem> _items;
    private readonly TrayMenuMetrics _metrics;
    private readonly bool _darkTheme;
    private readonly Font _menuFont;

    private bool _nativeBorderApplied;
    private int _hoverIndex = -1;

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
        ClientSize = new Size(width, height);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= CsDropShadow;
            cp.ExStyle |= WsExToolWindow;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyNativeDwmChrome();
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
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverIndex == -1) return;
        _hoverIndex = -1;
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
        RenderMenu(e.Graphics, _hoverIndex, drawFallbackBorder: !_nativeBorderApplied);
    }

    internal Bitmap RenderPreviewBitmap(int hoverIndex = -1)
    {
        var bmp = new Bitmap(ClientSize.Width, ClientSize.Height);
        using var g = Graphics.FromImage(bmp);
        RenderMenu(g, hoverIndex, drawFallbackBorder: true);
        return bmp;
    }

    private void RenderMenu(Graphics g, int hoverIndex, bool drawFallbackBorder)
    {
        var palette = GetPalette(_darkTheme);
        var scale = WindowLayoutHelper.GetScaleFactor(DeviceDpi);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        using (var bgBrush = new SolidBrush(palette.Background))
        {
            g.FillRectangle(bgBrush, 0, 0, ClientSize.Width, ClientSize.Height);
        }

        var y = _metrics.OuterPaddingY;
        var previousWasItem = false;
        var textOffsetY = Math.Max(0, (int)Math.Round(0.5 * scale, MidpointRounding.AwayFromZero));

        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (item.IsSeparator)
            {
                using var pen = new Pen(palette.Separator, 1f);
                var lineY = y + _metrics.SeparatorHeight / 2;
                var inset = _metrics.OuterPaddingX + Math.Max(4, _metrics.ItemHorizontalPadding - 3);
                g.DrawLine(pen, inset, lineY, ClientSize.Width - inset, lineY);
                y += _metrics.SeparatorHeight;
                previousWasItem = false;
                continue;
            }

            if (previousWasItem) y += _metrics.ItemGap;

            var bounds = new Rectangle(
                _metrics.OuterPaddingX,
                y,
                ClientSize.Width - _metrics.OuterPaddingX * 2,
                _metrics.ItemHeight);
            var isHovered = i == hoverIndex && item.Enabled;
            var itemBg = isHovered
                ? (item.IsDanger ? palette.DangerHoverBackground : palette.HoverBackground)
                : palette.Background;

            if (isHovered)
            {
                using var hoverBrush = new SolidBrush(itemBg);
                using var path = CreateRoundedRect(bounds, _metrics.HoverCornerRadius);
                g.FillPath(hoverBrush, path);
            }

            var fgColor = !item.Enabled
                ? palette.DisabledText
                : (isHovered && item.IsDanger ? palette.DangerText : palette.Text);

            var textLeft = bounds.Left + _metrics.ItemHorizontalPadding;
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

        if (drawFallbackBorder)
        {
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            using var borderPen = new Pen(palette.Border, 1f);
            g.DrawRectangle(borderPen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }
    }

    private unsafe void ApplyNativeDwmChrome()
    {
        if (!IsHandleCreated) return;

        var dark = _darkTheme ? 1 : 0;
        _ = DwmSetWindowAttribute(Handle, DwmwaUseImmersiveDarkMode, &dark, sizeof(int));

        var corner = DwmwcpRound;
        var cornerHr = DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, &corner, sizeof(int));

        var border = ToColorRef(GetPalette(_darkTheme).Border);
        var borderHr = DwmSetWindowAttribute(Handle, DwmwaBorderColor, &border, sizeof(int));

        _nativeBorderApplied = cornerHr == 0 && borderHr == 0;
    }

    private int CalculateMenuWidth()
    {
        var maxTextWidth = 0;
        const TextFormatFlags measureFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        foreach (var item in _items)
        {
            if (item.IsSeparator || string.IsNullOrEmpty(item.Text)) continue;
            var measured = TextRenderer.MeasureText(item.Text, Font, Size.Empty, measureFlags).Width;
            if (measured > maxTextWidth) maxTextWidth = measured;
        }

        return WindowLayoutHelper.CalculateTrayMenuWidth(_metrics, maxTextWidth);
    }

    private int HitTest(Point point)
    {
        if (point.X < _metrics.OuterPaddingX || point.X >= ClientSize.Width - _metrics.OuterPaddingX)
        {
            return -1;
        }

        var y = _metrics.OuterPaddingY;
        var previousWasItem = false;
        for (var i = 0; i < _items.Count; i++)
        {
            if (_items[i].IsSeparator)
            {
                y += _metrics.SeparatorHeight;
                previousWasItem = false;
                continue;
            }

            if (previousWasItem) y += _metrics.ItemGap;

            if (point.Y >= y && point.Y < y + _metrics.ItemHeight)
            {
                return _items[i].Enabled ? i : -1;
            }

            y += _metrics.ItemHeight;
            previousWasItem = true;
        }

        return -1;
    }

    private void MoveHighlight(int step)
    {
        if (_items.Count == 0) return;

        var start = _hoverIndex < 0 ? (step > 0 ? -1 : _items.Count) : _hoverIndex;
        for (var offset = 1; offset <= _items.Count; offset++)
        {
            var candidate = (start + step * offset + _items.Count * 2) % _items.Count;
            if (!_items[candidate].IsSeparator && _items[candidate].Enabled)
            {
                _hoverIndex = candidate;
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

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (diameter <= 0)
        {
            path.AddRectangle(bounds);
            return path;
        }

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

    private static int ToColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);

    private static TrayMenuPalette GetPalette(bool darkTheme) => darkTheme
        ? new TrayMenuPalette(
            Background: Color.FromArgb(31, 31, 35),
            Border: Color.FromArgb(51, 51, 57),
            HoverBackground: Color.FromArgb(45, 45, 51),
            DangerHoverBackground: Color.FromArgb(59, 36, 40),
            Text: Color.FromArgb(244, 244, 245),
            DisabledText: Color.FromArgb(113, 113, 122),
            DangerText: Color.FromArgb(248, 113, 113),
            Separator: Color.FromArgb(46, 46, 52))
        : new TrayMenuPalette(
            Background: Color.FromArgb(251, 251, 252),
            Border: Color.FromArgb(226, 226, 230),
            HoverBackground: Color.FromArgb(238, 238, 241),
            DangerHoverBackground: Color.FromArgb(252, 238, 238),
            Text: Color.FromArgb(29, 29, 31),
            DisabledText: Color.FromArgb(156, 163, 175),
            DangerText: Color.FromArgb(220, 38, 38),
            Separator: Color.FromArgb(234, 234, 239));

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
        Color Border,
        Color HoverBackground,
        Color DangerHoverBackground,
        Color Text,
        Color DisabledText,
        Color DangerText,
        Color Separator);

    [LibraryImport("dwmapi.dll")]
    private static unsafe partial int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, int* pvAttribute, int cbAttribute);
}
