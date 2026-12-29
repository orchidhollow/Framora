using System.Text.Json;
using Framora.Services;
using Framora.Services.Api;
using Xunit;

namespace Framora.Tests;

public class ApiConfigurationTests
{
    [Theory]
    [InlineData("  https://API.OPENAI.COM/v1/ ", "https://api.openai.com/v1")]
    [InlineData("https://api.openai.com", "https://api.openai.com/v1")]
    [InlineData("https://compatible.example/gateway/v1/chat/completions", "https://compatible.example/gateway/v1")]
    [InlineData("http://localhost:6080/v1", "http://localhost:6080/v1")]
    [InlineData("http://127.0.0.1:8000/v1/", "http://127.0.0.1:8000/v1")]
    [InlineData("http://[::1]:8000/v1", "http://[::1]:8000/v1")]
    public void NormalizesEndpoint(string input, string expected) => Assert.Equal(expected, ApiSettings.NormalizeBaseUrl(input));

    [Theory]
    [InlineData("http://remote.example/v1")]
    [InlineData("http://localhost.example/v1")]
    [InlineData("https://u:p@example.test/v1")]
    [InlineData("https://api.example/v1?token=invalid")]
    [InlineData("file:///tmp/local")]
    [InlineData("https://api.example/v1#fragment")]
    [InlineData("https://api.example/v1/responses")]
    [InlineData("not a URL")]
    public void RejectsUnsafeOrUnsupportedEndpoints(string input) =>
        Assert.Throws<ArgumentException>(() => ApiSettings.NormalizeBaseUrl(input));

    [Fact]
    public void ExplicitActivationPersistenceDisableAndForgetAreDistinct()
    {
        using var temp = new ScratchDirectory();
        var path = Path.Combine(temp.Folder, "cfg.json");
        var vault = new FakeVault();
        var config = new ApiConfiguration(path, vault);
        const string url = "https://test.example/ai/v1";
        const string value = "unit-test-credential";
        Assert.False(config.Current.Enabled);
        Assert.Throws<InvalidOperationException>(() => config.ReadEnabledKey(config.Current));
        Assert.Throws<ArgumentException>(() => config.Save(true, url, "model-1", "", false));
        Assert.False(File.Exists(path));
        config.Save(true, url, "vendor/model", value, false);
        Assert.DoesNotContain(value, File.ReadAllText(path));
        Assert.Equal(0, vault.Reads);
        var restarted = new ApiConfiguration(path, vault);
        Assert.True(restarted.Current.Enabled);
        Assert.Equal(0, vault.Reads);
        Assert.Equal(value, restarted.ReadEnabledKey(restarted.Current));
        Assert.Throws<ArgumentException>(() => restarted.Save(true, url + "/new", "model", "", false));
        var old = restarted.Current;
        restarted.Save(false, "ignored", "ignored", "ignored", false);
        Assert.False(restarted.Current.Enabled);
        Assert.Throws<InvalidOperationException>(() => restarted.ReadEnabledKey(old));
        Assert.Equal(1, vault.Reads);
        Assert.Single(vault.Keys);
        restarted.Save(true, url, "other:model", "", false);
        Assert.Equal(value, restarted.ReadEnabledKey(restarted.Current));
        restarted.Save(true, url, "other:model", "unit-test-rotated", false);
        Assert.Single(vault.Keys);
        Assert.Equal("unit-test-rotated", restarted.ReadEnabledKey(restarted.Current));
        restarted.Save(false, "", "", null, true);
        Assert.Empty(vault.Keys);
        Assert.Null(new ApiConfiguration(path, vault).Current.KeyId);
    }

    [Fact]
    public void ModifiedAddressCannotReuseStoredKeyAndInvalidSettingsDefaultOff()
    {
        using var temp = new ScratchDirectory();
        var path = Path.Combine(temp.Folder, "cfg.json");
        var vault = new FakeVault();
        var config = new ApiConfiguration(path, vault);
        config.Save(true, ApiSettings.OpenAiBaseUrl, "example", "test-value", false);
        File.WriteAllText(path, JsonSerializer.Serialize(config.Current with { BaseUrl = "https://other.example/v1" }));
        var modified = new ApiConfiguration(path, vault);
        Assert.Throws<InvalidOperationException>(() => modified.ReadEnabledKey(modified.Current));
        File.WriteAllText(path, "{bad");
        var broken = new ApiConfiguration(path, vault);
        Assert.False(broken.Current.Enabled);
        Assert.NotNull(broken.Notice);
    }

    [Fact]
    public void TestItemInNativeCredentialStorageRoundTripsAndIsDeleted()
    {
        IKeyVault vault = OperatingSystem.IsMacOS() ? new MacKeychain() :
            OperatingSystem.IsWindows() ? new WindowsCredentialVault() : new SessionKeyVault();
        string slot = $"framora-test-{Guid.NewGuid():N}@https://unit.invalid/v1";
        string value = $"test-fixture-{Guid.NewGuid():N}";
        Assert.Null(vault.Read(slot));
        try
        {
            vault.Add(slot, value);
            Assert.Equal(value, vault.Read(slot));
        }
        finally { vault.Delete(slot); }
        Assert.Null(vault.Read(slot));
    }
}

internal sealed class FakeVault : IKeyVault
{
    public readonly Dictionary<string,string> Keys = new();
    public int Reads;
    public string Description => "测试凭据库";
    public string? Read(string account) { Reads++; return Keys.GetValueOrDefault(account); }
    public void Add(string account, string key) => Keys.Add(account, key);
    public void Delete(string account) => Keys.Remove(account);
}
