using System.Drawing;
using System.Windows.Forms;
using Dashboard.Shell;
using Xunit;

namespace Dashboard.Tests;

public sealed class ShellSystemTests
{
    private const string SampleExe = @"C:\Apps\Dashboard\Dashboard.exe";
    private const string SampleDir = @"C:\Apps\Dashboard";
    private const string SampleSid = "S-1-5-21-1000-2000-3000-1001";
    private const string OtherSid = "S-1-5-21-1000-2000-3000-1002";

    [Fact]
    public void WindowLayoutHelperScalesAndClampsToWorkingArea()
    {
        var sizing150 = WindowLayoutHelper.CalculateMainWindowSizing(144, new Size(2560, 1400));
        Assert.Equal(new Size(1680, 1080), sizing150.MinimumSize);
        Assert.Equal(new Size(2040, 1260), sizing150.DefaultSize);

        var clamped = WindowLayoutHelper.CalculateMainWindowSizing(192, new Size(1920, 1040));
        Assert.Equal(new Size(1920, 1040), clamped.MinimumSize);
        Assert.Equal(new Size(1920, 1040), clamped.DefaultSize);
    }

    [Fact]
    public void WindowLayoutHelperRestoresVisibleMonitorAndFallsBackWhenDisconnected()
    {
        var primary = new Rectangle(0, 0, 1920, 1040);
        var secondary = new Rectangle(1920, 0, 1920, 1040);

        var savedOnSecondary = new WindowPlacement(2050, 80, 1400, 860, true);
        var restored = WindowLayoutHelper.ResolveInitialWindowPlacement(
            savedOnSecondary,
            96,
            primary,
            [primary, secondary]);

        Assert.True(restored.RestoredFromSaved);
        Assert.True(restored.IsMaximized);
        Assert.Equal(new Rectangle(2050, 80, 1400, 860), restored.NormalBounds);

        // Secondary monitor disconnected -> fall back centered on primary, not maximized.
        var fallback = WindowLayoutHelper.ResolveInitialWindowPlacement(
            savedOnSecondary,
            96,
            primary,
            [primary]);

        Assert.False(fallback.RestoredFromSaved);
        Assert.False(fallback.IsMaximized);
        Assert.Equal(WindowLayoutHelper.CenterInWorkingArea(new Size(1360, 840), primary), fallback.NormalBounds);
    }

    [Fact]
    public void WindowLayoutHelperCaptureIgnoresOffScreenAndPreservesRestoreBounds()
    {
        var primary = new Rectangle(0, 0, 1920, 1040);
        var normalBounds = new Rectangle(120, 90, 1360, 840);

        var minimized = WindowLayoutHelper.CaptureWindowPlacement(
            FormWindowState.Minimized,
            isVisible: false,
            currentBounds: new Rectangle(-32000, -32000, 160, 28),
            restoreBounds: normalBounds,
            trayRestoreBounds: normalBounds,
            trayRestoreState: FormWindowState.Maximized,
            allWorkingAreas: [primary]);

        Assert.Equal(new WindowPlacement(120, 90, 1360, 840, true), minimized);

        var offScreen = WindowLayoutHelper.CaptureWindowPlacement(
            FormWindowState.Normal,
            isVisible: true,
            currentBounds: new Rectangle(-15000, -15000, 1360, 840),
            restoreBounds: Rectangle.Empty,
            trayRestoreBounds: Rectangle.Empty,
            trayRestoreState: FormWindowState.Normal,
            allWorkingAreas: [primary]);

        Assert.Null(offScreen);
    }

    [Fact]
    public void AutostartBuildAndVerifyXmlRoundTripSucceeds()
    {
        var xml = AutostartManager.BuildTaskXml(SampleExe, SampleDir, SampleSid);
        var status = AutostartManager.VerifyTaskXml(xml, SampleExe, SampleDir, SampleSid);

        Assert.True(status.Exists);
        Assert.True(status.IsValid);

        var ownership = AutostartManager.CheckOwnership(
            new AutostartTaskDefinition(true, xml),
            SampleExe,
            SampleDir,
            SampleSid);

        Assert.True(ownership.Success);
    }

    [Fact]
    public void AutostartCheckOwnershipRejectsForeignUserOrDifferentDirectory()
    {
        var xml = AutostartManager.BuildTaskXml(SampleExe, SampleDir, SampleSid);

        var wrongUser = AutostartManager.CheckOwnership(
            new AutostartTaskDefinition(true, xml),
            SampleExe,
            SampleDir,
            OtherSid);
        Assert.False(wrongUser.Success);
        Assert.Equal("autostart_ownership_mismatch", wrongUser.ErrorCode);

        var wrongExe = AutostartManager.CheckOwnership(
            new AutostartTaskDefinition(true, xml),
            @"D:\Other\Dashboard.exe",
            @"D:\Other",
            SampleSid);
        Assert.False(wrongExe.Success);
        Assert.Equal("autostart_ownership_mismatch", wrongExe.ErrorCode);

        var malformed = AutostartManager.CheckOwnership(
            new AutostartTaskDefinition(true, "<broken"),
            SampleExe,
            SampleDir,
            SampleSid);
        Assert.False(malformed.Success);
        Assert.Equal("autostart_ownership_mismatch", malformed.ErrorCode);
    }

    [Fact]
    public void ElevationHandoffValidatesSameUserSidAndBuildsRelaunchArgs()
    {
        ElevationHandoff.ValidateSameUser(SampleSid, SampleSid);

        var mismatch = Assert.Throws<ElevationHandoffException>(() =>
            ElevationHandoff.ValidateSameUser(SampleSid, OtherSid));
        Assert.Equal("elevation_account_mismatch", mismatch.ErrorCode);

        var args = ElevationHandoff.BuildRelaunchArguments(
            startCore: true,
            startMinimized: true,
            diagnosticLog: true,
            enableDevTools: true,
            userSid: SampleSid,
            pipeName: "Dashboard.Elevation.test");

        var parsed = LaunchOptions.Parse(args);
        Assert.True(parsed.ElevatedRestart);
        Assert.True(parsed.StartCore);
        Assert.True(parsed.StartMinimized);
        Assert.True(parsed.DiagnosticLog);
        Assert.True(parsed.EnableDevTools);
        Assert.Equal(SampleSid, parsed.ExpectedUserSid);
        Assert.Equal("Dashboard.Elevation.test", parsed.ElevationHandoffPipe);
    }

    [Fact]
    public void SingleInstanceGetNamesIsolatesByUserSid()
    {
        var first = SingleInstance.GetNames(SampleSid);
        var second = SingleInstance.GetNames(OtherSid);

        Assert.NotEqual(first.MutexName, second.MutexName);
        Assert.NotEqual(first.PipeName, second.PipeName);
        Assert.StartsWith(@"Local\Dashboard.SingleInstance.", first.MutexName, StringComparison.Ordinal);
    }

    [Fact]
    public void HostStringsSwitchesBilingualCopyCleanly()
    {
        var previous = HostStrings.Language;
        try
        {
            HostStrings.SetLanguage("zh-CN");
            Assert.False(HostStrings.IsEnglish);
            Assert.Equal("显示窗口", HostStrings.TrayShowWindow);
            Assert.Contains("跨账户", HostStrings.ElevationAccountMismatchBody);

            HostStrings.SetLanguage("en-US");
            Assert.True(HostStrings.IsEnglish);
            Assert.Equal("Show Window", HostStrings.TrayShowWindow);
            Assert.Contains("Cross-account", HostStrings.ElevationAccountMismatchBody);
        }
        finally
        {
            HostStrings.SetLanguage(previous);
        }
    }
}
