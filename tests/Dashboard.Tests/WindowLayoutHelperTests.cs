using System.Drawing;
using System.Windows.Forms;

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

    [Fact]
    public void ResolveInitialWindowPlacementFallsBackToCenteredDpiDefaultWhenMissingOrInvalid()
    {
        var primary = new Rectangle(0, 0, 1920, 1040);

        var missing = WindowLayoutHelper.ResolveInitialWindowPlacement(null, 96, primary, [primary]);
        Assert.False(missing.RestoredFromSaved);
        Assert.False(missing.IsMaximized);
        Assert.Equal(new Size(1120, 720), missing.MinimumSize);
        Assert.Equal(new Rectangle(280, 100, 1360, 840), missing.NormalBounds);

        var zeroSize = WindowLayoutHelper.ResolveInitialWindowPlacement(
            new WindowPlacement { X = 100, Y = 100, Width = 0, Height = 800, IsMaximized = true },
            96,
            primary,
            [primary]);
        Assert.False(zeroSize.RestoredFromSaved);
        Assert.False(zeroSize.IsMaximized);
        Assert.Equal(new Rectangle(280, 100, 1360, 840), zeroSize.NormalBounds);
    }

    [Fact]
    public void ResolveInitialWindowPlacementFallsBackWhenMonitorIsDisconnectedOrOverlapTooSmall()
    {
        var primary = new Rectangle(0, 0, 1920, 1040);

        // Saved on a disconnected secondary monitor to the right.
        var disconnected = WindowLayoutHelper.ResolveInitialWindowPlacement(
            new WindowPlacement { X = 2100, Y = 120, Width = 1400, Height = 900, IsMaximized = false },
            96,
            primary,
            [primary]);
        Assert.False(disconnected.RestoredFromSaved);
        Assert.Equal(new Rectangle(280, 100, 1360, 840), disconnected.NormalBounds);

        // Barely intersecting (only 40px visible horizontally, below MinVisibleOverlapWidth).
        var barelyVisible = WindowLayoutHelper.ResolveInitialWindowPlacement(
            new WindowPlacement { X = 1880, Y = 100, Width = 1400, Height = 900, IsMaximized = false },
            96,
            primary,
            [primary]);
        Assert.False(barelyVisible.RestoredFromSaved);
        Assert.Equal(new Rectangle(280, 100, 1360, 840), barelyVisible.NormalBounds);
    }

    [Fact]
    public void ResolveInitialWindowPlacementRestoresOnSecondaryMonitorAndClampsOversizedBounds()
    {
        var primary = new Rectangle(0, 0, 1920, 1040);
        var secondary = new Rectangle(1920, 0, 2560, 1400);

        var onSecondary = WindowLayoutHelper.ResolveInitialWindowPlacement(
            new WindowPlacement { X = 2100, Y = 120, Width = 1500, Height = 920, IsMaximized = true },
            96,
            primary,
            [primary, secondary]);
        Assert.True(onSecondary.RestoredFromSaved);
        Assert.True(onSecondary.IsMaximized);
        Assert.Equal(new Rectangle(2100, 120, 1500, 920), onSecondary.NormalBounds);

        // Saved size exceeds current screen working area -> clamped to screen working area.
        var oversized = WindowLayoutHelper.ResolveInitialWindowPlacement(
            new WindowPlacement { X = 500, Y = 400, Width = 2400, Height = 1500, IsMaximized = false },
            96,
            primary,
            [primary]);
        Assert.True(oversized.RestoredFromSaved);
        Assert.Equal(new Rectangle(0, 0, 1920, 1040), oversized.NormalBounds);

        // Saved size smaller than minimum -> expanded to minimum and kept within working area.
        var undersized = WindowLayoutHelper.ResolveInitialWindowPlacement(
            new WindowPlacement { X = 1500, Y = 800, Width = 600, Height = 400, IsMaximized = false },
            96,
            primary,
            [primary]);
        Assert.True(undersized.RestoredFromSaved);
        Assert.Equal(new Size(1120, 720), undersized.NormalBounds.Size);
        Assert.Equal(new Point(800, 320), undersized.NormalBounds.Location);
    }

    [Fact]
    public void CaptureWindowPlacementPreservesNormalBoundsAcrossNormalMaximizedAndTrayHiddenStates()
    {
        var primary = new Rectangle(0, 0, 1920, 1040);

        var normal = WindowLayoutHelper.CaptureWindowPlacement(
            FormWindowState.Normal,
            isVisible: true,
            currentBounds: new Rectangle(100, 80, 1400, 880),
            restoreBounds: Rectangle.Empty,
            trayRestoreBounds: new Rectangle(50, 50, 1360, 840),
            trayRestoreState: FormWindowState.Normal,
            [primary]);
        Assert.Equal(new WindowPlacement { X = 100, Y = 80, Width = 1400, Height = 880, IsMaximized = false }, normal);

        var maximized = WindowLayoutHelper.CaptureWindowPlacement(
            FormWindowState.Maximized,
            isVisible: true,
            currentBounds: new Rectangle(0, 0, 1920, 1040),
            restoreBounds: new Rectangle(120, 90, 1420, 900),
            trayRestoreBounds: new Rectangle(50, 50, 1360, 840),
            trayRestoreState: FormWindowState.Normal,
            [primary]);
        Assert.Equal(new WindowPlacement { X = 120, Y = 90, Width = 1420, Height = 900, IsMaximized = true }, maximized);

        // Hidden to tray after being maximized: should persist tray restore normal bounds + maximized flag.
        var hiddenFromMaximized = WindowLayoutHelper.CaptureWindowPlacement(
            FormWindowState.Minimized,
            isVisible: false,
            currentBounds: new Rectangle(-32000, -32000, 160, 28),
            restoreBounds: new Rectangle(120, 90, 1420, 900),
            trayRestoreBounds: new Rectangle(120, 90, 1420, 900),
            trayRestoreState: FormWindowState.Maximized,
            [primary]);
        Assert.Equal(new WindowPlacement { X = 120, Y = 90, Width = 1420, Height = 900, IsMaximized = true }, hiddenFromMaximized);

        // Off-screen test window should not be persisted.
        var offscreen = WindowLayoutHelper.CaptureWindowPlacement(
            FormWindowState.Normal,
            isVisible: true,
            currentBounds: new Rectangle(-15000, -15000, 1360, 840),
            restoreBounds: Rectangle.Empty,
            trayRestoreBounds: new Rectangle(-15000, -15000, 1360, 840),
            trayRestoreState: FormWindowState.Normal,
            [primary]);
        Assert.Null(offscreen);
    }
}
