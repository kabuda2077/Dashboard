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
    [InlineData("http://dashboard.localhost/", true)]
    [InlineData("http://dashboard.localhost/index.html", true)]
    [InlineData("http://dashboard.localhost/index.html#/core", true)]
    [InlineData("https://dashboard.localhost/index.html", false)]
    [InlineData("http://dashboard.localhost:8080/index.html", false)]
    [InlineData("http://dashboard.localhost/other.html", false)]
    [InlineData("http://dashboard.app.invalid/index.html", false)]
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
        Assert.False(WebViewController.TryGetExternalHttpUri("http://dashboard.localhost/index.html", out _));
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
    public void WebViewControllerPruneStaleDashboardAssetsRespectsManifestAndSafetyGuards()
    {
        using var temp = new TempTestDirectory("asset-prune");
        var dashboardDir = Path.Combine(temp.Path, "dashboard");
        var assetsDir = Path.Combine(dashboardDir, "assets");
        var legacyDir = Path.Combine(dashboardDir, "legacy");
        var siblingDir = Path.Combine(temp.Path, "webview");
        Directory.CreateDirectory(assetsDir);
        Directory.CreateDirectory(legacyDir);
        Directory.CreateDirectory(siblingDir);

        var indexFile = Path.Combine(dashboardDir, "index.html");
        var currentJs = Path.Combine(assetsDir, "index-new.js");
        var staleJs = Path.Combine(assetsDir, "index-old.js");
        var staleLegacy = Path.Combine(legacyDir, "old.css");
        var siblingFile = Path.Combine(siblingDir, "keep.dat");

        File.WriteAllText(indexFile, "<html></html>");
        File.WriteAllText(currentJs, "console.log('new');");
        File.WriteAllText(staleJs, "console.log('old');");
        File.WriteAllText(staleLegacy, "body{}");
        File.WriteAllText(siblingFile, "keep");

        // Missing manifest must never prune anything.
        Assert.Equal(0, WebViewController.PruneStaleDashboardAssets(dashboardDir));
        Assert.True(File.Exists(staleJs));

        // Corrupt manifest or manifest missing index.html must never prune anything.
        var manifestPath = Path.Combine(dashboardDir, WebViewController.AssetManifestFileName);
        File.WriteAllText(manifestPath, "{invalid-json");
        Assert.Equal(0, WebViewController.PruneStaleDashboardAssets(dashboardDir));
        Assert.True(File.Exists(staleJs));

        File.WriteAllText(manifestPath, """{"files":["assets/index-new.js"]}""");
        Assert.Equal(0, WebViewController.PruneStaleDashboardAssets(dashboardDir));
        Assert.True(File.Exists(staleJs));

        // Valid manifest prunes only stale files inside dashboardDir and cleans empty subdirs, leaving siblings intact.
        File.WriteAllText(
            manifestPath,
            """{"files":["asset-manifest.json","assets/index-new.js","index.html","../webview/keep.dat"]}""");
        var deleted = WebViewController.PruneStaleDashboardAssets(dashboardDir);
        Assert.Equal(2, deleted);
        Assert.True(File.Exists(indexFile));
        Assert.True(File.Exists(currentJs));
        Assert.True(File.Exists(manifestPath));
        Assert.True(File.Exists(siblingFile));
        Assert.False(File.Exists(staleJs));
        Assert.False(File.Exists(staleLegacy));
        Assert.False(Directory.Exists(legacyDir));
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
                new WebBridgeHostCallbacks
                {
                    PostJson = posted.Add,
                    WindowCommand = (cmd, edge) => windowCommands.Add((cmd, edge)),
                    LanguageChanged = languageSyncs.Add,
                    RelaunchElevated = (startCore, _) =>
                    {
                        relaunchCalls.Add(startCore);
                        return Task.FromResult<(bool, string?, string?)>((false, "elevation_cancelled", null));
                    }
                });

            await bridge.HandleMessageAsync("""{"id":"1","type":"getState"}""");
            using (var doc = JsonDocument.Parse(posted[^1]))
            {
                Assert.Equal("response", doc.RootElement.GetProperty("type").GetString());
                Assert.Equal("1", doc.RootElement.GetProperty("id").GetString());
                Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("mihomo", doc.RootElement.GetProperty("state").GetProperty("activeCore").GetString());
                Assert.True(doc.RootElement.GetProperty("state").TryGetProperty("logs", out _));
            }

            bridge.PushState();
            using (var doc = JsonDocument.Parse(posted[^1]))
            {
                Assert.Equal("hostState", doc.RootElement.GetProperty("type").GetString());
                Assert.False(doc.RootElement.GetProperty("state").TryGetProperty("logs", out _));
            }

            bridge.PushState(includeLogs: true);
            using (var doc = JsonDocument.Parse(posted[^1]))
            {
                Assert.True(doc.RootElement.GetProperty("state").TryGetProperty("logs", out _));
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
            new WebBridgeHostCallbacks
            {
                PostJson = posted.Add,
                OpenExternalUrl = openedUrls.Add,
                ThemeChanged = themeUpdates.Add,
                RelaunchElevated = (_, _) => Task.FromResult<(bool, string?, string?)>((true, null, null))
            });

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

    [Fact]
    public async Task WebBridgeOnboardingPreviewCompleteAndElevationRollbackPreserveInvariants()
    {
        using var temp = new TempTestDirectory("web-bridge-onboarding");
        var settings = new SettingsStore(temp.Path);
        Assert.True(settings.Current.NeedsOnboarding);

        var fakeExe = Path.Combine(temp.Path, "mihomo.exe");
        var tunConfig = Path.Combine(temp.Path, "config.yaml");
        File.WriteAllText(fakeExe, "");
        File.WriteAllText(tunConfig, "external-controller: 127.0.0.1:9090\nsecret: top-secret\ntun:\n  enable: true\n");

        var relaunchResult = (Ok: false, ErrorCode: (string?)"elevation_cancelled", Detail: (string?)null);
        using var core = new CoreManager(settings, isAdministrator: () => false);
        using var routingProbe = new RoutingProbe(settings, core);
        var posted = new List<string>();
        var bridge = new WebBridge(
            settings,
            core,
            routingProbe,
            new WebBridgeHostCallbacks
            {
                PostJson = posted.Add,
                ChooseFile = (_, isConfig) => isConfig ? tunConfig : fakeExe,
                RelaunchElevated = (_, _) => Task.FromResult(relaunchResult)
            });

        // Non-persisting chooseFile returns path without mutating settings.
        await bridge.HandleMessageAsync("""{"id":"o1","type":"chooseFile","core":"mihomo","target":"config","persist":false}""");
        using (var doc = JsonDocument.Parse(posted[^1]))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(tunConfig, doc.RootElement.GetProperty("path").GetString());
        }
        Assert.Equal("", settings.Current.Mihomo.ConfigPath);

        // previewConfig parses API/secret/TUN without revealing raw secret or mutating settings.
        await bridge.HandleMessageAsync(JsonSerializer.Serialize(new
        {
            id = "o2",
            type = "previewConfig",
            core = "mihomo",
            configPath = tunConfig
        }));
        using (var doc = JsonDocument.Parse(posted[^1]))
        {
            var preview = doc.RootElement.GetProperty("configPreview");
            Assert.Equal("http://127.0.0.1:9090", preview.GetProperty("apiUrl").GetString());
            Assert.True(preview.GetProperty("hasSecret").GetBoolean());
            Assert.True(preview.GetProperty("tunEnabled").GetBoolean());
        }

        // Missing executable fails cleanly and keeps onboarding open.
        await bridge.HandleMessageAsync(JsonSerializer.Serialize(new
        {
            id = "o3",
            type = "completeOnboarding",
            core = "mihomo",
            exePath = Path.Combine(temp.Path, "missing.exe"),
            configPath = tunConfig,
            startCoreOnLaunch = true
        }));
        using (var doc = JsonDocument.Parse(posted[^1]))
        {
            Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("core_exe_missing", doc.RootElement.GetProperty("errorCode").GetString());
        }
        Assert.True(settings.Current.NeedsOnboarding);

        // Cancelled elevation rolls back onboardingCompleted so wizard remains open.
        await bridge.HandleMessageAsync(JsonSerializer.Serialize(new
        {
            id = "o4",
            type = "completeOnboarding",
            core = "mihomo",
            exePath = fakeExe,
            configPath = tunConfig,
            startCoreOnLaunch = true
        }));
        using (var doc = JsonDocument.Parse(posted[^1]))
        {
            Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("elevation_cancelled", doc.RootElement.GetProperty("errorCode").GetString());
        }
        Assert.True(settings.Current.NeedsOnboarding);
        Assert.True(settings.Current.StartCoreOnLaunch);

        // Successful elevation handoff marks onboarding completed so the elevated instance skips wizard.
        relaunchResult = (true, null, null);
        await bridge.HandleMessageAsync(JsonSerializer.Serialize(new
        {
            id = "o5",
            type = "completeOnboarding",
            core = "mihomo",
            exePath = fakeExe,
            configPath = tunConfig,
            startCoreOnLaunch = true
        }));
        using (var doc = JsonDocument.Parse(posted[^1]))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("elevation_relaunching", doc.RootElement.GetProperty("errorCode").GetString());
        }
        Assert.False(settings.Current.NeedsOnboarding);

        // Explicit dismiss marks onboarding completed.
        settings.Update(s => s with { OnboardingCompleted = false });
        await bridge.HandleMessageAsync("""{"id":"o6","type":"dismissOnboarding"}""");
        Assert.False(settings.Current.NeedsOnboarding);
    }

    [Fact]
    public async Task IconCachePersistsValidIconsAcrossRestartRejectsNonImagesAndRefreshesStaleEntries()
    {
        using var temp = new TempTestDirectory("icon-cache");
        var iconDir = Path.Combine(temp.Path, "icons");

        byte[] pngV1 = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02, 0x03];
        byte[] pngV2 = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x09, 0x08, 0x07];
        var svgBytes = System.Text.Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\"></svg>");
        var htmlBytes = System.Text.Encoding.UTF8.GetBytes("<!doctype html><html><body>blocked</body></html>");

        const string pngUrl = "https://icons.example.com/group.png";
        const string svgUrl = "https://icons.example.com/vector";
        const string htmlUrl = "https://icons.example.com/not-image";
        const string oversizedUrl = "https://icons.example.com/huge.png";

        var currentPng = pngV1;
        var pngHits = 0;
        var svgHits = 0;
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));

        using var http = new HttpClient(new StubHttpHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url == pngUrl)
            {
                Interlocked.Increment(ref pngHits);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(currentPng)
                    {
                        Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png") }
                    }
                };
            }

            if (url == svgUrl)
            {
                Interlocked.Increment(ref svgHits);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(svgBytes)
                    {
                        Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream") }
                    }
                };
            }

            if (url == htmlUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(htmlBytes)
                    {
                        Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/html") }
                    }
                };
            }

            if (url == oversizedUrl)
            {
                var huge = new byte[(2 * 1024 * 1024) + 16];
                Array.Copy(pngV1, huge, pngV1.Length);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(huge)
                    {
                        Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png") }
                    }
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var updatedEvents = new List<(Dictionary<string, string>? Icons, string[]? Failed)>();
        using (var service = new IconCacheService(
            iconDir,
            WebViewController.IconBaseUrl,
            (icons, failed) => updatedEvents.Add((icons, failed)),
            http,
            clock))
        {
            Assert.False(IconCacheService.TryParseCacheableUrl("http://icons.dashboard.localhost/x.png", out _, out _));
            Assert.False(IconCacheService.TryParseCacheableUrl("https://user:pass@example.com/x.png", out _, out _));
            Assert.False(WebViewController.TryGetExternalHttpUri("http://icons.dashboard.localhost/x.png", out _));

            var initial = service.QueueEnsureCached([pngUrl, svgUrl, htmlUrl, oversizedUrl, "data:image/svg+xml,<svg/>"]);
            Assert.Empty(initial.Icons);
            await service.WaitForIdleForTestAsync();

            var snapshot = service.GetCachedSnapshot();
            Assert.Equal(2, snapshot.Count);
            Assert.StartsWith(WebViewController.IconBaseUrl, snapshot[pngUrl], StringComparison.Ordinal);
            Assert.Contains(".png?v=", snapshot[pngUrl], StringComparison.Ordinal);
            Assert.Contains(".svg?v=", snapshot[svgUrl], StringComparison.Ordinal);
            Assert.DoesNotContain(htmlUrl, snapshot.Keys);
            Assert.DoesNotContain(oversizedUrl, snapshot.Keys);
            Assert.Contains(updatedEvents, e => e.Failed?.Contains(htmlUrl) == true);
            Assert.Contains(updatedEvents, e => e.Failed?.Contains(oversizedUrl) == true);
        }

        // Restarting loads disk manifest synchronously and serves cached icons without re-downloading.
        var pngHitsAfterFirstRun = pngHits;
        using (var restarted = new IconCacheService(
            iconDir,
            WebViewController.IconBaseUrl,
            (icons, failed) => updatedEvents.Add((icons, failed)),
            http,
            clock))
        {
            var settings = new SettingsStore(temp.Path);
            using var core = new CoreManager(settings);
            using var routingProbe = new RoutingProbe(settings, core);
            var posted = new List<string>();
            var bridge = new WebBridge(
                settings,
                core,
                routingProbe,
                new WebBridgeHostCallbacks { PostJson = posted.Add },
                iconCache: restarted);

            await bridge.HandleMessageAsync(JsonSerializer.Serialize(new
            {
                id = "ic1",
                type = "cacheIcons",
                urls = new[] { pngUrl, svgUrl }
            }));

            string pngLocalBeforeRefresh;
            using (var doc = JsonDocument.Parse(posted[^1]))
            {
                Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
                var iconsProp = doc.RootElement.GetProperty("icons");
                pngLocalBeforeRefresh = iconsProp.GetProperty(pngUrl).GetString()!;
                Assert.StartsWith(WebViewController.IconBaseUrl, pngLocalBeforeRefresh, StringComparison.Ordinal);
                Assert.Contains(".svg?v=", iconsProp.GetProperty(svgUrl).GetString(), StringComparison.Ordinal);
            }

            await restarted.WaitForIdleForTestAsync();
            Assert.Equal(pngHitsAfterFirstRun, pngHits);

            // Advancing past 7 days serves cached URL immediately and silently refreshes bytes in background.
            clock.Advance(TimeSpan.FromDays(8));
            currentPng = pngV2;
            var staleResult = restarted.QueueEnsureCached([pngUrl]);
            Assert.Equal(pngLocalBeforeRefresh, staleResult.Icons[pngUrl]);
            await restarted.WaitForIdleForTestAsync();

            Assert.Equal(pngHitsAfterFirstRun + 1, pngHits);
            var refreshedUrl = restarted.GetCachedSnapshot()[pngUrl];
            Assert.NotEqual(pngLocalBeforeRefresh, refreshedUrl);
        }
    }

    [Fact]
    public async Task CoreManagerSelfUpgradeAdoptsRestartedProcessPreservesJobAndAdvancesEpoch()
    {
        using var temp = new TempTestDirectory("core-self-upgrade-ok");
        var fakeExe = Path.Combine(temp.Path, "mihomo.exe");
        var configPath = Path.Combine(temp.Path, "config.yaml");
        File.WriteAllText(fakeExe, "v1");
        File.WriteAllText(configPath, "external-controller: 127.0.0.1:9090\n");

        var settings = new SettingsStore(temp.Path);
        settings.Update(s => s with
        {
            ActiveCore = "mihomo",
            Mihomo = new CoreProfile(fakeExe, configPath)
        });

        var oldProcess = StartSleepProcessForTest();
        var oldPid = oldProcess.Id;
        Process? restartedProcess = null;
        int? restartedPid = null;
        var job = new CoreProcessJob();
        var versionCalls = 0;
        var jobStillHeldRestarted = false;

        try
        {
            job.Add(oldProcess);
            using var apiHandler = new StubHttpHandler(req =>
            {
                Assert.Equal("/version", req.RequestUri?.AbsolutePath);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"version":"v1.19.0"}""")
                };
            });

            using (var core = new CoreManager(
                settings,
                isAdministrator: () => true,
                readCoreVersion: (_, _, _) => Task.FromResult(++versionCalls == 1 ? "Mihomo Meta v1.18.0 windows amd64" : "Mihomo Meta v1.19.0 windows amd64"),
                apiHttpHandler: apiHandler,
                invokeMihomoUpgrade: async (_, _, _, ct) =>
                {
                    restartedProcess = StartSleepProcessForTest();
                    restartedPid = restartedProcess.Id;
                    job.Add(restartedProcess);
                    oldProcess.Kill(entireProcessTree: true);
                    Assert.True(WaitForProcessExitById(oldPid, 3000));
                    // Allow Exited event handler (OnProcessExited) to run while _expectSelfRestart is active.
                    await Task.Delay(50, ct);
                    return new MihomoUpgradeResult(true, false, null, null);
                },
                waitForRestartedCore: (activeJob, _, previousPid, _) =>
                {
                    Assert.Equal(oldPid, previousPid);
                    Assert.NotNull(activeJob);
                    Assert.NotNull(restartedProcess);
                    jobStillHeldRestarted = activeJob!.QueryProcessIds().Contains(restartedProcess!.Id);
                    return Task.FromResult<Process?>(restartedProcess);
                }))
            {
                core.AttachRunningProcessForTest(oldProcess, job, "v1.18.0", markUpdateAvailable: true);
                var initialEpoch = core.RuntimeEpoch;

                var (ok, code, detail) = await core.UpgradeCoreAsync();

                Assert.True(ok);
                Assert.Equal("upgraded", code);
                Assert.Equal("v1.19.0", detail);
                Assert.True(jobStillHeldRestarted, "OnProcessExited must keep Job Object alive during expected self-restart.");

                var snapshot = core.GetSnapshot();
                Assert.Equal(CoreRuntimeStatus.Running, snapshot.Status);
                Assert.Equal("ready", snapshot.ApiStatus);
                Assert.Equal("v1.19.0", snapshot.CoreVersion);
                Assert.Equal(restartedPid, snapshot.ProcessId);
                Assert.True(snapshot.RuntimeEpoch > initialEpoch);
                Assert.False(snapshot.CoreUpgrading);
                Assert.False(snapshot.CoreUpdateAvailable);
            }

            Assert.NotNull(restartedPid);
            Assert.True(WaitForProcessExitById(restartedPid!.Value, 5000), "Adopted core process should terminate when CoreManager disposes.");
        }
        finally
        {
            TryCleanupProcess(oldProcess);
            TryCleanupProcess(restartedProcess);
        }
    }

    [Fact]
    public async Task CoreManagerSelfUpgradeRollbackCleansJobAndAdvancesEpochWhenUnconfirmed()
    {
        using var temp = new TempTestDirectory("core-self-upgrade-rollback");
        var fakeExe = Path.Combine(temp.Path, "mihomo.exe");
        var configPath = Path.Combine(temp.Path, "config.yaml");
        File.WriteAllText(fakeExe, "v1");
        File.WriteAllText(configPath, "external-controller: 127.0.0.1:9090\n");

        var settings = new SettingsStore(temp.Path);
        settings.Update(s => s with
        {
            ActiveCore = "mihomo",
            Mihomo = new CoreProfile(fakeExe, configPath)
        });

        var oldProcess = StartSleepProcessForTest();
        var oldPid = oldProcess.Id;
        var job = new CoreProcessJob();

        try
        {
            job.Add(oldProcess);
            using var core = new CoreManager(
                settings,
                isAdministrator: () => true,
                readCoreVersion: (_, _, _) => Task.FromResult("Mihomo Meta v1.18.0 windows amd64"),
                invokeMihomoUpgrade: async (_, _, _, ct) =>
                {
                    oldProcess.Kill(entireProcessTree: true);
                    Assert.True(WaitForProcessExitById(oldPid, 3000));
                    await Task.Delay(50, ct);
                    return new MihomoUpgradeResult(true, false, null, null);
                },
                waitForRestartedCore: (_, _, _, _) => Task.FromResult<Process?>(null));

            core.AttachRunningProcessForTest(oldProcess, job, "v1.18.0");
            var initialEpoch = core.RuntimeEpoch;

            var (ok, code, detail) = await core.UpgradeCoreAsync();

            Assert.False(ok);
            Assert.Equal("upgrade_unconfirmed", code);
            Assert.Null(detail);

            var snapshot = core.GetSnapshot();
            Assert.Equal(CoreRuntimeStatus.Stopped, snapshot.Status);
            Assert.Equal("stopped", snapshot.ApiStatus);
            Assert.Null(snapshot.ProcessId);
            Assert.True(snapshot.RuntimeEpoch > initialEpoch);
            Assert.False(snapshot.CoreUpgrading);
            Assert.Empty(job.QueryProcessIds());
        }
        finally
        {
            TryCleanupProcess(oldProcess);
            job.Dispose();
        }
    }

    [Fact]
    public async Task CoreManagerSwitchWhileRunningValidatesTargetBeforeStoppingAndAllowsSwitchWhenStopped()
    {
        using var temp = new TempTestDirectory("core-switch-prevalidate");
        var mihomoExe = Path.Combine(temp.Path, "mihomo.exe");
        var mihomoConfig = Path.Combine(temp.Path, "config.yaml");
        var badSingBoxConfig = Path.Combine(temp.Path, "config.json");
        var tunSingBoxConfig = Path.Combine(temp.Path, "config-tun.json");
        var singBoxExe = Path.Combine(temp.Path, "sing-box.exe");
        File.WriteAllText(mihomoExe, "mihomo");
        File.WriteAllText(mihomoConfig, "external-controller: 127.0.0.1:9090\n");
        File.WriteAllText(singBoxExe, "sing-box");
        File.WriteAllText(badSingBoxConfig, "{ not valid json");
        File.WriteAllText(tunSingBoxConfig, """{"experimental":{"clash_api":{"external_controller":"127.0.0.1:9091"}},"inbounds":[{"type":"tun"}]}""");

        var settings = new SettingsStore(temp.Path);
        settings.Update(s => s with
        {
            ActiveCore = "mihomo",
            Mihomo = new CoreProfile(mihomoExe, mihomoConfig),
            SingBox = new CoreProfile(singBoxExe, "")
        });

        var runningProcess = StartSleepProcessForTest();
        var job = new CoreProcessJob();

        try
        {
            job.Add(runningProcess);
            using var core = new CoreManager(settings, isAdministrator: () => false);
            using var routingProbe = new RoutingProbe(settings, core);
            core.AttachRunningProcessForTest(runningProcess, job, "v1.18.0");
            var epochBefore = core.RuntimeEpoch;

            // Missing target config rejects cleanly without stopping the running core.
            var missingConfig = await core.SwitchCoreAsync(CoreKind.SingBox);
            Assert.False(missingConfig.Ok);
            Assert.Equal("core_config_missing", missingConfig.ErrorCode);
            Assert.True(core.IsRunning);
            Assert.Equal("mihomo", settings.Current.ActiveCore);
            Assert.Equal(epochBefore, core.RuntimeEpoch);

            // Invalid target config also rejects cleanly without stopping the running core.
            settings.Update(s => s with { SingBox = new CoreProfile(singBoxExe, badSingBoxConfig) });
            var invalidConfig = await core.SwitchCoreAsync(CoreKind.SingBox);
            Assert.False(invalidConfig.Ok);
            Assert.Equal("config_invalid", invalidConfig.ErrorCode);
            Assert.True(core.IsRunning);
            Assert.Equal("mihomo", settings.Current.ActiveCore);
            Assert.Equal(epochBefore, core.RuntimeEpoch);

            // Switching to a TUN target core without admin cancels elevation cleanly without stopping the running core.
            settings.Update(s => s with { SingBox = new CoreProfile(singBoxExe, tunSingBoxConfig) });
            var posted = new List<string>();
            CoreKind? requestedTarget = null;
            var bridge = new WebBridge(
                settings,
                core,
                routingProbe,
                new WebBridgeHostCallbacks
                {
                    PostJson = posted.Add,
                    RelaunchElevated = (_, targetCore) =>
                    {
                        requestedTarget = targetCore;
                        return Task.FromResult<(bool, string?, string?)>((false, "elevation_cancelled", null));
                    }
                });

            await bridge.HandleMessageAsync("""{"id":"sw1","type":"switchCore","core":"sing-box"}""");
            using (var doc = JsonDocument.Parse(posted[^1]))
            {
                Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("elevation_cancelled", doc.RootElement.GetProperty("errorCode").GetString());
            }
            Assert.Equal(CoreKind.SingBox, requestedTarget);
            Assert.True(core.IsRunning);
            Assert.Equal("mihomo", settings.Current.ActiveCore);
            Assert.Equal(epochBefore, core.RuntimeEpoch);

            // Restarting with a missing config rejects cleanly without stopping the running core.
            settings.Update(s => s with { Mihomo = new CoreProfile(mihomoExe, Path.Combine(temp.Path, "missing.yaml")) });
            var restartMissing = await core.RestartAsync();
            Assert.False(restartMissing.Ok);
            Assert.Equal("core_config_missing", restartMissing.ErrorCode);
            Assert.True(core.IsRunning);
            Assert.Equal(epochBefore, core.RuntimeEpoch);

            // Once stopped, switching to an unconfigured/invalid core is still allowed so user can edit it.
            var stopResult = await core.StopAsync();
            Assert.True(stopResult.Ok);
            var switchStopped = await core.SwitchCoreAsync(CoreKind.SingBox);
            Assert.True(switchStopped.Ok);
            Assert.Equal("sing-box", settings.Current.ActiveCore);
            Assert.False(core.IsRunning);
        }
        finally
        {
            TryCleanupProcess(runningProcess);
            job.Dispose();
        }
    }

    [Fact]
    public async Task WebBridgeHandlesAppUpdateCheckAndOpenRelease()
    {
        using var temp = new TempTestDirectory("app-update-check");
        var settings = new SettingsStore(temp.Path);
        var payloadJson = """{"tag_name":"v3.3.0","html_url":"https://github.com/kabuda2077/Dashboard/releases/tag/v3.3.0"}""";

        using var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
        });
        using var core = new CoreManager(
            settings,
            isAdministrator: () => true,
            releaseHttpHandler: handler,
            appVersionOverride: "3.2.10");
        using var routingProbe = new RoutingProbe(settings, core);

        var posted = new List<string>();
        var openedUrls = new List<string>();
        var bridge = new WebBridge(
            settings,
            core,
            routingProbe,
            new WebBridgeHostCallbacks
            {
                PostJson = posted.Add,
                OpenExternalUrl = openedUrls.Add
            });

        await bridge.HandleMessageAsync("""{"id":"a1","type":"checkAppUpdate","manual":true}""");
        using (var doc = JsonDocument.Parse(posted[^1]))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("update_available", doc.RootElement.GetProperty("errorCode").GetString());
            Assert.Equal("v3.3.0", doc.RootElement.GetProperty("detail").GetString());
            var state = doc.RootElement.GetProperty("state");
            Assert.True(state.GetProperty("appUpdateAvailable").GetBoolean());
            Assert.Equal("v3.3.0", state.GetProperty("latestAppVersion").GetString());
        }

        await bridge.HandleMessageAsync("""{"id":"a2","type":"openAppRelease"}""");
        Assert.Equal(["https://github.com/kabuda2077/Dashboard/releases/tag/v3.3.0"], openedUrls);

        // Up-to-date response with untrusted html_url clears update state and falls back to official Releases URL.
        payloadJson = """{"tag_name":"v3.2.10","html_url":"https://evil.example/releases"}""";
        await bridge.HandleMessageAsync("""{"id":"a3","type":"checkAppUpdate","manual":true}""");
        using (var doc = JsonDocument.Parse(posted[^1]))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("app_already_latest", doc.RootElement.GetProperty("errorCode").GetString());
            Assert.False(doc.RootElement.GetProperty("state").GetProperty("appUpdateAvailable").GetBoolean());
        }

        await bridge.HandleMessageAsync("""{"id":"a4","type":"openAppRelease"}""");
        Assert.Equal(
            [
                "https://github.com/kabuda2077/Dashboard/releases/tag/v3.3.0",
                "https://github.com/kabuda2077/Dashboard/releases"
            ],
            openedUrls);
    }

    private static Process StartSleepProcessForTest()
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo("cmd.exe")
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
        return process;
    }

    private static bool WaitForProcessExitById(int pid, int timeoutMs)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.WaitForExit(timeoutMs);
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private static void TryCleanupProcess(Process? process)
    {
        if (process is null) return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch { }
        finally
        {
            try { process.Dispose(); }
            catch { }
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
