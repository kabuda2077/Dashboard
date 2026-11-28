using System.Diagnostics;
using System.Runtime.InteropServices;
using Dashboard.Bridge;
using Dashboard.Core;
using Dashboard.Diagnostics;

namespace Dashboard.Shell;

internal sealed partial class MainForm : Form
{
    private const int WmNcCalcSize = 0x0083;
    private const int WmNcHitTest = 0x0084;
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtClient = 1;
    private const int HtCaption = 2;
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottom = 15;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;

    private const int CsDropShadow = 0x00020000;
    private const int WsCaption = 0x00C00000;
    private const int WsThickFrame = 0x00040000;
    private const int WsSysMenu = 0x00080000;
    private const int WsMinimizeBox = 0x00020000;
    private const int WsMaximizeBox = 0x00010000;

    private const int DwmwaNcRenderingPolicy = 2;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmncrpEnabled = 2;
    private const int DwmwcpDoNotRound = 1;
    private const int DwmwcpRound = 2;

    private const int ResizeBorderThickness = 6;
    private const int MaximizedContentPadding = 8;

    private readonly SettingsStore _settings;
    private readonly CoreManager _core;
    private readonly Panel _contentPanel;
    private readonly WebBridge _bridge;
    private readonly WebViewController _webView;
    private readonly TrayController _tray;
    private readonly Icon _appIcon;

    private bool _allowClose;
    private bool _hiddenToTray;
    private bool _initialized;
    private FormWindowState _restoreWindowState = FormWindowState.Normal;
    private Panel? _failurePanel;

    public MainForm(SettingsStore settings, CoreManager core, bool enableDevTools)
    {
        _settings = settings;
        _core = core;

        Text = "Dashboard";
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Color.FromArgb(244, 244, 245);
        MinimumSize = new Size(920, 620);
        Size = new Size(1240, 820);
        StartPosition = FormStartPosition.CenterScreen;
        _appIcon = LoadAppIcon();
        Icon = _appIcon;

        _contentPanel = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        Controls.Add(_contentPanel);

        _bridge = new WebBridge(
            _settings,
            _core,
            () => WindowState == FormWindowState.Maximized,
            json => RunOnUi(() => _webView?.PostJson(json)),
            ChooseCoreFile,
            OpenPathLocation,
            HandleWindowCommand,
            _ => RunOnUi(() => _tray?.RefreshText()));

        _webView = new WebViewController(
            _contentPanel,
            enableDevTools,
            _bridge.HandleMessageAsync,
            () => RunOnUi(() =>
            {
                HideFailurePanel();
                _bridge.PushState();
            }),
            message => RunOnUi(() => ShowFailurePanel(message)));

        _tray = new TrayController(
            ShowFromTray,
            () => _core.RestartAsync(),
            () => _core.StopAsync(),
            RequestExit);

        _core.StateChanged += OnCoreStateChanged;
        _core.LogAppended += OnCoreLogAppended;
        _tray.UpdateCoreState(_core.IsRunning);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= CsDropShadow;
            cp.Style |= WsCaption | WsThickFrame | WsSysMenu | WsMinimizeBox | WsMaximizeBox;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateMaximizedBounds();
        ApplyWindowChrome();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_initialized) return;
        _initialized = true;

        await _webView.InitializeAsync();
        if (_settings.Current.StartCoreOnLaunch)
        {
            _ = _core.StartAsync();
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        ApplyWindowChrome();
        if (WindowState != FormWindowState.Minimized)
        {
            _restoreWindowState = WindowState;
            _webView.Resume();
            _bridge.PushWindowState(WindowState == FormWindowState.Maximized);
        }
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        if (IsHandleCreated) UpdateMaximizedBounds();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose
            && _settings.Current.CloseToTray
            && e.CloseReason is CloseReason.UserClosing or CloseReason.None)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        base.OnFormClosing(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmNcCalcSize && m.WParam != IntPtr.Zero)
        {
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == WmNcHitTest)
        {
            var point = PointToClient(ScreenPointFromLParam(m.LParam));
            m.Result = HitTestClientPoint(point);
            return;
        }

        base.WndProc(ref m);
    }

    public void ShowFromTray()
    {
        RunOnUi(() =>
        {
            _hiddenToTray = false;
            ShowInTaskbar = true;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = _restoreWindowState == FormWindowState.Maximized
                    ? FormWindowState.Maximized
                    : FormWindowState.Normal;
            }

            _webView.Resume();
            Activate();
            BringToFront();
            _bridge.PushState();
        });
    }

    private void HideToTray()
    {
        if (_hiddenToTray) return;
        _hiddenToTray = true;
        if (WindowState != FormWindowState.Minimized)
        {
            _restoreWindowState = WindowState;
        }

        Hide();
        ShowInTaskbar = false;
        _ = _webView.SuspendAsync();
    }

    private void RequestExit()
    {
        RunOnUi(() =>
        {
            _allowClose = true;
            Close();
        });
    }

    private void HandleWindowCommand(string command, string? edge)
    {
        RunOnUi(() =>
        {
            switch (command)
            {
                case "windowDrag":
                    if (IsHandleCreated)
                    {
                        ReleaseCapture();
                        _ = SendMessageW(Handle, WmNcLButtonDown, new IntPtr(HtCaption), IntPtr.Zero);
                    }
                    break;
                case "windowResize":
                    BeginResize(edge);
                    break;
                case "windowMinimize":
                    WindowState = FormWindowState.Minimized;
                    break;
                case "windowToggleMaximize":
                    if (WindowState == FormWindowState.Maximized)
                    {
                        WindowState = FormWindowState.Normal;
                    }
                    else
                    {
                        UpdateMaximizedBounds();
                        WindowState = FormWindowState.Maximized;
                    }
                    break;
                case "windowClose":
                    Close();
                    break;
            }
        });
    }

    private void BeginResize(string? edge)
    {
        if (!IsHandleCreated || WindowState == FormWindowState.Maximized) return;
        var hit = edge switch
        {
            "left" => HtLeft,
            "right" => HtRight,
            "top" => HtTop,
            "bottom" => HtBottom,
            "topLeft" => HtTopLeft,
            "topRight" => HtTopRight,
            "bottomLeft" => HtBottomLeft,
            "bottomRight" => HtBottomRight,
            _ => HtClient
        };

        if (hit == HtClient) return;
        ReleaseCapture();
        _ = SendMessageW(Handle, WmNcLButtonDown, new IntPtr(hit), IntPtr.Zero);
    }

    private string? ChooseCoreFile(CoreKind kind, bool isConfig)
    {
        using var dialog = new OpenFileDialog
        {
            Title = isConfig
                ? HostStrings.ChooseConfigTitle
                : HostStrings.ChooseCoreTitle(AppSettings.WireCoreKind(kind)),
            Filter = isConfig
                ? (kind == CoreKind.SingBox ? HostStrings.JsonFilter : HostStrings.YamlFilter)
                : HostStrings.ExeFilter
        };

        var current = _settings.Current.GetProfile(kind);
        var existing = isConfig ? current.ConfigPath : current.ExePath;
        if (!string.IsNullOrWhiteSpace(existing))
        {
            var dir = Path.GetDirectoryName(existing);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                dialog.InitialDirectory = dir;
            }
        }

        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    }

    private void OpenPathLocation(CoreKind kind, bool isConfig)
    {
        var profile = _settings.Current.GetProfile(kind);
        var path = isConfig ? profile.ConfigPath : profile.ExePath;
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var fullPath = Path.GetFullPath(path);
            if (File.Exists(fullPath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"") { UseShellExecute = true });
                return;
            }

            var dir = Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            HostLogger.Warn("shell", $"Failed to open path location: {ex.Message}");
        }
    }

    private void OnCoreStateChanged(object? sender, EventArgs e)
    {
        RunOnUi(() =>
        {
            _tray.UpdateCoreState(_core.IsRunning);
            if (!_hiddenToTray)
            {
                _bridge.PushState();
            }
        });
    }

    private void OnCoreLogAppended(object? sender, string chunk)
    {
        RunOnUi(() =>
        {
            if (!_hiddenToTray)
            {
                _bridge.PushLogAppend(chunk);
            }
        });
    }

    private void ShowFailurePanel(string detail)
    {
        if (_failurePanel is null)
        {
            _failurePanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24) };
            var retry = new Button { Text = HostStrings.RetryButtonText, AutoSize = true, Dock = DockStyle.Top };
            retry.Click += async (_, _) => await _webView.InitializeAsync();
            var label = new Label
            {
                Text = $"{HostStrings.DashboardLoadFailedText}\n\n{detail}",
                AutoSize = true,
                Dock = DockStyle.Top,
                Padding = new Padding(0, 0, 0, 12)
            };
            _failurePanel.Controls.Add(retry);
            _failurePanel.Controls.Add(label);
            _contentPanel.Controls.Add(_failurePanel);
        }

        _failurePanel.Show();
        _failurePanel.BringToFront();
    }

    private void HideFailurePanel() => _failurePanel?.Hide();

    private void UpdateMaximizedBounds()
    {
        MaximizedBounds = Screen.FromHandle(Handle).WorkingArea;
    }

    private unsafe void ApplyWindowChrome()
    {
        if (!IsHandleCreated) return;

        var rendering = DwmncrpEnabled;
        _ = DwmSetWindowAttribute(Handle, DwmwaNcRenderingPolicy, &rendering, sizeof(int));

        var corner = WindowState == FormWindowState.Maximized ? DwmwcpDoNotRound : DwmwcpRound;
        _ = DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, &corner, sizeof(int));

        var margins = WindowState == FormWindowState.Maximized
            ? default(DwmMargins)
            : new DwmMargins { Left = 1, Right = 1, Top = 1, Bottom = 1 };
        _ = DwmExtendFrameIntoClientArea(Handle, &margins);

        _contentPanel.Padding = WindowState == FormWindowState.Maximized
            ? new Padding(MaximizedContentPadding)
            : Padding.Empty;
    }

    private IntPtr HitTestClientPoint(Point point)
    {
        if (WindowState != FormWindowState.Maximized)
        {
            var left = point.X >= 0 && point.X < ResizeBorderThickness;
            var right = point.X <= ClientSize.Width && point.X >= ClientSize.Width - ResizeBorderThickness;
            var top = point.Y >= 0 && point.Y < ResizeBorderThickness;
            var bottom = point.Y <= ClientSize.Height && point.Y >= ClientSize.Height - ResizeBorderThickness;

            if (top && left) return HtTopLeft;
            if (top && right) return HtTopRight;
            if (bottom && left) return HtBottomLeft;
            if (bottom && right) return HtBottomRight;
            if (left) return HtLeft;
            if (right) return HtRight;
            if (top) return HtTop;
            if (bottom) return HtBottom;
        }

        return HtClient;
    }

    private static Point ScreenPointFromLParam(IntPtr lParam)
    {
        var value = lParam.ToInt64();
        return new Point(unchecked((short)(value & 0xffff)), unchecked((short)((value >> 16) & 0xffff)));
    }

    private void RunOnUi(Action action)
    {
        if (IsDisposed || Disposing) return;
        if (!InvokeRequired)
        {
            action();
            return;
        }

        try
        {
            if (IsHandleCreated) BeginInvoke(action);
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private static Icon LoadAppIcon()
    {
        var path = Path.Combine(AppSettings.ResourcesDirectory, "app.ico");
        return File.Exists(path) ? new Icon(path) : SystemIcons.Application;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _core.StateChanged -= OnCoreStateChanged;
            _core.LogAppended -= OnCoreLogAppended;
            _webView.Dispose();
            _tray.Dispose();
            _appIcon.Dispose();
        }

        base.Dispose(disposing);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DwmMargins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReleaseCapture();

    [LibraryImport("user32.dll")]
    private static partial IntPtr SendMessageW(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("dwmapi.dll")]
    private static unsafe partial int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, int* pvAttribute, int cbAttribute);

    [LibraryImport("dwmapi.dll")]
    private static unsafe partial int DwmExtendFrameIntoClientArea(IntPtr hwnd, DwmMargins* pMarInset);
}
