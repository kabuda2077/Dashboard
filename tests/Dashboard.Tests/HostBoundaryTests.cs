using System.Diagnostics;
using System.Net;
using System.Text;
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
                Assert.Contains(process.Id, job.QueryProcessIds());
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

    [Fact]
    public async Task CoreManagerWaitForTunReadyPollsUntilEnabledAndRespectsGraceTimeout()
    {
        Assert.True(CoreManager.ParseTunEnabledField("""{"tun":{"enable":true,"stack":"gVisor"}}"""));
        Assert.False(CoreManager.ParseTunEnabledField("""{"tun":{"enable":false}}"""));
        Assert.Null(CoreManager.ParseTunEnabledField("""{"mixed-port":7890}"""));
        Assert.Null(CoreManager.ParseTunEnabledField("not-json"));

        var attempts = 0;
        string? observedAuth = null;
        using (var client = new HttpClient(new StubHttpHandler(req =>
        {
            observedAuth = req.Headers.Authorization?.ToString();
            var enabled = Interlocked.Increment(ref attempts) >= 3;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    enabled ? """{"tun":{"enable":true}}""" : """{"tun":{"enable":false}}""",
                    Encoding.UTF8,
                    "application/json")
            };
        })))
        {
            var ready = await CoreManager.WaitForTunReadyAsync(
                client,
                "http://127.0.0.1:9090",
                "s3cr3t",
                isProcessExited: () => false,
                graceTimeout: TimeSpan.FromSeconds(2),
                pollDelay: TimeSpan.FromMilliseconds(10),
                CancellationToken.None);

            Assert.True(ready);
            Assert.Equal(3, attempts);
            Assert.Equal("Bearer s3cr3t", observedAuth);
        }

        using (var client = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"tun":{"enable":false}}""", Encoding.UTF8, "application/json")
        })))
        {
            var ready = await CoreManager.WaitForTunReadyAsync(
                client,
                "http://127.0.0.1:9090",
                "",
                isProcessExited: () => false,
                graceTimeout: TimeSpan.FromMilliseconds(60),
                pollDelay: TimeSpan.FromMilliseconds(15),
                CancellationToken.None);

            Assert.False(ready);
        }
    }

    [Fact]
    public void CoreUpdateSourceIdentifiesOfficialAndManualDistributions()
    {
        var mihomoStable = CoreUpdateSource.Resolve("Mihomo Meta v1.19.12 windows amd64 with go1.24", CoreKind.Mihomo);
        Assert.Equal(CoreUpdateMode.Automatic, mihomoStable.Mode);
        Assert.Equal("https://github.com/MetaCubeX/mihomo/releases", mihomoStable.ReleaseUrl);

        var mihomoAlpha = CoreUpdateSource.Resolve("Mihomo Meta alpha-1a2b3c4d windows amd64", CoreKind.Mihomo);
        Assert.Equal(CoreUpdateMode.Automatic, mihomoAlpha.Mode);

        var mihomoSmart = CoreUpdateSource.Resolve("Mihomo Smart alpha-smart-1234567 windows amd64", CoreKind.Mihomo);
        Assert.Equal(CoreUpdateMode.Manual, mihomoSmart.Mode);
        Assert.Equal("https://github.com/vernesong/mihomo/releases", mihomoSmart.ReleaseUrl);

        var mihomoTanaka = CoreUpdateSource.Resolve("Mihomo Meta TanakaLun-v1.19.0 windows amd64", CoreKind.Mihomo);
        Assert.Equal(CoreUpdateMode.Manual, mihomoTanaka.Mode);
        Assert.Equal("https://github.com/TanakaLun/mihomo/releases", mihomoTanaka.ReleaseUrl);

        var singBoxOfficial = CoreUpdateSource.Resolve("sing-box version 1.11.4\nEnvironment: go1.24", CoreKind.SingBox);
        Assert.Equal(CoreUpdateMode.Manual, singBoxOfficial.Mode);
        Assert.Equal("https://github.com/SagerNet/sing-box/releases", singBoxOfficial.ReleaseUrl);

        var singBoxRefind = CoreUpdateSource.Resolve("sing-box version 1.11.4-reF1nd.1", CoreKind.SingBox);
        Assert.Equal(CoreUpdateMode.Manual, singBoxRefind.Mode);
        Assert.Equal("https://github.com/reF1nd/sing-box-releases/releases", singBoxRefind.ReleaseUrl);

        var unknown = CoreUpdateSource.Resolve("custom-build-xyz", CoreKind.Mihomo);
        Assert.Equal(CoreUpdateMode.Unknown, unknown.Mode);
        Assert.Equal("", unknown.ReleaseUrl);

        Assert.Equal(
            "windows/amd64 · go1.24.0",
            CoreUpdateSource.ExtractBuildInfo("Mihomo Meta custom-build windows amd64 with go1.24.0", ""));
        Assert.Equal(
            "windows/amd64 · go1.24.1",
            CoreUpdateSource.ExtractBuildInfo("sing-box version 1.11.4\nEnvironment: go1.24.1 windows/amd64", ""));
    }

    [Fact]
    public async Task CoreUpdateCheckerAndMihomoUpgradeClientHandleReleasesAndApiResponses()
    {
        Assert.True(CoreUpdateChecker.CompareSemVer("v1.19.13", "1.19.12") > 0);
        Assert.Equal(0, CoreUpdateChecker.CompareSemVer("v1.19.12", "1.19.12"));
        Assert.True(CoreUpdateChecker.CompareSemVer("v1.19.12", "v1.19.12-beta.1") > 0);
        Assert.True(CoreUpdateChecker.CompareSemVer("v1.12.0-beta.10", "1.12.0-beta.2") > 0);
        Assert.True(CoreUpdateChecker.CompareSemVer("v1.15.0-alpha.15-reF1nd", "1.15.0-alpha.2-reF1nd") > 0);
        Assert.True(CoreUpdateChecker.CompareSemVer("v1.14.6-reF1nd", "1.14.6-alpha.1-reF1nd") > 0);
        Assert.True(CoreUpdateChecker.CompareSemVer("TanakaLun-v1.19.2", "TanakaLun-v1.19.1") > 0);

        using (var client = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"tag_name":"v1.19.13"}""", Encoding.UTF8, "application/json")
        })))
        {
            var stable = await CoreUpdateChecker.CheckReleaseAsync(client, "Mihomo Meta v1.19.12 windows amd64", CoreKind.Mihomo);
            Assert.True(stable.UpdateAvailable);
            Assert.Equal("v1.19.13", stable.LatestVersion);
        }

        using (var client = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"tag_name":"v1.11.6"}""", Encoding.UTF8, "application/json")
        })))
        {
            var singBoxUpdate = await CoreUpdateChecker.CheckReleaseAsync(client, "sing-box version 1.11.4", CoreKind.SingBox);
            Assert.True(singBoxUpdate.UpdateAvailable);
            Assert.Equal("v1.11.6", singBoxUpdate.LatestVersion);
        }

        // reF1nd sing-box stable stays on /releases/latest; testing tracks prereleases.
        var refindUrls = new List<string>();
        using (var client = new HttpClient(new StubHttpHandler(req =>
        {
            refindUrls.Add(req.RequestUri!.PathAndQuery);
            var payload = req.RequestUri.PathAndQuery.EndsWith("/releases/latest", StringComparison.Ordinal)
                ? """{"tag_name":"v1.14.6-reF1nd","prerelease":false}"""
                : """[{"draft":false,"prerelease":true,"tag_name":"v1.15.0-alpha.15-reF1nd"}]""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        })))
        {
            var refindStable = await CoreUpdateChecker.CheckReleaseAsync(client, "sing-box version 1.14.6-reF1nd", CoreKind.SingBox);
            Assert.False(refindStable.UpdateAvailable);

            var refindTesting = await CoreUpdateChecker.CheckReleaseAsync(client, "sing-box version 1.15.0-alpha.2-reF1nd", CoreKind.SingBox);
            Assert.True(refindTesting.UpdateAvailable);
            Assert.Equal("v1.15.0-alpha.15-reF1nd", refindTesting.LatestVersion);
        }
        Assert.Equal(
            ["/repos/reF1nd/sing-box-releases/releases/latest", "/repos/reF1nd/sing-box-releases/releases?per_page=10"],
            refindUrls);

        // Mihomo Smart skips non-core releases (e.g. LightGBM-Model) and reports rolling build version.
        using (var client = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """[{"draft":false,"tag_name":"LightGBM-Model","assets":[{"name":"Model.bin"}]},{"draft":false,"tag_name":"Prerelease-Alpha","assets":[{"name":"mihomo-windows-amd64-alpha-smart-3a9c12e.zip"}]}]""",
                Encoding.UTF8,
                "application/json")
        })))
        {
            var smartLatest = await CoreUpdateChecker.CheckReleaseAsync(client, "Mihomo Smart alpha-smart-3a9c12e windows amd64", CoreKind.Mihomo);
            Assert.False(smartLatest.UpdateAvailable);

            var smartOutdated = await CoreUpdateChecker.CheckReleaseAsync(client, "Mihomo Smart alpha-smart-1111111 windows amd64", CoreKind.Mihomo);
            Assert.True(smartOutdated.UpdateAvailable);
            Assert.Equal("alpha-smart-3a9c12e", smartOutdated.LatestVersion);
        }

        // TanakaLun fixed asset filenames match against release body commit/version metadata.
        using (var client = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """[{"draft":false,"tag_name":"v1.19.33-TanakaLun-170","body":"- 提交: `b85861cc41ce72d7`\n- 版本: `TanakaLun-Alpha-b85861cc`","assets":[{"name":"mihomo-tun-bypass-windows-amd64.exe"}]}]""",
                Encoding.UTF8,
                "application/json")
        })))
        {
            var tanakaLatest = await CoreUpdateChecker.CheckReleaseAsync(client, "Mihomo Meta TanakaLun-Alpha-b85861cc windows amd64", CoreKind.Mihomo);
            Assert.False(tanakaLatest.UpdateAvailable);

            var tanakaOutdated = await CoreUpdateChecker.CheckReleaseAsync(client, "Mihomo Meta TanakaLun-Alpha-a07ec099 windows amd64", CoreKind.Mihomo);
            Assert.True(tanakaOutdated.UpdateAvailable);
            Assert.Equal("v1.19.33-TanakaLun-170", tanakaOutdated.LatestVersion);
        }

        using (var client = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"tag_name":"Prerelease-Alpha","body":"Previous commit cafebabe","assets":[{"name":"mihomo-windows-amd64-alpha-deadbeef.zip"}]}""",
                Encoding.UTF8,
                "application/json")
        })))
        {
            var currentAlpha = await CoreUpdateChecker.CheckReleaseAsync(client, "Mihomo Meta alpha-deadbeef windows amd64", CoreKind.Mihomo);
            Assert.False(currentAlpha.UpdateAvailable);

            var olderAlpha = await CoreUpdateChecker.CheckReleaseAsync(client, "Mihomo Meta alpha-cafebabe windows amd64", CoreKind.Mihomo);
            Assert.True(olderAlpha.UpdateAvailable);
            Assert.Equal("alpha-deadbeef", olderAlpha.LatestVersion);
        }

        string? capturedAuth = null;
        string? capturedPath = null;
        using (var client = new HttpClient(new StubHttpHandler(req =>
        {
            capturedAuth = req.Headers.Authorization?.ToString();
            capturedPath = req.RequestUri?.AbsolutePath;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        })))
        {
            var ok = await MihomoUpgradeClient.UpgradeAsync(client, "http://127.0.0.1:9090", "tok");
            Assert.True(ok.Ok);
            Assert.False(ok.AlreadyLatest);
            Assert.Equal("Bearer tok", capturedAuth);
            Assert.Equal("/upgrade", capturedPath);
        }

        using (var client = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("""{"message":"already using latest version v1.19.13"}""", Encoding.UTF8, "application/json")
        })))
        {
            var latest = await MihomoUpgradeClient.UpgradeAsync(client, "http://127.0.0.1:9090", "");
            Assert.True(latest.Ok);
            Assert.True(latest.AlreadyLatest);
            Assert.Equal("upgrade_already_latest", latest.ErrorCode);
            Assert.Equal("v1.19.13", latest.Detail);
        }

        using (var client = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("""{"message":"Unauthorized"}""", Encoding.UTF8, "application/json")
        })))
        {
            var unauth = await MihomoUpgradeClient.UpgradeAsync(client, "http://127.0.0.1:9090", "bad");
            Assert.False(unauth.Ok);
            Assert.Equal("upgrade_unauthorized", unauth.ErrorCode);
        }
    }

    [Fact]
    public async Task WebBridgeHandlesOpenCoreReleaseAndUpgradeGuardrails()
    {
        using var temp = new TempTestDirectory("web-bridge-upgrade");
        var fakeExe = Path.Combine(temp.Path, "sing-box.exe");
        var configPath = Path.Combine(temp.Path, "config.json");
        File.WriteAllText(fakeExe, "stub");
        File.WriteAllText(configPath, """{"experimental":{"clash_api":{"external_controller":"127.0.0.1:9090"}}}""");

        var settings = new SettingsStore(temp.Path);
        settings.Update(s => s with
        {
            ActiveCore = "sing-box",
            SingBox = new CoreProfile(fakeExe, configPath)
        });

        using var core = new CoreManager(
            settings,
            isAdministrator: () => true,
            readCoreVersion: (_, _, _) => Task.FromResult("sing-box version 1.11.4"));
        using var routingProbe = new RoutingProbe(settings, core);
        var posted = new List<string>();
        var openedUrls = new List<string>();
        var themeUpdates = new List<bool>();

        var bridge = new WebBridge(
            settings,
            core,
            routingProbe,
            isWindowMaximized: () => false,
            isAutoStartUpdating: () => false,
            postJson: posted.Add,
            chooseFile: (_, _) => null,
            openLocation: (_, _) => { },
            windowCommand: (_, _) => { },
            languageChanged: _ => { },
            setAutoStart: _ => Task.FromResult<(bool, string?, string?)>((true, null, null)),
            relaunchElevated: _ => Task.FromResult<(bool, string?, string?)>((true, null, null)),
            openExternalUrl: openedUrls.Add,
            themeChanged: themeUpdates.Add);

        // Wait briefly for background metadata refresh to populate sing-box release URL.
        for (var i = 0; i < 40 && string.IsNullOrEmpty(core.GetSnapshot().CoreReleaseUrl); i++)
        {
            await Task.Delay(25);
        }

        await bridge.HandleMessageAsync("""{"id":"u1","type":"openCoreRelease"}""");
        using (var doc = JsonDocument.Parse(posted[^1]))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        }
        await bridge.HandleMessageAsync("""{"id":"u1b","type":"openCoreRepository"}""");
        using (var doc = JsonDocument.Parse(posted[^1]))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        }
        Assert.Equal(
            ["https://github.com/SagerNet/sing-box/releases", "https://github.com/SagerNet/sing-box"],
            openedUrls);

        await bridge.HandleMessageAsync("""{"id":"u2","type":"upgradeCore"}""");
        using (var doc = JsonDocument.Parse(posted[^1]))
        {
            Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("upgrade_manual_only", doc.RootElement.GetProperty("errorCode").GetString());
        }

        // Switch to an unknown binary version and ensure manual check rejects cleanly.
        settings.Update(s => s with
        {
            ActiveCore = "mihomo",
            Mihomo = new CoreProfile(fakeExe, configPath)
        });
        await bridge.HandleMessageAsync("""{"id":"u3","type":"checkCoreUpdate","manual":true}""");
        using (var doc = JsonDocument.Parse(posted[^1]))
        {
            Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("upgrade_unknown_source", doc.RootElement.GetProperty("errorCode").GetString());
        }

        await bridge.HandleMessageAsync("""{"id":"u4","type":"setTheme","value":false}""");
        await bridge.HandleMessageAsync("""{"id":"u5","type":"setTheme","value":true}""");
        Assert.Equal([false, true], themeUpdates);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
