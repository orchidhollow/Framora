using System.Text.Json;

namespace Framora.Services.Api;

internal interface IKeyVault
{
    string Description { get; }
    bool IsPersistent => true;
    string? Read(string account);
    void Add(string account, string key);
    void Delete(string account);
}

internal sealed class SessionKeyVault : IKeyVault
{
    private readonly Dictionary<string, string> _keys = new();
    public bool IsPersistent => false;
    public string Description => "仅本次运行有效，退出时清除";
    public string? Read(string account) => _keys.GetValueOrDefault(account);
    public void Add(string account, string key) => _keys.Add(account, key);
    public void Delete(string account) => _keys.Remove(account);
}

/// <summary>关闭时不读取密钥。更换密钥时先写新凭据，再原子替换配置，最后清理旧凭据。</summary>
internal sealed class ApiConfiguration
{
    private readonly IKeyVault _vault;
    private readonly string _path;
    public ApiSettings Current { get; private set; }
    public string StorageDescription => _vault.Description;
    public string? Notice { get; private set; }

    public ApiConfiguration() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Framora", "ai-settings.json"), OperatingSystem.IsMacOS() ? new MacKeychain() :
            OperatingSystem.IsWindows() ? new WindowsCredentialVault() : new SessionKeyVault()) { }

    internal ApiConfiguration(string path, IKeyVault vault)
    {
        _vault = vault;
        _path = path;
        Current = new ApiSettings();
        if (!File.Exists(_path)) return;
        try
        {
            var saved = JsonSerializer.Deserialize<ApiSettings>(File.ReadAllBytes(_path));
            if (saved == null || saved.BaseUrl != ApiSettings.NormalizeBaseUrl(saved.BaseUrl) ||
                saved.Model != ApiSettings.ValidateModel(saved.Model) ||
                saved.ImageModel != ApiSettings.ValidateModel(saved.ImageModel) || (saved.Enabled && saved.KeyId == null) ||
                saved.KeyId == Guid.Empty)
                throw new InvalidDataException();
            Current = vault.IsPersistent ? saved : saved with { Enabled = false, KeyId = null };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidDataException)
        {
            Notice = "AI 设置无法读取，API Key 模式已关闭。请重新打开设置检查。";
        }
    }

    public void Save(bool enabled, string url, string model, string? inputKey, bool forget, string imageModel = ApiSettings.DefaultImageModel)
    {
        var old = Current;
        ApiSettings next;
        string? newKey = null;
        if (!enabled)
        {
            // 关闭开关不校验、不接受未保存的表单内容，用户始终能切回 Codex。
            next = old with { Enabled = false, KeyId = forget ? null : old.KeyId };
        }
        else
        {
            var normalized = ApiSettings.NormalizeBaseUrl(url);
            var name = ApiSettings.ValidateModel(model);
            var image = ApiSettings.ValidateModel(imageModel);
            if (!string.IsNullOrEmpty(inputKey)) newKey = ApiSettings.ValidateKey(inputKey);
            if (newKey != null && (normalized.Contains(newKey, StringComparison.Ordinal) || name.Contains(newKey, StringComparison.Ordinal) || image.Contains(newKey, StringComparison.Ordinal)))
                throw new ArgumentException("请勿把密钥填入地址或模型名。");
            if (newKey == null && (forget || old.KeyId == null || old.BaseUrl != normalized))
                throw new ArgumentException("请为当前接口填写 API Key。更换地址时不能沿用原密钥。");
            next = new ApiSettings { Enabled = true, BaseUrl = normalized, Model = name, ImageModel = image,
                KeyId = newKey != null ? Guid.NewGuid() : old.KeyId };
        }
        if (newKey != null) _vault.Add(next.Account, newKey);
        try
        {
            Persist(_vault.IsPersistent ? next : next with { Enabled = false, KeyId = null });
        }
        catch
        {
            if (newKey != null) _vault.Delete(next.Account);
            throw;
        }
        Current = next;
        Notice = null;
        if (old.KeyId != null && old.KeyId != next.KeyId)
        {
            try { _vault.Delete(old.Account); }
            catch (Exception)
            {
                Notice = "设置已生效，但未能删除旧密钥。请在系统凭据管理中检查 Framora 的旧条目。";
            }
        }
    }

    public string ReadEnabledKey(ApiSettings settings)
    {
        if (!settings.Enabled || settings.KeyId == null || settings != Current)
            throw new InvalidOperationException("请先在设置中开启并保存 API Key 模式。");
        var key = _vault.Read(settings.Account);
        if (string.IsNullOrEmpty(key)) throw new InvalidOperationException("未找到当前接口的 API Key，请在设置中重新填写。");
        return ApiSettings.ValidateKey(key);
    }

    private void Persist(ApiSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(settings, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
