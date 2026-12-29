using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Framora.Services.Api;

namespace Framora.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly ApiKeyService _api;
    private int _connectionGeneration;
    [ObservableProperty] private bool _isSettingsOpen;
    [ObservableProperty] private bool _savingSettings;
    [ObservableProperty] private bool _draftEnabled;
    [ObservableProperty] private string _draftBaseUrl = "";
    [ObservableProperty] private string _draftModel = "";
    [ObservableProperty] private string _draftImageModel = "";
    [ObservableProperty] private string _draftKey = "";
    [ObservableProperty] private bool _forgetKey;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSettingsError))] private string _settingsError = "";

    public bool HasSettingsError => !string.IsNullOrEmpty(SettingsError);
    public bool ApiMode => _api.Current.Enabled;
    public bool CanUseEditor => !IsSettingsOpen && !IsConfirming && !IsReviewingArtwork && !SequenceDialog;
    public string AssistantTitle => ApiMode ? "API 助手" : "Codex 助手";
    public string ProviderLabel => ApiMode ? $"{_api.Current.Destination}  ·  {(BatchOpen || IsSelectionMode ? _api.Current.Model : _api.Current.ImageModel)}" : "本机 Codex";
    public string ProviderName => ApiMode ? "API" : "Codex";
    public string ApiStorage => _api.Configuration.StorageDescription;
    public bool SavedKeyExists => _api.Current.KeyId != null;
    public string KeyHint
    {
        get
        {
            if (SavedKeyExists && !ForgetKey)
            {
                try
                {
                    if (ApiSettings.NormalizeBaseUrl(DraftBaseUrl) == _api.Current.BaseUrl)
                        return "已保存，留空继续使用";
                }
                catch (ArgumentException) { }
                return "更换接口后请重新输入密钥";
            }
            return "粘贴此服务的 API Key";
        }
    }

    partial void OnIsSettingsOpenChanged(bool value) => RefreshActions();
    partial void OnDraftBaseUrlChanged(string value)
    {
        DraftKey = "";
        SettingsError = "";
        OnPropertyChanged(nameof(KeyHint));
    }
    partial void OnDraftEnabledChanged(bool value)
    {
        if (!value) DraftKey = "";
        SettingsError = "";
    }
    partial void OnForgetKeyChanged(bool value)
    {
        if (value) { DraftEnabled = false; DraftKey = ""; }
        OnPropertyChanged(nameof(KeyHint));
    }

    [RelayCommand]
    public void OpenSettings()
    {
        if (!CanEdit) return;
        Pause();
        var current = _api.Current;
        DraftKey = "";
        ForgetKey = false;
        DraftEnabled = current.Enabled;
        DraftBaseUrl = current.BaseUrl;
        DraftModel = current.Model;
        DraftImageModel = current.ImageModel;
        SettingsError = _api.Configuration.Notice ?? "";
        OnPropertyChanged(nameof(SavedKeyExists));
        OnPropertyChanged(nameof(KeyHint));
        IsSettingsOpen = true;
    }

    [RelayCommand]
    public void RestoreOfficial()
    {
        DraftBaseUrl = ApiSettings.OpenAiBaseUrl;
        DraftModel = ApiSettings.DefaultModel;
        DraftImageModel = ApiSettings.DefaultImageModel;
    }

    [RelayCommand]
    public void CloseSettings()
    {
        if (SavingSettings) return;
        DraftKey = "";
        IsSettingsOpen = false;
    }

    [RelayCommand]
    public async Task SaveSettingsAsync()
    {
        if (!IsSettingsOpen || SavingSettings) return;
        SettingsError = "";
        SavingSettings = true;
        try
        {
            await Task.Run(() => _api.Configuration.Save(DraftEnabled, DraftBaseUrl, DraftModel,
                DraftKey, ForgetKey, DraftImageModel));
        }
        catch (ArgumentException e) { SettingsError = e.Message; return; }
        catch (InvalidOperationException e) { SettingsError = e.Message; return; }
        catch (Exception) { SettingsError = "未能保存设置，请检查应用数据目录和系统凭据权限。"; return; }
        finally { SavingSettings = false; }
        if (_disposed) return;
        CloseSettings();
        ShareStoryboard = false;
        foreach (var property in new[] { nameof(ApiMode), nameof(AssistantTitle), nameof(ProviderLabel), nameof(ProviderName),
                     nameof(SavedKeyExists), nameof(KeyHint), nameof(ArtCost) })
            OnPropertyChanged(property);
        AssistantText = ApiMode ? "已启用独立 API 计费。点击「测试连接」可查询模型列表。" : "按动作选段时，勾选「参考画面」再描述动作。";
        HasError = _api.Configuration.Notice != null;
        StatusText = _api.Configuration.Notice ?? (ApiMode
            ? $"已保存 API 设置  ·  {ProviderLabel}。尚未向服务商发送请求。"
            : "API Key 模式已关闭，使用本机 Codex。");
        await InitializeAssistantAsync();
    }

    public Task InitializeAssistantAsync()
    {
        if (!ApiMode) return DetectCodexAsync();
        ++_connectionGeneration;
        Connected = true;
        ConnectionText = "测试连接";
        ConnectionHint = "向已保存的接口请求 /models，不发送图片或文字描述。";
        return Task.CompletedTask;
    }

    [RelayCommand]
    public async Task ConnectAsync()
    {
        if (!CanEdit) return;
        if (!ApiMode) { await DetectCodexAsync(); return; }
        await RunAsync("正在查询模型列表…", async ct =>
        {
            var found = await _api.CheckModelsAsync(ct);
            ConnectionText = found ? "已验证" : "测试连接";
            StatusText = found ? $"服务已返回模型 {_api.Current.Model}。尚未生成内容。"
                : "接口已响应，模型列表中未找到所填模型。部分服务不公开全部模型。";
            AssistantText = StatusText;
        });
        if (HasError) { ConnectionText = "测试连接"; AssistantText = StatusText; }
    }
}
