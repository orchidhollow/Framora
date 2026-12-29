using System.Text.Json.Serialization;

namespace Framora.Services.Api;

/// <summary>只保存公开配置。KeyId 标记操作系统凭据项，不能用于 API 鉴权。</summary>
internal sealed record ApiSettings
{
    public const string OpenAiBaseUrl = "https://api.openai.com/v1";
    public const string DefaultModel = "gpt-5.4-mini";
    public const string DefaultImageModel = "gpt-image-2.5-flare";
    public string ImageModel { get; init; } = DefaultImageModel;
    public bool Enabled { get; init; }
    public string BaseUrl { get; init; } = OpenAiBaseUrl;
    public string Model { get; init; } = DefaultModel;
    public Guid? KeyId { get; init; }

    [JsonIgnore] public bool IsOpenAi => BaseUrl == OpenAiBaseUrl;
    [JsonIgnore] public string Destination => new Uri(BaseUrl).Authority;
    // 地址是凭据标识的一部分，即使配置文件被手工改写也无法带走旧密钥。
    [JsonIgnore] public string Account => $"{KeyId:N}@{BaseUrl}";

    public static string NormalizeBaseUrl(string? value)
    {
        const string invalid = "请输入完整的 HTTPS Base URL，不要包含账号、查询参数或片段。";
        var text = value?.Trim() ?? "";
        if (text.Length is 0 or > 512 || text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) ||
            text.IndexOfAny(['@', '?', '#', '\\']) >= 0 ||
            !Uri.TryCreate(text, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host) || uri.UserInfo != "")
            throw new ArgumentException(invalid);
        bool local = uri.Host is "localhost" or "127.0.0.1" or "[::1]";
        if (uri.Scheme != Uri.UriSchemeHttps && !(local && uri.Scheme == Uri.UriSchemeHttp))
            throw new ArgumentException("远程服务必须使用 HTTPS。仅本机 localhost、127.0.0.1 和 [::1] 可使用 HTTP。");
        string path = uri.AbsolutePath.TrimEnd('/');
        const string suffix = "/chat/completions";
        if (path.EndsWith(suffix, StringComparison.Ordinal)) path = path[..^suffix.Length].TrimEnd('/');
        if (path.EndsWith("/responses", StringComparison.Ordinal))
            throw new ArgumentException("请填写服务的 Base URL，当前使用 /chat/completions 接口。");
        var origin = uri.GetLeftPart(UriPartial.Authority);
        if (origin == "https://api.openai.com" && path == "") return OpenAiBaseUrl;
        return origin + path;
    }

    public static string ValidateModel(string? value)
    {
        var model = value?.Trim() ?? "";
        if (model.Length is 0 or > 200 || model.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) ||
            model.StartsWith("sk-", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请填写服务商提供的模型名，不能含空格。");
        return model;
    }

    public static string ValidateKey(string? value)
    {
        var key = value?.Trim() ?? "";
        if (key.Length is 0 or > 2048 || key.Any(c => c < 33 || c > 126))
            throw new ArgumentException("请填写有效的 API Key，无需添加 Bearer 或空格。");
        return key;
    }
}
