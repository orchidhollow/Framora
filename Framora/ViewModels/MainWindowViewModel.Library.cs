using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Framora.Models;
using Framora.Services;

namespace Framora.ViewModels;

public sealed partial class LibraryItem : ObservableObject, IDisposable
{
    internal LibraryItem(MediaEntry entry, bool builtIn = false)
    {
        Path = entry.Path;
        IsImage = entry.IsImage;
        IsBuiltIn = builtIn;
        IsMissing = entry.Missing;
        Name = MainWindowViewModel.DisplayName(Path, builtIn);
        Detail = entry.Detail;
        if (entry.Cover != null)
        {
            using var data = new MemoryStream(entry.Cover, writable: false);
            Cover = new Bitmap(data);
        }
    }
    public string Path { get; }
    public string Name { get; }
    public string Detail { get; }
    public bool IsImage { get; }
    public bool IsBuiltIn { get; }
    public bool IsMissing { get; }
    public Bitmap? Cover { get; }
    public bool CanBatch => !IsImage && !IsMissing;
    [ObservableProperty] private bool _checked;
    [ObservableProperty] private bool _active;
    public void Dispose() => Cover?.Dispose();
}

public sealed partial class MainWindowViewModel
{
    private readonly MediaCatalog _catalog;
    public bool CanSaveProgress => CanPlay && !_suggestionFailed && CurrentOutput != null;
    public ObservableCollection<LibraryItem> Library { get; } = [];
    [ObservableProperty] private bool _libraryOpen = true;
    [ObservableProperty] private LibraryItem? _reference;
    [ObservableProperty] private Bitmap? _referencePreview;
    public bool HasReference => Reference != null;
    public string LibraryLabel => $"素材库  {Library.Count}";
    private static readonly Dictionary<string, (string Name, string? Preset)> Examples = new()
    {
        ["Dusk-Run.mp4"] = ("暮色疾跑", null),
        ["Fox-Green.mp4"] = ("绿幕 · 跳跃", null),
        ["Star-Crest.mp4"] = ("星环 · 光效", "effect"),
        ["Fox-Arc.mp4"] = ("风刃 · 角色与光效", "mixed"),
        ["Fox.png"] = ("角色 · 小狐狸", null)
    };
    public static string DisplayName(string path, bool demo)
    {
        var name = Path.GetFileName(path);
        return demo && Examples.TryGetValue(name, out var item) ? item.Name : name;
    }

    private readonly Dictionary<string, ClipState> _clips = new(MediaCatalog.PathComparer);
    private readonly Dictionary<string, ClipState> _savedClips = new(MediaCatalog.PathComparer);
    private readonly Dictionary<string, ClipState> _previousRanges = new(MediaCatalog.PathComparer);

    private ClipState? CaptureClip() => Source is { } source && _rendered != null
        ? new(source, _rendered, _edits, _index, FramesPanel, UnityPackage, IncludeSheet,
            Columns, Format, AnimationFps ?? _rendered.Fps) { History = _history.ToArray(), Extras = Extras }
        : null;

    private void RememberClip()
    {
        if (CaptureClip() is { } clip) _clips[clip.Source.FilePath] = clip;
    }

    // 自动保存只比较已生效的编辑。播放指针和撤销栈不使文档变脏。
    private static ClipState Stable(ClipState state) => state with { Index = 0, History = Array.Empty<FrameEdits>() };

    internal async Task<bool> SaveWorkspaceAsync()
    {
        if (!HasProject) return true;
        if (IsBusy || _disposed || SavingSettings) return false;
        RememberClip();
        bool complete = false;
        await RunAsync("正在保存项目进度…", async ct =>
        {
            foreach (var clip in _clips.Values.ToArray())
            {
                ct.ThrowIfCancellationRequested();
                if (_savedClips.GetValueOrDefault(clip.Source.FilePath) == Stable(clip)) continue;
                if (clip.Sheet && (clip.Columns is not (>= 1 and <= 32) || decimal.Truncate(clip.Columns.Value) != clip.Columns))
                    throw new InvalidOperationException($"请先检查「{Path.GetFileName(clip.Source.FilePath)}」的精灵图列数。");
                clip.Source.EnsureUnchanged();
                await _clipStore.SaveAsync(clip with { Columns = clip.Sheet ? clip.Columns : 6 }, ct);
                _savedClips[clip.Source.FilePath] = Stable(clip);
            }
            ct.ThrowIfCancellationRequested();
            if (Source is { } current) Project.RememberActive(current.FilePath);
            complete = true;
            StatusText = "项目进度已保存。";
        });
        return complete;
    }

    [RelayCommand]
    public async Task SaveProgressAsync()
    {
        if (!CanSaveProgress || CaptureClip() is not { } clip) return;
        if (clip.Columns == null && !clip.Sheet) clip = clip with { Columns = 6 };
        await RunAsync("正在本机保存进度…", async ct =>
        {
            await Task.Run(() => _clipStore.SaveAsync(clip, ct), ct);
            _savedClips[clip.Source.FilePath] = Stable(clip);
            Project.RememberActive(clip.Source.FilePath);
            StatusText = "进度已保存在项目中。下次打开这条视频会恢复选段、帧编辑和播放速度。";
        });
    }

    partial void OnReferenceChanged(LibraryItem? value)
    {
        if (value == null)
        {
            var old = ReferencePreview;
            ReferencePreview = null;
            _referencePng = null;
            old?.Dispose();
        }
        OnPropertyChanged(nameof(HasReference));
        RefreshArtActions();
        UpdateLibrarySelection();
    }

    private void UpdateLibrarySelection()
    {
        foreach (var item in Library)
            item.Active = IsCreateMode ? item == Reference : MediaCatalog.PathComparer.Equals(item.Path, Source?.FilePath);
        OnPropertyChanged(nameof(LibraryLabel));
        RefreshBatch();
    }

    [RelayCommand] public void ToggleLibrary() => LibraryOpen = !LibraryOpen;
    [RelayCommand] public void ClearReference() => Reference = null;

    private async Task<MediaEntry[]> ReadEntriesAsync(string[] paths, CancellationToken ct)
    {
        var entries = new MediaEntry[paths.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, paths.Length), new ParallelOptions
            { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (i, token) =>
        {
            try { entries[i] = await MediaCatalog.InspectAsync(paths[i], _extractor, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { entries[i] = new(paths[i], MediaCatalog.IsImage(paths[i]), "不可用", null, true); }
        });
        ct.ThrowIfCancellationRequested();
        return entries;
    }

    public async Task ImportAsync(IEnumerable<string> paths)
    {
        if (!CanEdit) return;
        var input = paths.Where(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p))
            .Select(Path.GetFullPath).Distinct(MediaCatalog.PathComparer).ToArray();
        if (input.Length == 0) { ReportError("请选择本机视频或图片。"); return; }
        if (!HasProject) { await HandleFilesAsync(input); return; }
        if (input.Length == 2 && input.FirstOrDefault(p => Path.GetFileName(p) == "sprite.png") is { } sheet &&
            input.Contains(Path.ChangeExtension(sheet, ".json"), MediaCatalog.PathComparer))
        {
            await PrepareSequenceAsync([sheet]);
            return;
        }
        if (input.Any(SequenceImporter.IsZip))
        {
            if (input.Length > 1) ReportError("请将 ZIP 单独导入为序列。");
            else await PrepareSequenceAsync(input);
            return;
        }
        int added = 0, valid = 0;
        var imported = new List<LibraryItem>();
        await RunAsync($"正在复制 {input.Length} 个素材到项目…", async ct =>
        {
            var entries = (await ReadEntriesAsync(input, ct)).Where(e => !e.Missing).ToArray();
            valid = entries.Length;
            var items = await Project.ImportAsync(entries, ct);
            foreach (var entry in items)
            {
                var item = Library.FirstOrDefault(x => MediaCatalog.PathComparer.Equals(x.Path, entry.Path));
                if (item == null || item.IsMissing)
                {
                    if (item != null) { Library.Remove(item); item.Dispose(); }
                    item = new LibraryItem(entry, IsDemoFile(entry.Path));
                    WatchItem(item);
                    Library.Insert(added++, item);
                }
                imported.Add(item);
            }
            LibraryOpen = true;
            TrackProject();
            UpdateLibrarySelection();
        });
        if (HasError || (imported.Count == 0 && StatusText.StartsWith("已取消"))) return;
        var selected = imported.FirstOrDefault(i => !i.IsImage) ?? imported.FirstOrDefault();
        if (selected == null) { ReportError("没有可用的素材，请检查格式、目录读取权限和 FFmpeg，确认文件已下载到本机。"); return; }
        await ChooseAssetAsync(selected);
        if (!HasError && (selected.IsImage || Source?.FilePath == selected.Path))
            StatusText = $"新增 {added} 个素材  ·  已有 {valid - added} 个  ·  不可用 {input.Length - valid} 个。";
    }

    public async Task ChooseAssetAsync(LibraryItem item)
    {
        if (!CanEdit || !HasProject || !Library.Contains(item)) return;
        try { Project.Relative(item.Path); }
        catch (Exception e) { ReportError(e.Message); return; }
        if (!File.Exists(item.Path)) { ReportError("源文件已移动，请重新导入。"); return; }
        if (item.IsImage)
        {
            await RunAsync("正在读取角色图…", async ct =>
            {
                var preview = await MediaCatalog.LoadImageAsync(item.Path, 1536, ct);
                ct.ThrowIfCancellationRequested();
                using var stream = new MemoryStream(preview, writable: false);
                var old = ReferencePreview;
                ReferencePreview = new Bitmap(stream);
                _referencePng = preview;
                old?.Dispose();
                SetMode("create");
                Reference = item;
                ShareStoryboard = false;
                StatusText = "角色图已选中。点击生成前不会发送图片。";
            });
        }
        else
        {
            if (Source != null && item.Path == Source.FilePath && IsFresh)
            {
                try { Source.EnsureUnchanged(); ChooseMode("range"); return; }
                catch (InvalidOperationException) { /* 用户重新选入了已替换的文件，重新读取。 */ }
            }
            await OpenAsync(item.Path);
        }
    }

    public void RemoveAsset(LibraryItem item)
    {
        if (!CanEdit || !Library.Contains(item)) return;
        try { Project.Save(Library.Where(x => x != item).Select(x => x.Path)); TrackProject(); }
        catch (Exception) { ReportError("无法更新素材库，请检查目录权限。"); return; }
        if (Reference == item) Reference = null;
        if (Source?.FilePath == item.Path) ReleaseMedia();
        _clips.Remove(item.Path);
        _savedClips.Remove(item.Path);
        _previousRanges.Remove(item.Path);
        Library.Remove(item);
        item.Dispose();
        UpdateLibrarySelection();
        StatusText = "已移出素材库。文件仍保留在项目目录中。";
    }
}
