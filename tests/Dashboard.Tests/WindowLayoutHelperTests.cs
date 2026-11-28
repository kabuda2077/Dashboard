using System.Drawing;

namespace Dashboard.Tests;

public sealed class WindowLayoutHelperTests
{
    [Theory]
    // 100% (96 DPI): 1366x768 (work ~1366x728), 1920x1080 (work ~1920x1040), 2560x1440 (work ~2560x1400), 3840x2160 (work ~3840x2120)
    [InlineData(96, 1366, 728, 1120, 720, 1360, 728)]
    [InlineData(96, 1920, 1040, 1120, 720, 1360, 840)]
    [InlineData(96, 2560, 1400, 1120, 720, 1360, 840)]
    [InlineData(96, 3840, 2120, 1120, 720, 1360, 840)]
    // 125% (120 DPI): scaled min 1400x900, default 1700x1050
    [InlineData(120, 1366, 720, 1366, 720, 1366, 720)]
    [InlineData(120, 1920, 1030, 1400, 900, 1700, 1030)]
    [InlineData(120, 2560, 1390, 1400, 900, 1700, 1050)]
    [InlineData(120, 3840, 2110, 1400, 900, 1700, 1050)]
    // 150% (144 DPI): scaled min 1680x1080, default 2040x1260
    // 1920x1080 at 150% (taskbar ~60px -> work 1920x1020; or logical 1280x680 if virtualized)
    [InlineData(144, 1280, 680, 1280, 680, 1280, 680)]
    [InlineData(144, 1920, 1020, 1680, 1020, 1920, 1020)]
    [InlineData(144, 2560, 1380, 1680, 1080, 2040, 1260)]
    [InlineData(144, 3840, 2100, 1680, 1080, 2040, 1260)]
    // 200% (192 DPI): scaled min 2240x1440, default 2720x1680
    [InlineData(192, 1920, 1000, 1920, 1000, 1920, 1000)]
    [InlineData(192, 2560, 1360, 2240, 1360, 2560, 1360)]
    [InlineData(192, 3840, 2080, 2240, 1440, 2720, 1680)]
    public void MainWindowSizingScalesWithDpiAndClampsToWorkingArea(
        int dpi,
        int workWidth,
        int workHeight,
        int expectedMinWidth,
        int expectedMinHeight,
        int expectedDefaultWidth,
        int expectedDefaultHeight)
    {
        var sizing = WindowLayoutHelper.CalculateMainWindowSizing(dpi, new Size(workWidth, workHeight));

        Assert.Equal(new Size(expectedMinWidth, expectedMinHeight), sizing.MinimumSize);
        Assert.Equal(new Size(expectedDefaultWidth, expectedDefaultHeight), sizing.DefaultSize);
        Assert.True(sizing.MinimumSize.Width <= workWidth);
        Assert.True(sizing.MinimumSize.Height <= workHeight);
        Assert.True(sizing.DefaultSize.Width >= sizing.MinimumSize.Width && sizing.DefaultSize.Width <= workWidth);
        Assert.True(sizing.DefaultSize.Height >= sizing.MinimumSize.Height && sizing.DefaultSize.Height <= workHeight);
    }

    [Theory]
    [InlineData(96, 190, 38, 11, 5, 14, 14, 9, 8)]
    [InlineData(120, 238, 48, 14, 6, 18, 18, 11, 10)]
    [InlineData(144, 285, 57, 17, 8, 21, 21, 14, 12)]
    [InlineData(192, 380, 76, 22, 10, 28, 28, 18, 16)]
    public void TrayMenuMetricsScaleProportionallyWithDpi(
        int dpi,
        int width,
        int itemHeight,
        int separatorHeight,
        int outerPadding,
        int textPadding,
        int cornerRadius,
        int hoverCornerRadius,
        int edgeMargin)
    {
        var metrics = WindowLayoutHelper.CalculateTrayMenuMetrics(dpi);

        Assert.Equal(width, metrics.MenuWidth);
        Assert.Equal(itemHeight, metrics.ItemHeight);
        Assert.Equal(separatorHeight, metrics.SeparatorHeight);
        Assert.Equal(outerPadding, metrics.OuterPadding);
        Assert.Equal(textPadding, metrics.TextHorizontalPadding);
        Assert.Equal(cornerRadius, metrics.CornerRadius);
        Assert.Equal(hoverCornerRadius, metrics.HoverCornerRadius);
        Assert.Equal(edgeMargin, metrics.ScreenEdgeMargin);

        var totalHeight = WindowLayoutHelper.CalculateTrayMenuHeight(metrics, [false, false, false, true, false]);
        Assert.Equal(outerPadding * 2 + itemHeight * 4 + separatorHeight, totalHeight);
    }

    [Fact]
    public void TrayMenuLocationStaysInsideWorkingAreaNearEdges()
    {
        var workArea = new Rectangle(0, 0, 1920, 1040);
        var menuSize = new Size(285, 261);

        var nearBottomRight = WindowLayoutHelper.CalculateTrayMenuLocation(new Point(1910, 1035), menuSize, workArea, 12);
        Assert.Equal(new Point(1920 - 285 - 12, 1040 - 261 - 12), nearBottomRight);

        var nearTopLeft = WindowLayoutHelper.CalculateTrayMenuLocation(new Point(0, 0), menuSize, workArea, 12);
        Assert.Equal(new Point(12, 12), nearTopLeft);
    }
}
