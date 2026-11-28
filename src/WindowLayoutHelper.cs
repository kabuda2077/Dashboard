namespace Dashboard;

internal readonly record struct WindowSizing(Size MinimumSize, Size DefaultSize);

internal readonly record struct ResolvedWindowPlacement(
    Rectangle NormalBounds,
    Size MinimumSize,
    bool IsMaximized,
    bool RestoredFromSaved);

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
    private const int MinVisibleOverlapWidth = 100;
    private const int MinVisibleOverlapHeight = 60;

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

    internal static Rectangle CenterInWorkingArea(Size size, Rectangle workingArea)
    {
        var width = workingArea.Width > 0 ? Math.Min(size.Width, workingArea.Width) : size.Width;
        var height = workingArea.Height > 0 ? Math.Min(size.Height, workingArea.Height) : size.Height;
        var x = workingArea.Left + (workingArea.Width - width) / 2;
        var y = workingArea.Top + (workingArea.Height - height) / 2;
        return new Rectangle(x, y, width, height);
    }

    internal static ResolvedWindowPlacement ResolveInitialWindowPlacement(
        WindowPlacement? saved,
        int deviceDpi,
        Rectangle primaryWorkingArea,
        IReadOnlyList<Rectangle> allWorkingAreas)
    {
        var defaultSizing = CalculateMainWindowSizing(deviceDpi, primaryWorkingArea.Size);
        if (saved is null || saved.Width <= 0 || saved.Height <= 0)
        {
            return new ResolvedWindowPlacement(
                CenterInWorkingArea(defaultSizing.DefaultSize, primaryWorkingArea),
                defaultSizing.MinimumSize,
                IsMaximized: false,
                RestoredFromSaved: false);
        }

        var savedBounds = new Rectangle(saved.X, saved.Y, saved.Width, saved.Height);
        Rectangle? bestWorkingArea = null;
        long bestOverlapArea = 0;

        foreach (var workArea in allWorkingAreas)
        {
            if (workArea.Width <= 0 || workArea.Height <= 0)
            {
                continue;
            }

            var intersection = Rectangle.Intersect(savedBounds, workArea);
            if (intersection.Width <= 0 || intersection.Height <= 0)
            {
                continue;
            }

            var requiredWidth = Math.Min(MinVisibleOverlapWidth, Math.Min(savedBounds.Width, workArea.Width));
            var requiredHeight = Math.Min(MinVisibleOverlapHeight, Math.Min(savedBounds.Height, workArea.Height));
            if (intersection.Width < requiredWidth || intersection.Height < requiredHeight)
            {
                continue;
            }

            var area = (long)intersection.Width * intersection.Height;
            if (area > bestOverlapArea)
            {
                bestOverlapArea = area;
                bestWorkingArea = workArea;
            }
        }

        if (bestWorkingArea is not { } targetWorkArea)
        {
            return new ResolvedWindowPlacement(
                CenterInWorkingArea(defaultSizing.DefaultSize, primaryWorkingArea),
                defaultSizing.MinimumSize,
                IsMaximized: false,
                RestoredFromSaved: false);
        }

        var targetSizing = CalculateMainWindowSizing(deviceDpi, targetWorkArea.Size);
        var width = Math.Clamp(savedBounds.Width, targetSizing.MinimumSize.Width, targetWorkArea.Width);
        var height = Math.Clamp(savedBounds.Height, targetSizing.MinimumSize.Height, targetWorkArea.Height);
        var maxX = targetWorkArea.Right - width;
        var maxY = targetWorkArea.Bottom - height;
        var x = maxX >= targetWorkArea.Left ? Math.Clamp(savedBounds.X, targetWorkArea.Left, maxX) : targetWorkArea.Left;
        var y = maxY >= targetWorkArea.Top ? Math.Clamp(savedBounds.Y, targetWorkArea.Top, maxY) : targetWorkArea.Top;

        return new ResolvedWindowPlacement(
            new Rectangle(x, y, width, height),
            targetSizing.MinimumSize,
            saved.IsMaximized,
            RestoredFromSaved: true);
    }

    internal static WindowPlacement? CaptureWindowPlacement(
        FormWindowState currentState,
        bool isVisible,
        Rectangle currentBounds,
        Rectangle restoreBounds,
        Rectangle trayRestoreBounds,
        FormWindowState trayRestoreState,
        IReadOnlyList<Rectangle> allWorkingAreas)
    {
        Rectangle normalBounds;
        bool isMaximized;

        if (!isVisible || currentState == FormWindowState.Minimized)
        {
            isMaximized = trayRestoreState == FormWindowState.Maximized;
            normalBounds = !trayRestoreBounds.IsEmpty
                ? trayRestoreBounds
                : (!restoreBounds.IsEmpty ? restoreBounds : currentBounds);
        }
        else if (currentState == FormWindowState.Maximized)
        {
            isMaximized = true;
            normalBounds = !restoreBounds.IsEmpty
                ? restoreBounds
                : (!trayRestoreBounds.IsEmpty ? trayRestoreBounds : currentBounds);
        }
        else
        {
            isMaximized = false;
            normalBounds = currentBounds;
        }

        if (normalBounds.Width <= 0 || normalBounds.Height <= 0)
        {
            return null;
        }

        // Guard against persisting off-screen test windows (e.g. (-15000, -15000)) or detached coordinates.
        var intersectsAnyScreen = false;
        foreach (var workArea in allWorkingAreas)
        {
            if (workArea.Width <= 0 || workArea.Height <= 0)
            {
                continue;
            }

            var intersection = Rectangle.Intersect(normalBounds, workArea);
            if (intersection.Width > 0 && intersection.Height > 0)
            {
                intersectsAnyScreen = true;
                break;
            }
        }

        if (!intersectsAnyScreen)
        {
            return null;
        }

        return new WindowPlacement
        {
            X = normalBounds.X,
            Y = normalBounds.Y,
            Width = normalBounds.Width,
            Height = normalBounds.Height,
            IsMaximized = isMaximized
        };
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
