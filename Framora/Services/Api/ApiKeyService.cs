using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Framora.Services.Api;

/// <summary>只有用户在设置中启用后才可访问。所有请求使用独立的 Authorization 标头。</summary>
public sealed class ApiKeyService : IDisposable
{
    private readonly HttpClient _http;
    internal ApiConfiguration Configuration { get; }
    internal ApiSettings Current => Configuration.Current;

    public ApiKeyService() : this(new ApiConfiguration()) { }

    internal ApiKeyService(ApiConfiguration configuration, HttpMessageHandler? handler = null)
    {
        Configuration = configuration;
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5), ConnectTimeout = TimeSpan.FromSeconds(15)
        })
        {
            Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 48 * 1024 * 1024
        };
    }

    internal Task<bool> CheckModelsAsync(CancellationToken ct)
    {
        var settings = RequireEnabled();
        return SendAsync(settings, "models", null, 20, (root, _) =>
        {
            if (!root.TryGetProperty("data", out var entries) || entries.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("接口未返回标准模型列表，可直接尝试生成预览。");
            return entries.EnumerateArray().Any(x => x.TryGetProperty("id", out var id) && id.GetString() == settings.Model);
        }, ct);
    }

    public Task<SelectionProposal> SelectAsync(SelectionRequest request, CancellationToken ct)
    {
        var settings = RequireEnabled();
        return RequestPlanAsync(settings, SelectionProtocol.Describe(request),
            request.Storyboard is { Length: > 0 } image ? [image] : [], SelectionProtocol.Instructions,
            SelectionProtocol.JsonInstructions, "framora_selection", SelectionProtocol.ResultSchema, 1500,
            (json, key) => SelectionProtocol.ParseProposal(json, request.DurationMs, "API", key), ct);
    }

    public Task<BatchProposal> PlanBatchAsync(BatchRequest request, CancellationToken ct)
    {
        var settings = RequireEnabled();
        return RequestPlanAsync(settings, BatchProtocol.Describe(request), BatchProtocol.Boards(request),
            BatchProtocol.Instructions, BatchProtocol.JsonInstructions, "framora_batch", BatchProtocol.Schema, 6000,
            (json, key) => BatchProtocol.Parse(json, request, key), ct);
    }

    private Task<T> RequestPlanAsync<T>(ApiSettings settings, string text, byte[][] boards, string instructions,
        string example, string name, object schema, int maxTokens, Func<string, string, T> parse, CancellationToken ct)
    {
        var parts = new List<object> { new { type = "text", text } };
        parts.AddRange(boards.Select(image => new { type = "image_url", image_url = new { url = SelectionProtocol.ImageUrl(image) } }));
        object userContent = parts.Count > 1 ? parts : text;
        var body = new Dictionary<string, object> { ["model"] = settings.Model };
        if (settings.IsOpenAi)
        {
            body["response_format"] = new { type = "json_schema",
                json_schema = new { name, strict = true, schema } };
            body["store"] = false;
            body["max_completion_tokens"] = maxTokens;
        }
        else
        {
            // 部分兼容服务不接受 response_format 或 max_completion_tokens。只发公共字段。
            instructions += "\n" + example;
        }
        body["messages"] = new object[]
        {
            new { role = "system", content = instructions }, new { role = "user", content = userContent }
        };
        return SendAsync(settings, "chat/completions", JsonContent.Create(body), 100, (root, key) =>
        {
            var choice = root.GetProperty("choices")[0];
            if (choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String &&
                reason.GetString() != "stop")
                throw new InvalidDataException("接口未完成回复，请检查模型和输入。");
            var message = choice.GetProperty("message");
            if (message.TryGetProperty("refusal", out var refusal) && refusal.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(refusal.GetString()))
                throw new InvalidDataException("模型未接受本次请求，请调整描述或图片。");
            var json = message.GetProperty("content").GetString()?.Trim() ?? "";
            if (json.StartsWith("```", StringComparison.Ordinal) && json.EndsWith("```", StringComparison.Ordinal) &&
                json.IndexOf('\n') is > 0 and < 16 && json.Length > json.IndexOf('\n') + 4)
                json = json[(json.IndexOf('\n') + 1)..^3].Trim();
            return parse(json, key);
        }, ct);
    }

    internal Task<byte[]> EditImageAsync(string prompt, IReadOnlyList<byte[]> images, CancellationToken ct, bool transparent = false)
    {
        var settings = RequireEnabled();
        if (images.Count is < 1 or > 3) throw new ArgumentException("请提供一至三张参考图。");
        var content = new MultipartFormDataContent();
        content.Add(new StringContent(settings.ImageModel), "model");
        content.Add(new StringContent(prompt), "prompt");
        if (transparent) content.Add(new StringContent("transparent"), "background");
        for (int i = 0; i < images.Count; i++)
        {
            var data = new ByteArrayContent(images[i]);
            data.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            content.Add(data, images.Count == 1 ? "image" : "image[]", $"reference-{i + 1}.png");
        }
        return SendAsync(settings, "images/edits", content, 360, (root, _) =>
        {
            var entry = root.GetProperty("data")[0];
            if (entry.TryGetProperty("b64_json", out var result) && result.TryGetBytesFromBase64(out var bytes) && bytes.Length > 0)
                return bytes;
            throw new InvalidDataException("图像接口需返回 b64_json 图片。为保护密钥，不会跟随外部下载链接。");
        }, ct);
    }

    private ApiSettings RequireEnabled() => Current is { Enabled: true, KeyId: not null } settings ? settings
        : throw new InvalidOperationException("API Key 模式未启用，请先在设置中启用并保存。");

    private async Task<T> SendAsync<T>(ApiSettings settings, string operation, HttpContent? content, int seconds,
        Func<JsonElement, string, T> parse, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        using var request = new HttpRequestMessage(content == null ? HttpMethod.Get : HttpMethod.Post,
            settings.BaseUrl + "/" + operation) { Content = content };
        try
        {
            string key = await Task.Run(() => Configuration.ReadEnabledKey(settings), limit.Token).ConfigureAwait(false);
            limit.Token.ThrowIfCancellationRequested();
            if (settings != RequireEnabled()) throw new InvalidOperationException("接口设置已变更，请重试。");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new InvalidDataException(ErrorMessage(response.StatusCode, operation));
            var data = await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(data);
            try { return parse(doc.RootElement, key); }
            catch (Exception e) when (e is IndexOutOfRangeException or KeyNotFoundException or InvalidOperationException)
            { throw new InvalidDataException("接口返回格式不兼容，请检查模型及接口类型。"); }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new TimeoutException("API 请求超时。请检查网络和服务商状态。"); }
        catch (HttpRequestException)
        { throw new InvalidOperationException("无法连接到 API，请检查地址、网络和 HTTPS 证书。"); }
        catch (Exception e) when (e is FormatException or JsonException)
        { throw new InvalidDataException("接口没有返回有效的数据，请检查 Base URL 和模型名。"); }
    }

    private static string ErrorMessage(HttpStatusCode status, string operation) => (int)status switch
    {
        >= 300 and < 400 => "接口要求重定向，已拒绝转发密钥。请在设置中填写最终地址。",
        401 or 403 => "API 认证失败或权限不足，请检查密钥和模型权限。",
        429 => "API 请求过于频繁或额度不足，请查看服务商的用量限制。",
        404 or 405 when operation == "models" => "此接口不提供模型列表，仍可直接尝试生成预览。",
        400 or 404 or 405 or 422 when operation == "images/edits" => "请检查图像模型及服务商对 /images/edits 和多张参考图的支持。",
        400 or 404 or 405 or 422 => "接口拒绝了请求，请检查 Base URL、模型名及模型是否支持图片。",
        >= 500 => "API 服务暂时不可用，请稍后重试。",
        _ => $"API 请求失败（HTTP {(int)status}），请检查服务配置。"
    };

    public void Dispose() => _http.Dispose();
}
