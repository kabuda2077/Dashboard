namespace Dashboard;

internal readonly record struct WindowSizing(Size MinimumSize, Size DefaultSize);

internal readonly record struct TrayMenuMetrics(
    int CornerRadius,
    int HoverCornerRadius,
    int MenuWidth,
    int OuterPadding,
    int TextHorizontalPadding,
    int ItemHeight,
    int SeparatorHeight,
    int ScreenEdgeMargin);

internal static class WindowLayoutHelper
{
    internal const int BaseDefaultWidth = 1360;
    internal const int BaseDefaultHeight = 840;
    internal const int BaseMinimumWidth = 1120;
    internal const int BaseMinimumHeight = 720;
    internal const int BaseResizeBorderThickness = 8;
    internal const int BaseMaximizedContentPadding = 8;

    private const int BaseTrayCornerRadius = 14;
    private const int BaseTrayHoverCornerRadius = 9;
    private const int BaseTrayMenuWidth = 190;
    private const int BaseTrayOuterPadding = 5;
    private const int BaseTrayTextHorizontalPadding = 14;
    private const int BaseTrayItemHeight = 38;
    private const int BaseTraySeparatorHeight = 11;
    private const int BaseTrayScreenEdgeMargin = 8;

    internal static double GetScaleFactor(int deviceDpi) => deviceDpi > 0 ? deviceDpi / 96.0 : 1.0;

    internal static int ScalePixels(int basePixels, int deviceDpi, int minimum = 1)
    {
        if (basePixels <= 0)
        {
            return 0;
        }

        var scaled = (int)Math.Round(basePixels * GetScaleFactor(deviceDpi), MidpointRounding.AwayFromZero);
        return Math.Max(minimum, scaled);
    }

    internal static WindowSizing CalculateMainWindowSizing(int deviceDpi, Size workingArea)
    {
        var scale = GetScaleFactor(deviceDpi);
        var scaledMinWidth = (int)Math.Round(BaseMinimumWidth * scale, MidpointRounding.AwayFromZero);
        var scaledMinHeight = (int)Math.Round(BaseMinimumHeight * scale, MidpointRounding.AwayFromZero);
        var scaledDefaultWidth = (int)Math.Round(BaseDefaultWidth * scale, MidpointRounding.AwayFromZero);
        var scaledDefaultHeight = (int)Math.Round(BaseDefaultHeight * scale, MidpointRounding.AwayFromZero);

        var maxWidth = workingArea.Width > 0 ? workingArea.Width : scaledDefaultWidth;
        var maxHeight = workingArea.Height > 0 ? workingArea.Height : scaledDefaultHeight;

        var minimumWidth = Math.Max(1, Math.Min(scaledMinWidth, maxWidth));
        var minimumHeight = Math.Max(1, Math.Min(scaledMinHeight, maxHeight));
        var defaultWidth = Math.Clamp(scaledDefaultWidth, minimumWidth, maxWidth);
        var defaultHeight = Math.Clamp(scaledDefaultHeight, minimumHeight, maxHeight);

        return new WindowSizing(
            new Size(minimumWidth, minimumHeight),
            new Size(defaultWidth, defaultHeight));
    }

    internal static TrayMenuMetrics CalculateTrayMenuMetrics(int deviceDpi) => new(
        CornerRadius: ScalePixels(BaseTrayCornerRadius, deviceDpi),
        HoverCornerRadius: ScalePixels(BaseTrayHoverCornerRadius, deviceDpi),
        MenuWidth: ScalePixels(BaseTrayMenuWidth, deviceDpi),
        OuterPadding: ScalePixels(BaseTrayOuterPadding, deviceDpi),
        TextHorizontalPadding: ScalePixels(BaseTrayTextHorizontalPadding, deviceDpi),
        ItemHeight: ScalePixels(BaseTrayItemHeight, deviceDpi),
        SeparatorHeight: ScalePixels(BaseTraySeparatorHeight, deviceDpi),
        ScreenEdgeMargin: ScalePixels(BaseTrayScreenEdgeMargin, deviceDpi));

    internal static int CalculateTrayMenuHeight(TrayMenuMetrics metrics, IEnumerable<bool> isSeparatorFlags)
    {
        var total = metrics.OuterPadding * 2;
        foreach (var isSeparator in isSeparatorFlags)
        {
            total += isSeparator ? metrics.SeparatorHeight : metrics.ItemHeight;
        }

        return total;
    }

    internal static Point CalculateTrayMenuLocation(Point cursor, Size menuSize, Rectangle workingArea, int edgeMargin)
    {
        var margin = Math.Max(0, edgeMargin);
        var maxX = workingArea.Right - menuSize.Width - margin;
        var maxY = workingArea.Bottom - menuSize.Height - margin;
        var minX = workingArea.Left + margin;
        var minY = workingArea.Top + margin;

        var x = maxX >= minX ? Math.Clamp(cursor.X, minX, maxX) : workingArea.Left;
        var y = maxY >= minY ? Math.Clamp(cursor.Y, minY, maxY) : workingArea.Top;
        return new Point(x, y);
    }
}
