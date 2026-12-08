using System.Text.Json;
using System.Windows.Forms;
using Dashboard.Bridge;
using Dashboard.Core;
using Dashboard.Shell;
using Xunit;

namespace Dashboard.Tests;

public sealed class WebViewSmokeTests
{
    [Fact]
    [Trait("Category", "WebViewIntegration")]
    public void MainFormLoadsVirtualHostRendersCorePageAndRoundTripsBridgeCleanly()
    {
        using var temp = new TempTestDirectory("webview-smoke");
        var dashboardDir = Path.Combine(TempTestDirectory.RepoRoot, "resources", "dashboard");
        Assert.True(File.Exists(Path.Combine(dashboardDir, "index.html")), "Built dashboard UI is required before running WebView smoke test.");

        var webViewDataDir = Path.Combine(temp.Path, "webview");
        Exception? threadFailure = null;

        var staThread = new Thread(() =>
        {
            try
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                var settings = new SettingsStore(temp.Path);
                // Keep close behavior clean and prevent autostart / core launch side effects.
                settings.Update(s => s with
                {
                    AutoStart = false,
                    StartCoreOnLaunch = false,
                    CloseToTray = false,
                    Language = "en-US"
                });

                using var core = new CoreManager(settings, () => true);
                var options = new LaunchOptions(
                    DiagnosticLog: false,
                    EnableDevTools: false,
                    StartMinimized: false,
                    StartCore: false,
                    ElevatedRestart: false,
                    ManageAutostartOperation: null,
                    ExpectedUserSid: null,
                    ElevationHandoffPipe: null);

                var trayReleaseDelay = TimeSpan.FromSeconds(2);
                using var form = new MainForm(
                    settings,
                    core,
                    options,
                    webViewUserDataDirectory: webViewDataDir,
                    dashboardDirectory: dashboardDir,
                    trayWebViewReleaseDelay: trayReleaseDelay);

                // Keep off-screen and invisible in taskbar so smoke verification does not steal user focus.
                form.ShowInTaskbar = false;
                form.Opacity = 0;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new System.Drawing.Point(-20000, -20000);

                var readyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var reinitReadyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var readyCount = 0;
                form.WebViewReadyForTest += (_, _) =>
                {
                    if (Interlocked.Increment(ref readyCount) == 1)
                    {
                        readyTcs.TrySetResult();
                    }
                    else
                    {
                        reinitReadyTcs.TrySetResult();
                    }
                };

                form.Shown += async (_, _) =>
                {
                    try
                    {
                        await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(25));
                        await WaitUntilAsync(() => !form.IsSplashVisibleForTest, TimeSpan.FromSeconds(5), "Startup splash overlay did not hide after initial load.");

                        var controller = form.WebViewControllerForTest;
                        var domProbe = await WaitForConditionAsync(
                            controller,
                            """
                            (() => {
                              const core = document.querySelector('.desktop-core-page');
                              const windowButtons = document.querySelectorAll('.desktop-window-controls .desktop-window-btn').length;
                              const networkCard = document.querySelector('.network-card');
                              return {
                                href: location.href,
                                origin: location.origin,
                                hasCorePage: Boolean(core),
                                hasNetworkCard: Boolean(networkCard),
                                windowButtons
                              };
                            })()
                            """,
                            root =>
                                root.GetProperty("hasCorePage").GetBoolean()
                                && root.GetProperty("hasNetworkCard").GetBoolean()
                                && root.GetProperty("windowButtons").GetInt32() == 3,
                            TimeSpan.FromSeconds(15));

                        Assert.Equal($"http://{WebViewController.VirtualHostName}", domProbe.GetProperty("origin").GetString());
                        Assert.StartsWith(WebViewController.EntryUri.AbsoluteUri, domProbe.GetProperty("href").GetString(), StringComparison.Ordinal);
                        Assert.True(domProbe.GetProperty("hasCorePage").GetBoolean());
                        Assert.True(domProbe.GetProperty("hasNetworkCard").GetBoolean());
                        Assert.Equal(3, domProbe.GetProperty("windowButtons").GetInt32());

                        // Verify two-way host bridge round-trip from inside WebView2.
                        await controller.ExecuteScriptAsync("""
                            (() => {
                              window.__smokeBridgeResult = null;
                              const reqId = 'smoke-get-state';
                              const listener = (event) => {
                                const msg = typeof event.data === 'string' ? JSON.parse(event.data) : event.data;
                                if (msg && msg.type === 'response' && msg.id === reqId) {
                                  window.chrome.webview.removeEventListener('message', listener);
                                  window.__smokeBridgeResult = msg;
                                }
                              };
                              window.chrome.webview.addEventListener('message', listener);
                              window.chrome.webview.postMessage({ id: reqId, type: 'getState' });
                            })();
                            """);

                        var bridgeProbe = await WaitForConditionAsync(
                            controller,
                            "window.__smokeBridgeResult",
                            root => root.ValueKind == JsonValueKind.Object && root.TryGetProperty("ok", out _),
                            TimeSpan.FromSeconds(10));

                        Assert.True(bridgeProbe.GetProperty("ok").GetBoolean());
                        Assert.Equal("mihomo", bridgeProbe.GetProperty("state").GetProperty("activeCore").GetString());
                        Assert.Equal("stopped", bridgeProbe.GetProperty("state").GetProperty("coreStatus").GetString());

                        // Verify minimizing to taskbar suspends WebView2 without releasing it after the tray delay.
                        form.WindowState = FormWindowState.Minimized;
                        await WaitUntilAsync(() => controller.IsSuspended, TimeSpan.FromSeconds(5), "WebView2 did not suspend on minimize.");
                        await Task.Delay(trayReleaseDelay + TimeSpan.FromMilliseconds(400));
                        Assert.True(controller.IsInitialized);
                        Assert.True(controller.IsSuspended);

                        form.WindowState = FormWindowState.Normal;
                        await WaitUntilAsync(() => !controller.IsSuspended, TimeSpan.FromSeconds(5), "WebView2 did not resume after restore from minimize.");

                        // Verify close-to-tray suspends cleanly, cancels release when reopened before timeout, and keeps HWND.
                        var handleBefore = form.Handle;
                        settings.Update(s => s with { CloseToTray = true });

                        await controller.ExecuteScriptAsync("""
                            window.chrome.webview.postMessage({ id: 'smoke-close', type: 'windowClose' });
                            """);

                        await WaitUntilAsync(() => !form.Visible, TimeSpan.FromSeconds(5), "MainForm did not hide to tray on windowClose.");
                        await WaitUntilAsync(() => controller.IsSuspended, TimeSpan.FromSeconds(5), "WebView2 did not suspend on close-to-tray.");
                        Assert.False(form.Visible);
                        Assert.False(form.IsDisposed);
                        Assert.Equal(handleBefore, form.Handle);

                        form.ShowFromTray();
                        await WaitUntilAsync(() => form.Visible && !controller.IsSuspended, TimeSpan.FromSeconds(5), "MainForm did not restore from tray.");
                        Assert.True(form.Visible);
                        Assert.True(controller.IsInitialized);
                        Assert.Equal(handleBefore, form.Handle);

                        await controller.ExecuteScriptAsync("""
                            (() => {
                              window.__smokeBridgeAfterRestore = null;
                              const reqId = 'smoke-get-state-after-restore';
                              const listener = (event) => {
                                const msg = typeof event.data === 'string' ? JSON.parse(event.data) : event.data;
                                if (msg && msg.type === 'response' && msg.id === reqId) {
                                  window.chrome.webview.removeEventListener('message', listener);
                                  window.__smokeBridgeAfterRestore = msg;
                                }
                              };
                              window.chrome.webview.addEventListener('message', listener);
                              window.chrome.webview.postMessage({ id: reqId, type: 'getState' });
                            })();
                            """);

                        var restoredBridge = await WaitForConditionAsync(
                            controller,
                            "window.__smokeBridgeAfterRestore",
                            root => root.ValueKind == JsonValueKind.Object && root.TryGetProperty("ok", out _),
                            TimeSpan.FromSeconds(10));
                        Assert.True(restoredBridge.GetProperty("ok").GetBoolean());

                        // Verify staying hidden in tray past the idle timeout releases WebView2 and ShowFromTray recreates it cleanly.
                        await controller.ExecuteScriptAsync("""
                            window.chrome.webview.postMessage({ id: 'smoke-close-release', type: 'windowClose' });
                            """);

                        await WaitUntilAsync(() => !form.Visible, TimeSpan.FromSeconds(5), "MainForm did not hide to tray for release test.");
                        await WaitUntilAsync(
                            () => !controller.IsInitialized,
                            trayReleaseDelay + TimeSpan.FromSeconds(5),
                            "WebView2 was not released after tray idle timeout.");
                        Assert.False(controller.IsInitialized);
                        Assert.False(controller.IsSuspended);

                        form.ShowFromTray();
                        Assert.True(form.Visible);
                        Assert.True(form.IsSplashVisibleForTest);
                        await reinitReadyTcs.Task.WaitAsync(TimeSpan.FromSeconds(25));
                        await WaitUntilAsync(() => !form.IsSplashVisibleForTest, TimeSpan.FromSeconds(5), "Splash overlay did not hide after WebView2 rebuild.");
                        Assert.True(form.Visible);
                        Assert.True(controller.IsInitialized);

                        var rebuiltDom = await WaitForConditionAsync(
                            controller,
                            "({ hasCorePage: Boolean(document.querySelector('.desktop-core-page')) })",
                            root => root.GetProperty("hasCorePage").GetBoolean(),
                            TimeSpan.FromSeconds(5));
                        Assert.True(rebuiltDom.GetProperty("hasCorePage").GetBoolean());

                        await controller.ExecuteScriptAsync("""
                            (() => {
                              window.__smokeBridgeAfterReinit = null;
                              const reqId = 'smoke-get-state-after-reinit';
                              const listener = (event) => {
                                const msg = typeof event.data === 'string' ? JSON.parse(event.data) : event.data;
                                if (msg && msg.type === 'response' && msg.id === reqId) {
                                  window.chrome.webview.removeEventListener('message', listener);
                                  window.__smokeBridgeAfterReinit = msg;
                                }
                              };
                              window.chrome.webview.addEventListener('message', listener);
                              window.chrome.webview.postMessage({ id: reqId, type: 'getState' });
                            })();
                            """);

                        var reinitBridge = await WaitForConditionAsync(
                            controller,
                            "window.__smokeBridgeAfterReinit",
                            root => root.ValueKind == JsonValueKind.Object && root.TryGetProperty("ok", out _),
                            TimeSpan.FromSeconds(10));
                        Assert.True(reinitBridge.GetProperty("ok").GetBoolean());
                        Assert.Equal("mihomo", reinitBridge.GetProperty("state").GetProperty("activeCore").GetString());
                    }
                    catch (Exception ex)
                    {
                        threadFailure = ex;
                    }
                    finally
                    {
                        form.RequestExitForTest();
                    }
                };

                Application.Run(form);
            }
            catch (Exception ex)
            {
                threadFailure = ex;
            }
        });

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        Assert.True(staThread.Join(TimeSpan.FromSeconds(60)), "WebView2 smoke test did not exit cleanly within 60 seconds.");

        if (threadFailure is not null)
        {
            throw new InvalidOperationException("WebView2 smoke test failed on UI thread.", threadFailure);
        }
    }

    private static async Task<JsonElement> WaitForConditionAsync(
        WebViewController controller,
        string script,
        Func<JsonElement, bool> predicate,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        JsonElement lastValue = default;

        while (DateTime.UtcNow < deadline)
        {
            var raw = await controller.ExecuteScriptAsync(script);
            if (!string.IsNullOrWhiteSpace(raw) && raw != "null")
            {
                using var doc = JsonDocument.Parse(raw);
                lastValue = doc.RootElement.Clone();
                if (predicate(lastValue))
                {
                    return lastValue;
                }
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"Timed out waiting for WebView2 condition. Last value: {lastValue}");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string failureMessage)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(50);
        }

        if (!condition())
        {
            throw new TimeoutException(failureMessage);
        }
    }
}
