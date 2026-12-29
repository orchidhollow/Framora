using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Framora.Services;

namespace Framora.ViewModels;

public sealed partial class MainWindowViewModel
{
    private ProjectWorkspace? _project;
    private ProjectWorkspace Project => _project ?? throw new InvalidOperationException("请先打开一个项目。");
    private ClipStore _clipStore => new(Project.DirectoryPath("Drafts"), Project);
    private string[] _waitingFiles = [];
    [ObservableProperty] private string _newName = "";
    [ObservableProperty] private string _projectParent = DefaultParent();
    public ObservableCollection<RecentProject> RecentProjects { get; } = [];
    public bool HasRecent => RecentProjects.Count > 0;
    public bool HasProject => _project != null;
    public string ProjectName => _project?.Name ?? "";
    public string ProjectFolder => _project?.Root ?? "";
    public bool HasLegacy => _catalog.HasLegacy;
    public bool PendingImport => _waitingFiles.Length > 0;
    public string PendingText => $"新建后将导入 {_waitingFiles.Length} 个素材";
    public string WorkspaceTitle => HasProject ? $"{ProjectName}   ·   Framora" : "Framora";

    private static string DefaultParent()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Path.Combine(string.IsNullOrWhiteSpace(docs) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : docs,
            "Framora");
    }

    private void ReloadRecent()
    {
        RecentProjects.Clear();
        try { foreach (var project in _catalog.Recent()) RecentProjects.Add(project); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { ReportError("无法读取最近项目。可以手动打开项目文件夹。"); }
        OnPropertyChanged(nameof(HasRecent));
    }

    public void ForgetRecent(RecentProject item)
    {
        if (!CanEdit) return;
        try { _catalog.Forget(item); ReloadRecent(); }
        catch (Exception) { ReportError("无法更新最近项目。"); }
    }

    private void TrackProject()
    {
        try { _catalog.Track(Project); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { ReportError("项目已在本地，最近项目列表无法更新。"); }
    }

    private void NotifyProject()
    {
        foreach (string name in new[] { nameof(HasProject), nameof(ProjectName), nameof(ProjectFolder),
                     nameof(WorkspaceTitle), nameof(PendingImport), nameof(PendingText), nameof(GeneratedDirectory) })
            OnPropertyChanged(name);
        UpdateLibrarySelection();
        RefreshActions();
    }

    public async Task HandleFilesAsync(string[] paths)
    {
        if (!CanEdit || paths.Length == 0) return;
        if (HasProject) { await ImportAsync(paths); return; }
        if (paths.Length == 1 && (Directory.Exists(paths[0]) || Path.GetFileName(paths[0]) == ProjectWorkspace.ManifestName))
        {
            await OpenProjectAsync(paths[0]);
            return;
        }
        _waitingFiles = paths.Where(File.Exists).ToArray();
        if (_waitingFiles.Length > 0 && string.IsNullOrWhiteSpace(NewName))
            NewName = Path.GetFileNameWithoutExtension(_waitingFiles[0]);
        HasError = false;
        StatusText = PendingImport ? "确认项目名称和位置后创建项目。" : "请拖入项目文件夹或视频文件。";
        NotifyProject();
    }

    [RelayCommand]
    public void ClearPending()
    {
        _waitingFiles = [];
        StatusText = "可拖入项目文件夹或素材。";
        NotifyProject();
    }

    [RelayCommand]
    public async Task CreateProjectAsync(string? mode = null)
    {
        if (HasProject || !CanEdit) return;
        var demo = mode == "demo";
        string name = demo ? "狐狸动画示例" : NewName;
        if (demo && !string.IsNullOrWhiteSpace(ProjectParent))
        {
            for (int i = 2; Directory.Exists(Path.Combine(ProjectParent, name)); ++i) name = $"狐狸动画示例 {i}";
        }
        var files = demo ? new[] { SamplePath, GreenPath, CharacterPath } : _waitingFiles;
        await RunAsync("正在创建项目…", ct =>
        {
            ct.ThrowIfCancellationRequested();
            _project = ProjectWorkspace.Create(ProjectParent, name, demo);
            PrepareWorkspace();
            return Task.CompletedTask;
        });
        if (HasProject && files.Length > 0) await ImportAsync(files);
    }

    private void PrepareWorkspace()
    {
        LibraryOpen = true;
        OutputDirectory = Path.Combine(ProjectFolder, "Exports");
        _waitingFiles = [];
        NewName = "";
        TrackProject();
        if (!HasError) StatusText = _api.Configuration.Notice ?? (Library.Count > 0
            ? "选择视频开始截取，或选择图片制作角色动画。" : "拖入视频、动画或角色图，素材会复制到此项目。");
        NotifyProject();
    }

    public async Task OpenProjectAsync(string path)
    {
        if (HasProject || !CanEdit) return;
        await RunAsync("正在读取项目素材…", async ct =>
        {
            var workspace = ProjectWorkspace.Open(path);
            var entries = await ReadEntriesAsync(workspace.Paths, ct);
            ct.ThrowIfCancellationRequested();
            _project = workspace;
            foreach (var entry in entries)
            {
                var item = new LibraryItem(entry, IsDemoFile(entry.Path));
                WatchItem(item);
                Library.Add(item);
            }
            PrepareWorkspace();
        });
        if (Library.FirstOrDefault(i => !i.IsImage && !i.IsMissing) is { } item) await ChooseAssetAsync(item);
    }

    [RelayCommand]
    public async Task ImportLegacyAsync()
    {
        if (!CanEdit || !HasProject) return;
        try { await ImportAsync(_catalog.Load()); }
        catch (Exception e) { ReportError(e.Message); }
    }

    [RelayCommand]
    public async Task ProjectHomeAsync()
    {
        if (!CanEdit || !HasProject) return;
        RememberClip();
        await RunAsync("正在保存项目进度…", async ct =>
        {
            foreach (var clip in _clips.Values)
            {
                if (clip.Columns == null && clip.Sheet) throw new InvalidOperationException("请先检查精灵图列数。");
                if (!File.Exists(clip.Source.FilePath)) continue;
                try { clip.Source.EnsureUnchanged(); }
                catch (InvalidOperationException) { continue; }
                await _clipStore.SaveAsync(clip with { Columns = clip.Columns ?? 6 }, ct);
            }
            ClearArtwork();
            Reference = null;
            ReleaseMedia();
            SetMode("range");
            _prompts.Clear();
            Prompt = "";
            ShareStoryboard = false;
            AssistantText = "按动作选段时，勾选「参考画面」再描述动作。";
            _clips.Clear();
            _previousRanges.Clear();
            foreach (var item in Library) item.Dispose();
            Library.Clear();
            _project = null;
            OutputDirectory = "";
            ConfirmationText = "";
            ReloadRecent();
            StatusText = "已保存项目进度。";
            NotifyProject();
        });
    }

    private bool IsDemoFile(string path) => _project?.Demo == true &&
        Path.GetFileName(path) is "Dusk-Run.mp4" or "Fox-Green.mp4" or "Fox.png";
}
