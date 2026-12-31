using System.Net;
using System.Text;
using System.Text.Json;
using Framora.Services;
using Framora.Services.Api;
using Xunit;

namespace Framora.Tests;

public class ApiServiceTests
{
    private const string TestKey = "synthetic-input-only";
    internal const string Proposal = """
        {"action":"preview","startMs":1000,"endMs":3000,"fps":12,"format":"png",
         "includeSheet":true,"columns":6,"explanation":"中间两秒"}
        """;
    private static readonly SelectionRequest Selection = new("截取两秒", 4000, 24, new(0, 4000, 12), new("png", false, 6));

    [Fact]
    public async Task NoCredentialReadOrNetworkBeforeActivationOrAfterDisable()
    {
        using var temp = new ScratchDirectory();
        var vault = new FakeVault();
        var config = new ApiConfiguration(Path.Combine(temp.Folder, "cfg.json"), vault);
        var handler = new FakeApi();
        using var api = new ApiKeyService(config, handler);
        async Task Blocked()
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => api.SelectAsync(Selection, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => api.CheckModelsAsync(default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => api.EditImageAsync("修复", [new byte[1]], default));
            Assert.Equal(0, handler.Calls);
            Assert.Equal(0, vault.Reads);
        }
        await Blocked();
        config.Save(true, ApiSettings.OpenAiBaseUrl, ApiSettings.DefaultModel, TestKey, false);
        Assert.Equal(0, handler.Calls);
        config.Save(false, "", "", null, false);
        await Blocked();
    }

    [Fact]
    public async Task OfficialAndCompatibleUseOnlyTheirOwnKeyAndOnlyAuthorizedImages()
    {
        using var temp = new ScratchDirectory();
        var config = new ApiConfiguration(Path.Combine(temp.Folder, "cfg.json"), new FakeVault());
        var handler = new FakeApi();
        using var api = new ApiKeyService(config, handler);
        config.Save(true, ApiSettings.OpenAiBaseUrl, ApiSettings.DefaultModel, TestKey, false);
        Assert.True(await api.CheckModelsAsync(default));
        Assert.Equal("https://api.openai.com/v1/models", handler.Address);
        Assert.Empty(handler.Body);
        var plan = await api.SelectAsync(Selection, default);
        Assert.Equal(1000, plan.Range.StartMs);
        Assert.Equal("Bearer " + TestKey, handler.Auth);
        Assert.Equal("https://api.openai.com/v1/chat/completions", handler.Address);
        Assert.DoesNotContain(TestKey, handler.Body);
        Assert.DoesNotContain("image_url", handler.Body);
        using var official = JsonDocument.Parse(handler.Body);
        Assert.True(official.RootElement.GetProperty("response_format").GetProperty("json_schema").GetProperty("strict").GetBoolean());
        Assert.False(official.RootElement.GetProperty("store").GetBoolean());
        config.Save(true, "https://api.example/extra/v1/", "id/other", "other-input", false, "img-model");
        handler.Content = "```json\n" + Proposal + "\n```";
        await api.SelectAsync(Selection with { Storyboard = [96, 10, 32] }, default);
        Assert.Equal("Bearer other-input", handler.Auth);
        Assert.Equal("https://api.example/extra/v1/chat/completions", handler.Address);
        using var other = JsonDocument.Parse(handler.Body);
        Assert.False(other.RootElement.TryGetProperty("response_format", out _));
        Assert.Equal("id/other", other.RootElement.GetProperty("model").GetString());
        Assert.StartsWith("data:image/jpeg;base64,", other.RootElement.GetProperty("messages")[1].GetProperty("content")[1]
            .GetProperty("image_url").GetProperty("url").GetString());
        Assert.Equal(new byte[] { 1, 2, 3 }, await api.EditImageAsync("保持姿势", [[33], [34]], default));
        Assert.Equal("https://api.example/extra/v1/images/edits", handler.Address);
        Assert.Contains("img-model", handler.Body);
        Assert.Contains("reference-2.png", handler.Body);
        Assert.DoesNotContain("other-input", handler.Body);
        Assert.DoesNotContain("background", handler.Body);
        await api.EditImageAsync("按动作图套用", [[33], [34]], default, transparent: true);
        Assert.Contains("transparent", handler.Body);
        Assert.Contains("background", handler.Body);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(307)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(200)]
    public async Task NetworkFailuresAndReflectedSecretsAreNeverDisplayedOrRetried(int status)
    {
        using var temp = new ScratchDirectory();
        var config = new ApiConfiguration(Path.Combine(temp.Folder, "cfg.json"), new FakeVault());
        var handler = new FakeApi { Code = (HttpStatusCode)status, Content = Proposal.Replace("中间两秒", TestKey) };
        using var api = new ApiKeyService(config, handler);
        config.Save(true, ApiSettings.OpenAiBaseUrl, ApiSettings.DefaultModel, TestKey, false);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => api.SelectAsync(Selection, default));
        Assert.DoesNotContain(TestKey, error.ToString());
        Assert.Equal(1, handler.Calls);
    }
}

internal sealed class FakeApi : HttpMessageHandler
{
    internal int Calls;
    internal byte[] Image = [1, 2, 3];
    internal string Auth = "", Address = "", Body = "";
    internal string Content = ApiServiceTests.Proposal;
    internal HttpStatusCode Code = HttpStatusCode.OK;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Calls++;
        Address = request.RequestUri!.AbsoluteUri;
        Auth = request.Headers.Authorization!.ToString();
        Body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(token);
        var json = Address.EndsWith("/models", StringComparison.Ordinal)
            ? JsonSerializer.Serialize(new { data = new[]{ new { id = ApiSettings.DefaultModel } } })
            : Address.EndsWith("/images/edits", StringComparison.Ordinal)
            ? JsonSerializer.Serialize(new { data = new[] { new { b64_json = Convert.ToBase64String(Image) } } })
            : JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "stop", message = new { content = Content } } } });
        return new HttpResponseMessage(Code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
