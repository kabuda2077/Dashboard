using Dashboard.Diagnostics;
using Xunit;

namespace Dashboard.Tests;

public sealed class AppSettingsTests : IDisposable
{
    private readonly TempTestDirectory _temp = new("settings");

    private string _tempDir => _temp.Path;

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void SettingsStoreCreatesDefaultFileAndPersistsAtomicUpdates()
    {
        var store = new SettingsStore(_tempDir);

        Assert.True(File.Exists(store.FilePath));
        Assert.Equal(AppSettings.CurrentSchemaVersion, store.Current.SchemaVersion);
        Assert.Equal("mihomo", store.Current.ActiveCore);
        Assert.True(store.Current.CloseToTray);

        store.Update(s => s with
        {
            ActiveCore = "sing-box",
            StartCoreOnLaunch = true,
            CloseToTray = false,
            Language = "en-US",
            SingBox = new CoreProfile(@"C:\cores\sing-box.exe", @"C:\cores\config.json"),
            WindowPlacement = new WindowPlacement(100, 120, 1280, 800, true)
        });

        // No leftover temp files from atomic write.
        var tempFiles = Directory.GetFiles(_tempDir, "*.tmp");
        Assert.Empty(tempFiles);

        // Reload in a fresh SettingsStore instance.
        var reloaded = new SettingsStore(_tempDir);
        Assert.Equal("sing-box", reloaded.Current.ActiveCore);
        Assert.True(reloaded.Current.StartCoreOnLaunch);
        Assert.False(reloaded.Current.CloseToTray);
        Assert.Equal("en-US", reloaded.Current.Language);
        Assert.Equal(@"C:\cores\sing-box.exe", reloaded.Current.SingBox.ExePath);
        Assert.Equal(@"C:\cores\config.json", reloaded.Current.SingBox.ConfigPath);
        Assert.Equal(new WindowPlacement(100, 120, 1280, 800, true), reloaded.Current.WindowPlacement);
    }

    [Fact]
    public void SettingsStoreDamagedFileThrowsAndNeverOverwritesOriginal()
    {
        var settingsPath = Path.Combine(_tempDir, "settings.json");
        const string corrupted = "{ this is not valid json !!!";
        File.WriteAllText(settingsPath, corrupted);

        var ex = Assert.Throws<AppSettingsLoadException>(() => new SettingsStore(_tempDir));

        Assert.Equal(settingsPath, ex.FilePath);
        Assert.Equal(corrupted, File.ReadAllText(settingsPath));
    }

    [Fact]
    public void SettingsStoreUnsupportedSchemaVersionPreservesOriginalFile()
    {
        var settingsPath = Path.Combine(_tempDir, "settings.json");
        const string legacyJson = """{"schemaVersion": 2, "activeCore": "mihomo"}""";
        File.WriteAllText(settingsPath, legacyJson);

        Assert.Throws<AppSettingsLoadException>(() => new SettingsStore(_tempDir));
        Assert.Equal(legacyJson, File.ReadAllText(settingsPath));
    }

    [Fact]
    public void SettingsStoreOnboardingTriggerFollowsFirstLaunchAndLegacyUpgradeRules()
    {
        // Fresh empty directory triggers onboarding.
        var fresh = new SettingsStore(_tempDir);
        Assert.Equal(false, fresh.Current.OnboardingCompleted);
        Assert.True(fresh.Current.NeedsOnboarding);

        // Fresh directory with pre-populated sing-box core + config skips onboarding and selects it.
        var detectedDir = Path.Combine(_tempDir, "detected");
        Directory.CreateDirectory(detectedDir);
        File.WriteAllText(Path.Combine(detectedDir, "sing-box.exe"), "");
        File.WriteAllText(Path.Combine(detectedDir, "config.json"), "{}");
        var detected = new SettingsStore(detectedDir);
        Assert.Equal(true, detected.Current.OnboardingCompleted);
        Assert.False(detected.Current.NeedsOnboarding);
        Assert.Equal("sing-box", detected.Current.ActiveCore);

        // Existing v3 settings.json without onboardingCompleted does not nag upgraded users.
        var legacyDir = Path.Combine(_tempDir, "legacy-v3");
        Directory.CreateDirectory(legacyDir);
        File.WriteAllText(
            Path.Combine(legacyDir, "settings.json"),
            """{"schemaVersion": 3, "activeCore": "mihomo", "mihomo": {"exePath": "", "configPath": ""}, "singBox": {"exePath": "", "configPath": ""}}""");
        var legacy = new SettingsStore(legacyDir);
        Assert.Null(legacy.Current.OnboardingCompleted);
        Assert.False(legacy.Current.NeedsOnboarding);
    }

    [Fact]
    public void HostLoggerTruncateIsIdempotentAtMaxEntryLength()
    {
        var oversized = new string('x', HostLogger.MaxEntryLength + 500);
        var once = HostLogger.Truncate(oversized);
        var twice = HostLogger.Truncate(once);

        Assert.Equal(HostLogger.MaxEntryLength, once.Length);
        Assert.Equal(once, twice);
    }
}
