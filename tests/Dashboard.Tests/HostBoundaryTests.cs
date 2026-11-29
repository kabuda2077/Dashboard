using System.Diagnostics;
using System.Text.Json;
using Dashboard.Bridge;
using Dashboard.Core;
using Dashboard.Diagnostics;
using Xunit;

namespace Dashboard.Tests;

public sealed class HostBoundaryTests
{
    [Fact]
    public void CoreManagerCreateStartInfoUsesArgumentListAndHandlesDriveRootConfig()
    {
        var mihomo = CoreManager.CreateStartInfo(CoreKind.Mihomo, @"C:\cores\mihomo.exe", @"D:\config.yaml");
        Assert.False(mihomo.UseShellExecute);
        Assert.True(mihomo.CreateNoWindow);
        Assert.Equal("", mihomo.Arguments);
        Assert.Equal(@"D:\", mihomo.WorkingDirectory);
        Assert.Equal(["-d", @"D:\", "-f", @"D:\config.yaml"], mihomo.ArgumentList);

        var singBox = CoreManager.CreateStartInfo(CoreKind.SingBox, @"C:\cores\sing-box.exe", @"E:\config.json");
        Assert.Equal("", singBox.Arguments);
        Assert.Equal(@"E:\", singBox.WorkingDirectory);
        Assert.Equal(["run", "-D", @"E:\", "-c", @"E:\config.json"], singBox.ArgumentList);
    }

    [Fact]
    public void CoreProcessJobTerminatesAssignedChildProcessOnDispose()
    {
        var systemDir = Environment.SystemDirectory;
        var cmdPath = Path.Combine(systemDir, "cmd.exe");
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(cmdPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        process.StartInfo.ArgumentList.Add("/c");
        process.StartInfo.ArgumentList.Add("ping -n 30 127.0.0.1 >nul");

        Assert.True(process.Start());
        try
        {
            using (var job = new CoreProcessJob())
            {
                job.Add(process);
                Assert.False(process.HasExited);
            }

            Assert.True(process.WaitForExit(5000), "Child process survived after CoreProcessJob was disposed.");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch { }
            }
        }
    }

    [Fact]
    public void HostLoggerWritesMainAndCrashLogsWithIdempotentNewlinePreservingTruncation()
    {
        using var temp = new TempTestDirectory("host-logger");
        var mainLogPath = Path.Combine(temp.Path, "dashboard.log");
        var crashLogPath = Path.Combine(temp.Path, "crash.log");

        var oversizedMessage = new string('A', HostLogger.MaxEntryLength + 400);
        var formatted = HostLogger.FormatEntryForTest("INF", "test", oversizedMessage);
        Assert.EndsWith(Environment.NewLine, formatted, StringComparison.Ordinal);
        var bodyWithoutNewline = formatted[..^Environment.NewLine.Length];
        Assert.Equal(HostLogger.MaxEntryLength, bodyWithoutNewline.Length);
        Assert.Equal(bodyWithoutNewline, HostLogger.Truncate(bodyWithoutNewline));
        Assert.Contains("[INF] [test]", bodyWithoutNewline, StringComparison.Ordinal);

        HostLogger.WriteEntryToFile(mainLogPath, formatted);
        Assert.True(File.Exists(mainLogPath));
        Assert.Equal(formatted, File.ReadAllText(mainLogPath));

        var crashEntry = HostLogger.FormatEntryForTest("CRT", "ui", "boom", new InvalidOperationException("sample failure"));
        HostLogger.WriteEntryToFile(crashLogPath, crashEntry);
        var crashContent = File.ReadAllText(crashLogPath);
        Assert.Contains("[CRT] [ui] boom", crashContent, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException: sample failure", crashContent, StringComparison.Ordinal);
        Assert.EndsWith(Environment.NewLine, crashContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://dashboard.app.invalid/", true)]
    [InlineData("http://dashboard.app.invalid/index.html", true)]
    [InlineData("http://dashboard.app.invalid/index.html#/core", true)]
    [InlineData("https://dashboard.app.invalid/index.html", false)]
    [InlineData("http://dashboard.app.invalid:8080/index.html", false)]
    [InlineData("http://dashboard.app.invalid/other.html", false)]
    [InlineData("http://evil.example/index.html", false)]
    [InlineData("file:///C:/index.html", false)]
    [InlineData("", false)]
    public void WebViewControllerEntryWhitelistAcceptsOnlyVirtualHostEntry(string url, bool expected)
    {
        Assert.Equal(expected, WebViewController.IsTrustedEntryUrl(url));
    }

    [Fact]
    public void WebViewControllerExternalUriContextMenuAndDevToolsPoliciesEnforceBoundaries()
    {
        Assert.True(WebViewController.TryGetExternalHttpUri("https://github.com/kabuda2077/Dashboard", out var ext));
        Assert.Equal("https://github.com/kabuda2077/Dashboard", ext?.AbsoluteUri);
        Assert.False(WebViewController.TryGetExternalHttpUri("http://dashboard.app.invalid/index.html", out _));
        Assert.False(WebViewController.TryGetExternalHttpUri("https://user:pass@github.com/", out _));
        Assert.False(WebViewController.TryGetExternalHttpUri("javascript:alert(1)", out _));
        Assert.False(WebViewController.TryGetExternalHttpUri("file:///C:/Windows/win.ini", out _));

        // Release default disables DevTools unless --enable-devtools is passed; Debug always enables it.
        Assert.False(WebViewController.ResolveDevToolsEnabled(enableDevToolsFlag: false, isDebugBuild: false));
        Assert.True(WebViewController.ResolveDevToolsEnabled(enableDevToolsFlag: true, isDebugBuild: false));
        Assert.True(WebViewController.ResolveDevToolsEnabled(enableDevToolsFlag: false, isDebugBuild: true));

        // Context menu keeps text editing items, drops browser navigation, gates inspectElement on DevTools.
        Assert.True(WebViewController.ShouldKeepContextMenuItem("copy", allowDevTools: false));
        Assert.True(WebViewController.ShouldKeepContextMenuItem("paste", allowDevTools: false));
        Assert.True(WebViewController.ShouldKeepContextMenuItem("selectAll", allowDevTools: false));
        Assert.False(WebViewController.ShouldKeepContextMenuItem("reload", allowDevTools: false));
        Assert.False(WebViewController.ShouldKeepContextMenuItem("back", allowDevTools: false));
        Assert.False(WebViewController.ShouldKeepContextMenuItem("inspectElement", allowDevTools: false));
        Assert.True(WebViewController.ShouldKeepContextMenuItem("inspectElement", allowDevTools: true));
    }

    [Fact]
    public async Task WebBridgeDispatchesCommandsAndReturnsStructuredErrorCodes()
    {
        using var temp = new TempTestDirectory("web-bridge");
        var settings = new SettingsStore(temp.Path);
        using var core = new CoreManager(settings, () => true);
        using var routingProbe = new RoutingProbe(settings, core);
        var posted = new List<string>();
        var windowCommands = new List<(string Command, string? Edge)>();
        var languageSyncs = new List<string>();
        var relaunchCalls = new List<bool>();
        var previousLanguage = HostStrings.Language;

        try
        {
            var bridge = new WebBridge(
                settings,
                core,
                routingProbe,
                isWindowMaximized: () => false,
                isAutoStartUpdating: () => false,
                postJson: posted.Add,
                chooseFile: (_, _) => null,
                openLocation: (_, _) => { },
                windowCommand: (cmd, edge) => windowCommands.Add((cmd, edge)),
                languageChanged: languageSyncs.Add,
                setAutoStart: _ => Task.FromResult<(bool, string?, string?)>((true, null, null)),
                relaunchElevated: startCore =>
                {
                    relaunchCalls.Add(startCore);
                    return Task.FromResult<(bool, string?, string?)>((false, "elevation_cancelled", null));
                });

            await bridge.HandleMessageAsync("""{"id":"1","type":"getState"}""");
            using (var doc = JsonDocument.Parse(posted[^1]))
            {
                Assert.Equal("response", doc.RootElement.GetProperty("type").GetString());
                Assert.Equal("1", doc.RootElement.GetProperty("id").GetString());
                Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("mihomo", doc.RootElement.GetProperty("state").GetProperty("activeCore").GetString());
            }

            await bridge.HandleMessageAsync("""{"id":"2","type":"saveProfile","core":"mihomo","exePath":"C:\\cores\\mihomo.exe","configPath":"C:\\cores\\config.yaml"}""");
            Assert.Equal(@"C:\cores\mihomo.exe", settings.Current.Mihomo.ExePath);
            Assert.Equal(@"C:\cores\config.yaml", settings.Current.Mihomo.ConfigPath);

            await bridge.HandleMessageAsync("""{"id":"3","type":"setOption","option":"closeToTray","value":false}""");
            Assert.False(settings.Current.CloseToTray);

            await bridge.HandleMessageAsync("""{"id":"4","type":"setOption","option":"unsupported","value":true}""");
            using (var doc = JsonDocument.Parse(posted[^1]))
            {
                Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("unknown_option", doc.RootElement.GetProperty("errorCode").GetString());
            }

            await bridge.HandleMessageAsync("""{"id":"5","type":"setOption","option":"closeToTray"}""");
            using (var doc = JsonDocument.Parse(posted[^1]))
            {
                Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("invalid_argument", doc.RootElement.GetProperty("errorCode").GetString());
            }

            await bridge.HandleMessageAsync("""{"id":"6","type":"setLanguage","language":"en-US"}""");
            Assert.Equal("en-US", settings.Current.Language);
            Assert.Contains("en-US", languageSyncs);

            await bridge.HandleMessageAsync("""{"id":"7","type":"windowResize","edge":"right"}""");
            Assert.Contains(("windowResize", "right"), windowCommands);

            await bridge.HandleMessageAsync("""{"id":"8","type":"doesNotExist"}""");
            using (var doc = JsonDocument.Parse(posted[^1]))
            {
                Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("unknown_command", doc.RootElement.GetProperty("errorCode").GetString());
            }

            await bridge.HandleMessageAsync("""{"id":"9","type":"relaunchElevated"}""");
            using (var doc = JsonDocument.Parse(posted[^1]))
            {
                if (Shell.ElevationHandoff.IsRunningAsAdministrator())
                {
                    Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
                    Assert.Empty(relaunchCalls);
                }
                else
                {
                    Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
                    Assert.Equal("elevation_cancelled", doc.RootElement.GetProperty("errorCode").GetString());
                    Assert.Equal([false], relaunchCalls);
                }
            }

            // Invalid JSON is safely ignored without throwing or posting a response.
            var countBefore = posted.Count;
            await bridge.HandleMessageAsync("{not json");
            Assert.Equal(countBefore, posted.Count);
        }
        finally
        {
            HostStrings.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public async Task CoreManagerRequiresElevationOnlyWhenConfiguredTunIsEnabled()
    {
        using var temp = new TempTestDirectory("core-tun-elevation");
        var fakeExe = Path.Combine(temp.Path, "mihomo.exe");
        var configPath = Path.Combine(temp.Path, "config.yaml");
        File.WriteAllText(fakeExe, "");

        var settings = new SettingsStore(temp.Path);
        settings.Update(s => s with
        {
            ActiveCore = "mihomo",
            Mihomo = new CoreProfile(fakeExe, configPath)
        });

        using var core = new CoreManager(settings, isAdministrator: () => false);

        File.WriteAllText(configPath, """
            external-controller: 127.0.0.1:9090
            tun:
              enable: true
            """);
        Assert.True(core.RequiresElevationToStart());
        var elevatedStart = await core.StartAsync();
        Assert.False(elevatedStart.Ok);
        Assert.Equal("elevation_required", elevatedStart.ErrorCode);

        // Update file with TUN disabled; cached parser must observe the change and skip elevation.
        File.WriteAllText(configPath, """
            external-controller: 127.0.0.1:9090
            tun:
              enable: false
            """);
        File.SetLastWriteTimeUtc(configPath, DateTime.UtcNow.AddSeconds(2));
        Assert.False(core.RequiresElevationToStart());
    }
}
