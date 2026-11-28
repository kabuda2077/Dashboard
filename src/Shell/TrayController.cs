namespace Dashboard.Shell;

internal sealed class TrayController : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _showItem;
    private readonly ToolStripMenuItem _restartItem;
    private readonly ToolStripMenuItem _stopItem;
    private readonly ToolStripMenuItem _exitItem;
    private readonly Icon _trayIcon;
    private bool _disposed;

    public TrayController(
        Action onShowWindow,
        Func<Task> onRestartCore,
        Func<Task> onStopCore,
        Action onExit)
    {
        _trayIcon = LoadTrayIcon();
        _menu = new ContextMenuStrip();

        _showItem = new ToolStripMenuItem();
        _showItem.Click += (_, _) => onShowWindow();

        _restartItem = new ToolStripMenuItem();
        _restartItem.Click += async (_, _) => await onRestartCore();

        _stopItem = new ToolStripMenuItem();
        _stopItem.Click += async (_, _) => await onStopCore();

        _exitItem = new ToolStripMenuItem();
        _exitItem.Click += (_, _) => onExit();

        _menu.Items.AddRange([_showItem, new ToolStripSeparator(), _restartItem, _stopItem, new ToolStripSeparator(), _exitItem]);

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "Dashboard",
            ContextMenuStrip = _menu,
            Visible = true
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                onShowWindow();
            }
        };

        RefreshText();
    }

    public void RefreshText()
    {
        _showItem.Text = HostStrings.TrayShowWindow;
        _restartItem.Text = HostStrings.TrayRestartCore;
        _stopItem.Text = HostStrings.TrayStopCore;
        _exitItem.Text = HostStrings.TrayExit;
    }

    public void UpdateCoreState(bool coreRunning)
    {
        _stopItem.Enabled = coreRunning;
    }

    private static Icon LoadTrayIcon()
    {
        var path = Path.Combine(AppSettings.ResourcesDirectory, "tray.ico");
        if (File.Exists(path))
        {
            return new Icon(path);
        }

        var fallback = Path.Combine(AppSettings.ResourcesDirectory, "app.ico");
        return File.Exists(fallback) ? new Icon(fallback) : SystemIcons.Application;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _trayIcon.Dispose();
    }
}
