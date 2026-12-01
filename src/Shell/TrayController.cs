using Microsoft.Win32;

namespace Dashboard.Shell;

internal sealed class TrayController : IDisposable
{
    private readonly Action _onShowWindow;
    private readonly Func<Task> _onStartCore;
    private readonly Func<Task> _onRestartCore;
    private readonly Func<Task> _onStopCore;
    private readonly Action _onExit;
    private readonly Action<Action> _dispatchToUi;
    private readonly Func<bool> _usesLightTaskbar;
    private readonly Func<bool> _usesLightAppTheme;
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _darkTaskbarIcon;
    private readonly Icon _lightTaskbarIcon;

    private TrayMenuForm? _menuForm;
    private DateTime _lastLeftClickAt = DateTime.MinValue;
    private bool _coreRunning;
    private bool? _appDarkTheme;
    private bool _disposed;

    public TrayController(
        Action onShowWindow,
        Func<Task> onStartCore,
        Func<Task> onRestartCore,
        Func<Task> onStopCore,
        Action onExit,
        Action<Action> dispatchToUi,
        Func<bool>? usesLightTaskbar = null,
        Func<bool>? usesLightAppTheme = null)
    {
        _onShowWindow = onShowWindow;
        _onStartCore = onStartCore;
        _onRestartCore = onRestartCore;
        _onStopCore = onStopCore;
        _onExit = onExit;
        _dispatchToUi = dispatchToUi;
        _usesLightTaskbar = usesLightTaskbar ?? SystemUsesLightTheme;
        _usesLightAppTheme = usesLightAppTheme ?? AppsUseLightTheme;

        _darkTaskbarIcon = LoadIcon("tray.ico");
        _lightTaskbarIcon = LoadIcon("tray-light.ico", fallback: _darkTaskbarIcon);

        _notifyIcon = new NotifyIcon
        {
            Visible = true
        };

        _notifyIcon.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                var now = DateTime.UtcNow;
                if ((now - _lastLeftClickAt).TotalMilliseconds < 250) return;
                _lastLeftClickAt = now;
                _onShowWindow();
            }
            else if (e.Button == MouseButtons.Right)
            {
                ShowMenu(Cursor.Position);
            }
        };

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        RefreshTheme();
        RefreshText();
    }

    public void RefreshText()
    {
        if (_disposed) return;
        _notifyIcon.Text = _coreRunning ? HostStrings.TrayTooltipRunning : HostStrings.TrayTooltipStopped;
    }

    public void UpdateCoreState(bool coreRunning)
    {
        _coreRunning = coreRunning;
        RefreshText();
    }

    public void SetAppTheme(bool isDark)
    {
        _appDarkTheme = isDark;
    }

    internal bool ResolveMenuDarkTheme() => _appDarkTheme ?? !_usesLightAppTheme();

    public void ShowBalloon(string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        if (_disposed || string.IsNullOrWhiteSpace(message)) return;
        _notifyIcon.ShowBalloonTip(2000, "Dashboard", message, icon);
    }

    public void Hide()
    {
        if (_disposed) return;
        _menuForm?.Close();
        _notifyIcon.Visible = false;
    }

    private void ShowMenu(Point cursor)
    {
        if (_disposed) return;
        _menuForm?.Close();

        var items = new TrayMenuItem[]
        {
            new(HostStrings.TrayShowWindow, _onShowWindow, Icon: TrayMenuIcon.ShowWindow),
            new(HostStrings.TrayRestartCore, () => _ = _onRestartCore(), Enabled: _coreRunning, Icon: TrayMenuIcon.Restart),
            _coreRunning
                ? new(HostStrings.TrayStopCore, () => _ = _onStopCore(), Icon: TrayMenuIcon.Stop, IsDanger: true)
                : new(HostStrings.TrayStartCore, () => _ = _onStartCore(), Icon: TrayMenuIcon.Start),
            TrayMenuItem.Separator(),
            new(HostStrings.TrayExit, _onExit, Icon: TrayMenuIcon.Exit, IsDanger: true)
        };

        var darkMenu = ResolveMenuDarkTheme();
        var menu = new TrayMenuForm(items, darkMenu);
        menu.FormClosed += (sender, _) =>
        {
            if (ReferenceEquals(sender, _menuForm))
            {
                menu.Dispose();
                _menuForm = null;
            }
        };

        _menuForm = menu;
        menu.ShowNear(cursor);
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        _dispatchToUi(RefreshTheme);
    }

    private void RefreshTheme()
    {
        if (_disposed) return;
        var nextIcon = _usesLightTaskbar() ? _lightTaskbarIcon : _darkTaskbarIcon;
        if (!ReferenceEquals(_notifyIcon.Icon, nextIcon))
        {
            _notifyIcon.Icon = nextIcon;
        }
    }

    private static bool SystemUsesLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is int value && value != 0;
    }

    private static bool AppsUseLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
    }

    private static Icon LoadIcon(string fileName, Icon? fallback = null)
    {
        var path = Path.Combine(AppSettings.ResourcesDirectory, fileName);
        if (File.Exists(path)) return new Icon(path);
        if (fallback is not null) return (Icon)fallback.Clone();

        var appIconPath = Path.Combine(AppSettings.ResourcesDirectory, "app.ico");
        return File.Exists(appIconPath) ? new Icon(appIconPath) : (Icon)SystemIcons.Application.Clone();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _menuForm?.Close();
        _menuForm?.Dispose();
        _menuForm = null;
        _notifyIcon.Visible = false;
        _notifyIcon.Icon = null;
        _notifyIcon.Dispose();
        _darkTaskbarIcon.Dispose();
        _lightTaskbarIcon.Dispose();
    }
}
