using System.Text.Json;

namespace Dashboard.Tests;

public sealed class AppSettingsTests : TemporaryDirectoryTest
{
    private string _directory => TestRoot;
    private sealed class Protector : ISecretProtector
    {
        public int Writes;
        public bool FailRead;
        public string Protect(string value) { Writes++; return value.Length == 0 ? "" : "test:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value)); }
        public string Unprotect(string value) => value.Length == 0 ? "" : FailRead ? throw new InvalidOperationException("unavailable")
            : System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(value[5..]));
    }
    private static CoreProfileEdit Edit(CoreProfile profile, SecretEdit? secret = null) => new()
    { ExePath = profile.ExePath, ConfigPath = profile.ConfigPath, ApiUrl = profile.ApiUrl, Secret = secret ?? new() };

    [Fact]
    public void NewDocumentHasTwoProfilesAndExplicitEmptyPreferences()
    {
        var store = new SettingsStore(_directory, new Protector());
        Assert.Equal(2, store.Current.SchemaVersion);
        Assert.Empty(store.Current.DashboardPreferences);
        Assert.NotEqual(store.Current.Profiles.Mihomo.ExePath, store.Current.Profiles.SingBox.ExePath);
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(_directory, "settings.json")));
        Assert.Equal(JsonValueKind.Object, document.RootElement.GetProperty("dashboardPreferences").ValueKind);
    }

    [Theory]
    [InlineData("{\"CoreType\":\"mihomo\"}")]
    [InlineData("{\"schemaVersion\":999}")]
    [InlineData("not-json")]
    public void UnsupportedOrDamagedDocumentIsNeverOverwritten(string original)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "settings.json");
        File.WriteAllText(path, original);
        Assert.Throws<AppSettingsLoadException>(() => new SettingsStore(_directory, new Protector()));
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task FailedCommitLeavesBothMemoryAndDiskUnchanged()
    {
        var fail = false;
        var store = new SettingsStore(_directory, new Protector(), (path, json) =>
        { if (fail) throw new IOException("disk failed"); SettingsStore.WriteAtomically(path, json); });
        var before = store.Current;
        var disk = File.ReadAllText(Path.Combine(_directory, "settings.json"));
        fail = true;
        await Assert.ThrowsAsync<IOException>(() => store.SetOptionAsync("minimizeToTray", false));
        Assert.Same(before, store.Current);
        Assert.Equal(disk, File.ReadAllText(Path.Combine(_directory, "settings.json")));
    }

    [Fact]
    public async Task ConcurrentIndependentCommitsDoNotClobberEachOther()
    {
        var store = new SettingsStore(_directory, new Protector());
        var draft = Edit(store.Current.Profiles.Mihomo) with { ApiUrl = "http://localhost:9191" };
        await Task.WhenAll(store.UpdateProfileAsync(CoreKind.Mihomo, 0, draft),
            store.SavePreferencesAsync(new Dictionary<string, string> { ["config/theme"] = "dark" }),
            store.SetOptionAsync("lightweightMode", false));
        Assert.Equal("http://localhost:9191", store.Current.Profiles.Mihomo.ApiUrl);
        Assert.Equal("dark", store.Current.DashboardPreferences["config/theme"]);
        Assert.False(store.Current.DesktopOptions.LightweightMode);
        Assert.Equal(1, store.Current.Profiles.Mihomo.Revision);
        var loaded = new SettingsStore(_directory, new Protector());
        Assert.Equal(store.Current.Profiles.Mihomo, loaded.Current.Profiles.Mihomo);
    }

    [Fact]
    public async Task SecretIsProtectedOnceAndPreferencesReuseCiphertext()
    {
        var protector = new Protector();
        var store = new SettingsStore(_directory, protector);
        await store.UpdateProfileAsync(CoreKind.Mihomo, 0, Edit(store.Current.Profiles.Mihomo,
            new() { Action = "replace", Value = "private-credential" }));
        var cipher = store.Current.Profiles.Mihomo.ProtectedSecret;
        await store.SavePreferencesAsync(new Dictionary<string, string> { ["config/theme"] = "dark" });
        await store.SetOptionAsync("lightweightMode", false);
        Assert.Equal(1, protector.Writes);
        Assert.Equal(cipher, store.Current.Profiles.Mihomo.ProtectedSecret);
        Assert.DoesNotContain("private-credential", File.ReadAllText(Path.Combine(_directory, "settings.json")));
        Assert.Equal("private-credential", new SettingsStore(_directory, protector).Current.Profiles.Mihomo.Secret);
    }

    [Fact]
    public async Task CurrentFormatCredentialFailureRequiresExplicitReplacement()
    {
        var protector = new Protector();
        var first = new SettingsStore(_directory, protector);
        await first.UpdateProfileAsync(CoreKind.Mihomo, 0, Edit(first.Current.Profiles.Mihomo, new() { Action = "replace", Value = "credential" }));
        protector.FailRead = true;
        var store = new SettingsStore(_directory, protector);
        var protectedValue = store.Current.Profiles.Mihomo.ProtectedSecret;
        Assert.True(store.Current.Profiles.Mihomo.SecretDecryptionFailed);
        await store.UpdateProfileAsync(CoreKind.Mihomo, 1, Edit(store.Current.Profiles.Mihomo));
        Assert.Equal(protectedValue, store.Current.Profiles.Mihomo.ProtectedSecret);
        Assert.True(store.Current.Profiles.Mihomo.SecretDecryptionFailed);
        await store.UpdateProfileAsync(CoreKind.Mihomo, 2, Edit(store.Current.Profiles.Mihomo, new() { Action = "replace", Value = "" }));
        Assert.False(store.Current.Profiles.Mihomo.SecretDecryptionFailed);
        Assert.Empty(store.Current.Profiles.Mihomo.ProtectedSecret);
    }

    [Fact]
    public async Task OldDraftCannotOverwriteACommittedProfile()
    {
        var store = new SettingsStore(_directory, new Protector());
        var draft = Edit(store.Current.Profiles.Mihomo);
        await store.UpdateProfileAsync(CoreKind.Mihomo, 0, draft);
        await Assert.ThrowsAsync<SettingsConflictException>(() => store.UpdateProfileAsync(CoreKind.Mihomo, 0, draft));
    }

    [Theory]
    [InlineData("file:///C:/test")]
    [InlineData("http://user:password@localhost")]
    [InlineData("http://localhost?secret=private")]
    public void ApiUrlsCannotContainCredentialsOrNonWebProtocols(string url) =>
        Assert.Throws<ArgumentException>(() => SettingsStore.NormalizeApiUrl(url));

    [Fact]
    public async Task WindowPlacementPersistsAndReloadsCleanlyAndExistingV2WithoutItLoadsAsNull()
    {
        var store = new SettingsStore(_directory, new Protector());
        Assert.Null(store.Current.WindowPlacement);

        var placement = new WindowPlacement { X = 120, Y = 80, Width = 1440, Height = 900, IsMaximized = true };
        await store.SaveWindowPlacementAsync(placement);
        Assert.Equal(placement, store.Current.WindowPlacement);

        var reloaded = new SettingsStore(_directory, new Protector());
        Assert.Equal(placement, reloaded.Current.WindowPlacement);

        // Removing the optional windowPlacement property simulates an older v2 settings.json.
        var path = Path.Combine(_directory, "settings.json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        node.AsObject().Remove("windowPlacement");
        File.WriteAllText(path, node.ToJsonString());

        var legacyV2 = new SettingsStore(_directory, new Protector());
        Assert.Null(legacyV2.Current.WindowPlacement);
    }

    [Theory]
    [InlineData("{\"x\":10,\"y\":20,\"width\":-100,\"height\":0,\"isMaximized\":true}")]
    [InlineData("{\"x\":2147483647,\"y\":20,\"width\":1200,\"height\":800,\"isMaximized\":false}")]
    [InlineData("{\"x\":10,\"y\":20,\"width\":50000,\"height\":800,\"isMaximized\":false}")]
    public void InvalidWindowPlacementDimensionsOrExtremeCoordsFallBackToNullWithoutFailingLoad(string placementJson)
    {
        _ = new SettingsStore(_directory, new Protector());
        var path = Path.Combine(_directory, "settings.json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        node.AsObject()["windowPlacement"] = System.Text.Json.Nodes.JsonNode.Parse(placementJson);
        File.WriteAllText(path, node.ToJsonString());

        var loaded = new SettingsStore(_directory, new Protector());
        Assert.Null(loaded.Current.WindowPlacement);
    }

    [Fact]
    public void UnknownFieldsInsideWindowPlacementAreStillRejected()
    {
        _ = new SettingsStore(_directory, new Protector());
        var path = Path.Combine(_directory, "settings.json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        node.AsObject()["windowPlacement"] = System.Text.Json.Nodes.JsonNode.Parse("{\"x\":10,\"y\":20,\"width\":1200,\"height\":800,\"isMaximized\":false,\"unexpected\":1}");
        var original = node.ToJsonString();
        File.WriteAllText(path, original);

        Assert.Throws<AppSettingsLoadException>(() => new SettingsStore(_directory, new Protector()));
        Assert.Equal(original, File.ReadAllText(path));
    }

}
