using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;

namespace Dashboard.Tests;

public sealed class MainFormTests : TemporaryDirectoryTest
{
    [Fact]
    public void WebViewAbortIsRecognizedAsRecoverableInitializationFailure()
    {
#pragma warning disable CA2201 // Explicitly tests COMException HRESULT handling for WebView2 abort
        var aborted = new COMException("aborted", unchecked((int)0x80004004));

        Assert.True(MainForm.IsWebViewInitializationAborted(aborted));
        Assert.True(MainForm.IsWebViewInitializationAborted(new InvalidOperationException("wrapped", aborted)));
        Assert.False(MainForm.IsWebViewInitializationAborted(new COMException("failed", unchecked((int)0x80004005))));
#pragma warning restore CA2201
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void DevToolsDecisionHonorsCliFlagAndBuildMode(bool cliEnabled, bool isDebugBuild, bool expected)
    {
        Assert.Equal(expected, MainForm.ShouldEnableDevTools(cliEnabled, isDebugBuild));
    }

    [Fact]
    public void ContextMenuFilterRemovesBrowserItemsAndOrphanSeparatorsWhileKeepingEditingItems()
    {
        var items = new (string Name, bool IsSeparator)[]
        {
            ("back", false),
            ("forward", false),
            ("reload", false),
            ("", true),
            ("undo", false),
            ("cut", false),
            ("copy", false),
            ("paste", false),
            ("selectAll", false),
            ("", true),
            ("saveAs", false),
            ("print", false),
            ("", true),
            ("share", false),
            ("webCapture", false),
            ("createQrCode", false),
            ("viewSource", false),
            ("inspectElement", false)
        };

        var removedProduction = MainForm.FindContextMenuIndicesToRemove(items, allowDevTools: false);
        var keptProduction = Enumerable.Range(0, items.Length)
            .Where(i => !removedProduction.Contains(i))
            .Select(i => items[i].Name)
            .ToArray();

        Assert.Equal(["undo", "cut", "copy", "paste", "selectAll"], keptProduction);

        var removedDevTools = MainForm.FindContextMenuIndicesToRemove(items, allowDevTools: true);
        var keptDevTools = Enumerable.Range(0, items.Length)
            .Where(i => !removedDevTools.Contains(i))
            .Select(i => items[i].IsSeparator ? "---" : items[i].Name)
            .ToArray();

        Assert.Equal(["undo", "cut", "copy", "paste", "selectAll", "---", "inspectElement"], keptDevTools);
    }

    [Fact]
    public void ContextMenuFilterRemovesAllItemsWhenOnlyBrowserItemsAndSeparatorsExist()
    {
        var items = new (string Name, bool IsSeparator)[]
        {
            ("back", false),
            ("reload", false),
            ("", true),
            ("saveAs", false),
            ("print", false),
            ("inspectElement", false)
        };

        var removed = MainForm.FindContextMenuIndicesToRemove(items, allowDevTools: false);
        Assert.Equal(items.Length, removed.Count);
    }

    [Fact]
    [Trait("Category", "WebViewIntegration")]
    public async Task ProductionWebViewDisablesBrowserAcceleratorsAndAppliesDevToolsSettingWhileEditingWorks()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Dashboard.csproj"))) repository = repository.Parent;
        Assert.NotNull(repository);
        var assets = Path.Combine(repository.FullName, "resources", "dashboard");
        var root = TestRoot;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            using var host = new DashboardHost(root, assets, true, () => false);
            using var form = new MainForm(host, WebViewDataMaintenance.PlanForCurrentContent(root, dashboardDirectory: assets));
            form.ShowInTaskbar = false;
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new(-15000, -15000);
            WebView2? View() => form.Controls.OfType<Panel>().SelectMany(panel => panel.Controls.OfType<WebView2>()).SingleOrDefault();
            form.Shown += async (_, _) =>
            {
                try
                {
                    var deadline = DateTime.UtcNow.AddSeconds(25);
                    while (View()?.CoreWebView2 is not { } core || await core.ExecuteScriptAsync("!!document.querySelector('#core-exe')") != "true")
                    {
                        if (DateTime.UtcNow > deadline) throw new TimeoutException("WebView did not initialize.");
                        await Task.Delay(25);
                    }

                    var settings = View()!.CoreWebView2.Settings;
                    Assert.Equal(MainForm.ShouldEnableDevTools(false), settings.AreDevToolsEnabled);
                    Assert.True(settings.AreDefaultContextMenusEnabled);
                    Assert.False(settings.AreBrowserAcceleratorKeysEnabled);
                    Assert.False(settings.IsStatusBarEnabled);

                    // Verify editing shortcuts (selectAll / undo) remain functional inside input fields via CDP even when browser accelerators are disabled.
                    var coreView = View()!.CoreWebView2;
                    await coreView.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", "{\"enabled\":true}");
                    await coreView.ExecuteScriptAsync("(() => { const el = document.querySelector('#core-exe'); el.focus(); el.value = 'initial'; el.dispatchEvent(new Event('input', {bubbles:true})); return true; })()");
                    await coreView.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", "{\"type\":\"keyDown\",\"modifiers\":2,\"key\":\"a\",\"code\":\"KeyA\",\"windowsVirtualKeyCode\":65}");
                    await coreView.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", "{\"type\":\"keyUp\",\"modifiers\":2,\"key\":\"a\",\"code\":\"KeyA\",\"windowsVirtualKeyCode\":65}");
                    var selected = await coreView.ExecuteScriptAsync("(() => { const el = document.querySelector('#core-exe'); return el.selectionStart === 0 && el.selectionEnd === el.value.length; })()");
                    Assert.Equal("true", selected);

                    await host.ShutdownAsync();
                    await TestBrowser.DisposeAsync(form);
                    done.TrySetResult();
                }
                catch (Exception error) { done.TrySetException(error); }
                finally
                {
                    try { await host.ShutdownAsync(); await TestBrowser.DisposeAsync(form); }
                    catch (Exception error) { done.TrySetException(error); }
                    finally { form.CloseForApplicationExit(); }
                }
            };
            using var watchdog = new System.Windows.Forms.Timer { Interval = 40000 };
            watchdog.Tick += (_, _) => { done.TrySetException(new TimeoutException("WebView settings test watchdog.")); form.CloseForApplicationExit(); };
            watchdog.Start();
            Application.Run(form);
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await done.Task.WaitAsync(TimeSpan.FromSeconds(45)); }
        finally { Assert.True(thread.Join(TimeSpan.FromSeconds(30))); }
    }
}
