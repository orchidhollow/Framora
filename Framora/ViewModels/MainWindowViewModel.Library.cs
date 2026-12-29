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
        Name = MainWindowViewModel.DisplayName(Path);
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
    [ObservableProperty] private bool _active;
    public void Dispose() => Cover?.Dispose();
}

public sealed partial class MainWindowViewModel
{
    private readonly MediaCatalog _catalog;
    private readonly ClipStore _clipStore;
    public bool CanSaveProgress => CanPlay && !_suggestionFailed && CurrentOutput != null;
    private bool _catalogLoaded;
    public ObservableCollection<LibraryItem> Library { get; } = [];
    [ObservableProperty] private bool _libraryOpen = true;
    [ObservableProperty] private LibraryItem? _reference;
    [ObservableProperty] private Bitmap? _referencePreview;
    public bool HasReference => Reference != null;
    public string LibraryLabel => $"素材库  {Library.Count}";
    public static string GreenPath => Path.Combine(AppContext.BaseDirectory, "Samples", "Fox-Green.mp4");
    public static string CharacterPath => Path.Combine(AppContext.BaseDirectory, "Samples", "Fox.png");
    public static string DisplayName(string path) => path == SamplePath ? "暮色疾跑" :
        path == GreenPath ? "绿幕 · 跳跃" : path == CharacterPath ? "角色 · 小狐狸" : Path.GetFileName(path);

    private readonly Dictionary<string, ClipState> _clips = new(MediaCatalog.PathComparer);
    private readonly Dictionary<string, ClipState> _previousRanges = new(MediaCatalog.PathComparer);

    private ClipState? CaptureClip() => Source is { } source && _rendered != null
        ? new(source, _rendered, _edits, _index, FramesPanel, UnityPackage, IncludeSheet,
            Columns, Format, AnimationFps ?? _rendered.Fps) { History = _history.ToArray() }
        : null;

    private void RememberClip()
    {
        if (CaptureClip() is { } clip) _clips[clip.Source.FilePath] = clip;
    }

    [RelayCommand]
    public async Task SaveProgressAsync()
    {
        if (!CanSaveProgress || CaptureClip() is not { } clip) return;
        if (clip.Columns == null && !clip.Sheet) clip = clip with { Columns = 6 };
        await RunAsync("正在本机保存进度…", async ct =>
        {
            await Task.Run(() => _clipStore.SaveAsync(clip, ct), ct);
            StatusText = "进度已保存在本机。下次打开这条视频会恢复选段、帧编辑和播放速度。";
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
    }

    [RelayCommand] public void ToggleLibrary() => LibraryOpen = !LibraryOpen;
    [RelayCommand] public void ClearReference() => Reference = null;

    public async Task LoadLibraryAsync()
    {
        if (_catalogLoaded || !CanEdit) return;
        await RunAsync("正在打开素材库…", async ct =>
        {
            string[] builtIn = [SamplePath, GreenPath, CharacterPath];
            var stored = _catalog.Load();
            var entries = await ReadEntriesAsync(builtIn.Concat(stored).Distinct(MediaCatalog.PathComparer).ToArray(), ct);
            foreach (var entry in entries)
                Library.Add(new LibraryItem(entry, builtIn.Contains(entry.Path)));
            _catalogLoaded = true;
            UpdateLibrarySelection();
            StatusText = _api.Configuration.Notice ?? "选择视频开始截取，或将角色图添加到创作区。";
        });
    }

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
        if (!_catalogLoaded) await LoadLibraryAsync();
        if (!_catalogLoaded) return;
        var known = new HashSet<string>(Library.Where(x => !x.IsMissing).Select(x => x.Path), MediaCatalog.PathComparer);
        var fresh = input.Where(p => !known.Contains(p)).ToArray();
        int added = 0;
        bool ready = false;
        await RunAsync($"正在导入 {input.Length} 个素材…", async ct =>
        {
            var items = (await ReadEntriesAsync(fresh, ct)).Where(e => !e.Missing).ToArray();
            if (items.Length > 0)
            {
                _catalog.Save(items.Select(e => e.Path).Concat(Library.Where(x => !x.IsBuiltIn).Select(x => x.Path)));
                foreach (var item in items.Reverse())
                {
                    var old = Library.FirstOrDefault(x => MediaCatalog.PathComparer.Equals(x.Path, item.Path));
                    if (old != null) { Library.Remove(old); old.Dispose(); }
                    Library.Insert(0, new LibraryItem(item));
                }
            }
            LibraryOpen = true;
            added = items.Length;
            ready = true;
            UpdateLibrarySelection();
        });
        if (!ready) return;
        var imported = input.Select(p => Library.FirstOrDefault(x => MediaCatalog.PathComparer.Equals(x.Path, p) && !x.IsMissing))
            .OfType<LibraryItem>().ToArray();
        var selected = imported.FirstOrDefault(i => !i.IsImage) ?? imported.FirstOrDefault();
        if (selected == null) { ReportError("没有可用的素材，请检查视频、图片和 FFmpeg。"); return; }
        await ChooseAssetAsync(selected);
        if (!HasError && (selected.IsImage || Source?.FilePath == selected.Path))
            StatusText = $"新增 {added} 个素材  ·  已有 {input.Length - fresh.Length} 个  ·  不可用 {fresh.Length - added} 个。";
    }

    public async Task ChooseAssetAsync(LibraryItem item)
    {
        if (!CanEdit) return;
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
        if (!CanEdit || item.IsBuiltIn || !Library.Contains(item)) return;
        try { _catalog.Save(Library.Where(x => !x.IsBuiltIn && x != item).Select(x => x.Path)); }
        catch (Exception) { ReportError("无法更新素材库，请检查目录权限。"); return; }
        if (Reference == item) Reference = null;
        if (Source?.FilePath == item.Path) ReleaseMedia();
        _clips.Remove(item.Path);
        _previousRanges.Remove(item.Path);
        Library.Remove(item);
        item.Dispose();
        UpdateLibrarySelection();
        StatusText = "已移出素材库。源文件保留在原位置。";
    }
}
