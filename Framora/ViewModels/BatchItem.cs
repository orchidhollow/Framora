using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Framora.Models;
using Framora.Services;

namespace Framora.ViewModels;

public sealed partial class BatchItem(LibraryItem item) : ObservableObject, IDisposable
{
    private Bitmap[] _frames = [];
    public LibraryItem Item { get; } = item;
    public string Name => Item.Name;
    internal BatchPreview? Snapshot { get; private set; }
    internal (VideoInfo Source, BatchStep Step)? Plan { get; private set; }
    public bool CanAdjust => Plan != null;
    public bool Ready => Snapshot != null;
    public string Summary => Snapshot?.RangeText ?? $"{Item.Detail}    ·    原素材";
    public string Details => Snapshot?.OutputText ?? "";
    [ObservableProperty] private string _note = "";
    [ObservableProperty] private Bitmap? _thumbnail = item.Cover;

    internal void Failed(VideoInfo source, BatchStep step, string error)
    {
        Reset();
        Plan = (source, step);
        Note = error;
        Refresh();
    }

    internal void Load(BatchPreview preview)
    {
        var frames = new List<Bitmap>();
        try
        {
            foreach (var bytes in preview.Images)
            {
                using var stream = new MemoryStream(bytes, writable: false);
                frames.Add(new Bitmap(stream));
            }
        }
        catch
        {
            foreach (var frame in frames) frame.Dispose();
            throw;
        }
        Reset();
        Plan = (preview.Source, preview.Step);
        _frames = frames.ToArray();
        Snapshot = preview with { Images = [] };
        Note = preview.Note;
        Thumbnail = _frames[0];
        Refresh();
    }

    public void Tick(double seconds)
    {
        if (Snapshot is not { } preview || _frames.Length == 0) return;
        double phase = seconds * preview.Step.PlaybackFps % preview.Count / preview.Count;
        Thumbnail = _frames[Math.Min(_frames.Length - 1, (int)(phase * _frames.Length))];
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(CanAdjust));
        OnPropertyChanged(nameof(Ready));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Details));
    }

    internal void Reset()
    {
        Thumbnail = Item.Cover;
        foreach (var bitmap in _frames) bitmap.Dispose();
        _frames = [];
        Plan = null;
        Snapshot = null;
        Note = "";
        Refresh();
    }

    public void Dispose() => Reset();
}

public sealed partial class BatchForm : ObservableObject
{
    [ObservableProperty] private string _prompt = "";
    [ObservableProperty] private bool _boards;
    [ObservableProperty] private string _portion = "最后";
    [ObservableProperty] private decimal? _seconds = 2;
    [ObservableProperty] private decimal? _fps = 12;
    [ObservableProperty] private string _key = "保留原背景";
    [ObservableProperty] private bool _loop;
    [ObservableProperty] private bool _deduplicate;
    [ObservableProperty] private bool _includeSheet = true;
    [ObservableProperty] private decimal? _columns = 6;
    [ObservableProperty] private bool _unity;
    [ObservableProperty] private decimal? _size = 0;
    [ObservableProperty] private string _extra = "不附加";
    public string[] Portions { get; } = ["全片", "最后", "开头"];
    public string[] Keys { get; } = ["保留原背景", "自动抠图", "绿幕", "蓝幕", "黑底", "白底", "半透明特效", "角色 + 特效"];
    public string[] ExtraTypes { get; } = ["不附加", "ZIP", "GIF", "APNG", "WebM", "MP4 黑底", "MOV 透明", "SVG 像素序列"];
    public bool NeedsDuration => Portion != "全片";
    public string Privacy => Boards ? "发送素材名、参数、指令和每段的 12 格分镜" : "只发素材名、参数和指令，不发画面";

    partial void OnBoardsChanged(bool value) => OnPropertyChanged(nameof(Privacy));
    partial void OnPortionChanged(string value) => OnPropertyChanged(nameof(NeedsDuration));

    internal static BatchForm From(BatchStep step)
    {
        var form = new BatchForm
        {
            Portion = "全片", Fps = step.Fps, Size = step.Size, Loop = step.Loop, Deduplicate = step.Deduplicate,
            IncludeSheet = step.IncludeSheet, Columns = step.Columns, Unity = step.Unity
        };
        form.Key = form.Keys[Array.IndexOf(BatchProtocol.Keys, step.Key)];
        form.Extra = form.ExtraTypes[Array.IndexOf(BatchProtocol.Formats, step.Extra)];
        return form;
    }

    internal BatchDefaults Read()
    {
        if ((NeedsDuration && Seconds is not (>= 0.001m and <= 86400m)) || Fps is not (>= 1 and <= 120) ||
            Fps != decimal.Truncate(Fps.Value) || (IncludeSheet && (Columns is not (>= 1 and <= 32) ||
            Columns != decimal.Truncate(Columns.Value))) || Size is not (>= 0 and <= 4096) || Size != decimal.Truncate(Size.Value))
            throw new ArgumentException("请检查时间、整数帧率、画布边长和精灵图列数。");
        var key = Array.IndexOf(Keys, Key);
        var extra = Array.IndexOf(ExtraTypes, Extra);
        if (key < 0 || extra < 0) throw new ArgumentException("请检查抠图和导出设置。");
        return new(Portion switch { "最后" => "last", "开头" => "first", _ => "all" },
            NeedsDuration ? (long)Math.Round(Seconds!.Value * 1000) : 0, (int)Fps, BatchProtocol.Keys[key], Loop, Deduplicate,
            IncludeSheet, IncludeSheet ? (int)Columns!.Value : 6, Unity, (int)Size, BatchProtocol.Formats[extra]);
    }
}
