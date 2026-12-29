using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Framora.Models;
using Framora.Services;

namespace Framora.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty] private string _matte = "纯色主体";
    [ObservableProperty] private string _tool = "浏览";
    [ObservableProperty] private double _mix = 100;
    [ObservableProperty] private double _cleanup;
    [ObservableProperty] private double _protectRadius = 24;
    [ObservableProperty] private int[] _protectedColors = [];
    [ObservableProperty] private double _diameter = 6;
    [ObservableProperty] private double _strength = 100;
    [ObservableProperty] private double _hue;
    [ObservableProperty] private double _saturation = 100;
    [ObservableProperty] private double _brightness;
    [ObservableProperty] private double _contrast = 100;
    [ObservableProperty] private double _opacity = 100;
    [ObservableProperty] private decimal? _canvasWidth;
    [ObservableProperty] private decimal? _canvasHeight;
    [ObservableProperty] private decimal? _scaleX = 100;
    [ObservableProperty] private decimal? _scaleY = 100;
    [ObservableProperty] private decimal? _offsetX = 0;
    [ObservableProperty] private decimal? _offsetY = 0;
    [ObservableProperty] private bool _uniformScale = true;
    [ObservableProperty] private bool _mirrorX;
    [ObservableProperty] private bool _mirrorY;
    [ObservableProperty] private bool _pixelArt;
    public string[] MatteModes { get; } = ["纯色主体", "半透明特效", "角色 + 特效"];
    public bool IsPicking => Tool is "吸取底色" or "保护颜色";
    public bool IsBrush => Tool is "橡皮擦" or "还原笔";
    public bool IsMatte => Matte != MatteModes[0];
    public bool HasProtected => ProtectedColors.Length != 0;
    public string[] Swatches => ProtectedColors.Select(x => $"#{x:X6}").ToArray();
    public string ToolHint => Tool switch
    {
        "吸取底色" => "在原帧点击要删除的底色",
        "保护颜色" => "点击原帧添加保护色，可连续选取",
        "橡皮擦" or "还原笔" => Scope == "勾选帧" ? $"{Tool}  ·  应用到勾选帧" : $"{Tool}  ·  仅当前帧",
        _ => ShowRaw ? "原帧" : HasLoop ? "循环候选" : "效果预览"
    };
    public string MatteHint => Matte switch
    {
        "半透明特效" => "适合光晕、烟雾和魔法。混合强度越高，越能保留渐变透明度。",
        "角色 + 特效" => "优先保留主体实色。光效或衣服误删时，可用保护颜色补回。",
        _ => "适合角色和图标。调整容差、边缘柔化后再应用。"
    };
    public string ActualSize => Source == null ? "" : $"原片 {Source.Width} × {Source.Height} px";
    public bool CanUseBrush => CanPickFrames && IsBrush;

    partial void OnMatteChanged(string value)
    {
        Tolerance = value == MatteModes[0] ? 42 : value == MatteModes[1] ? 5 : 8;
        Feather = value == MatteModes[0] ? 32 : value == MatteModes[1] ? 12 : 18;
        Cleanup = value == MatteModes[1] ? 12 : value == MatteModes[2] ? 10 : 0;
        Mix = 100;
        OnPropertyChanged(nameof(IsMatte));
        OnPropertyChanged(nameof(MatteHint));
    }

    partial void OnProtectedColorsChanged(int[] value)
    {
        OnPropertyChanged(nameof(HasProtected));
        OnPropertyChanged(nameof(Swatches));
    }
    partial void OnScopeChanged(string value) => OnPropertyChanged(nameof(ToolHint));
    partial void OnToolChanged(string value)
    {
        RefreshRaw();
        OnPropertyChanged(nameof(IsPicking));
        OnPropertyChanged(nameof(IsBrush));
        OnPropertyChanged(nameof(CanUseBrush));
        OnPropertyChanged(nameof(ToolHint));
    }

    [RelayCommand]
    public void ChangeTool(string tool)
    {
        if (tool != "浏览")
        {
            Pause();
            CompareOriginal = false;
        }
        Tool = Tool == tool ? "浏览" : tool;
    }

    [RelayCommand]
    public void RemoveProtected(string hex)
    {
        ProtectedColors = ProtectedColors.Where(color => $"#{color:X6}" != hex).ToArray();
    }

    public void PickColor(BrushPoint point)
    {
        if (!IsPicking || !CanPlay || !StudioOpen || _originalPreview == null) return;
        try
        {
            Pause();
            int value = FrameProcessor.Sample(RawBytes, point);
            if (Tool == "吸取底色")
            {
                KeyColor = "自定义";
                CustomColor = $"#{value:X6}";
                ChangeTool("浏览");
                StatusText = $"已取底色 {CustomColor}，点击应用查看效果。";
            }
            else
            {
                if (ProtectedColors.Length >= 16) throw new InvalidOperationException("最多保护 16 种颜色，请先移除不需要的颜色。");
                ProtectedColors = ProtectedColors.Append(value).Distinct().ToArray();
                StatusText = $"已加入保护色 #{value:X6}，可继续取色或应用。";
            }
            HasError = false;
        }
        catch (Exception e) { ReportError(e.Message); }
    }

    public BrushPoint? MapStroke(double x, double y)
    {
        if (Source == null) return null;
        return _edits.Canvas is { } canvas ? canvas.ToSource(x, y, Source.Width, Source.Height) : new(x, y);
    }

    public double BrushPixels(double displayWidth, double displayHeight)
    {
        if (_edits.Canvas is { } canvas && Source != null)
        {
            var placement = canvas.Placement(Source.Width, Source.Height);
            displayWidth *= placement.W / canvas.Width;
            displayHeight *= placement.H / canvas.Height;
        }
        return Math.Max(1, Diameter / 100d * Math.Min(displayWidth, displayHeight));
    }

    private FrameEdits? UpdateLayers(Func<FrameLayer, FrameLayer> change, bool brush = false)
    {
        var targets = Scope == "勾选帧"
            ? Cells.Where(x => x.Selected).Select(x => _edits.SourceIndex(x.Position)).ToArray()
            : Scope == "当前帧" || brush ? [RawIndex] : _edits.Layers?.Keys.ToArray() ?? [];
        if (Scope == "勾选帧" && targets.Length == 0)
        {
            ReportError("请先勾选要处理的帧。");
            return null;
        }
        if (Sampled && Scope != "整段") { ReportError("抽样预览只支持整段调整。"); return null; }
        var result = _edits.Layers?.ToDictionary() ?? [];
        foreach (var index in targets)
        {
            var layer = change(result.GetValueOrDefault(index) ?? new());
            if (layer == new FrameLayer()) result.Remove(index);
            else result[index] = layer;
        }
        return _edits with { Layers = result.Count == 0 ? null : result };
    }

    public async Task StrokeAsync(BrushPoint[] points)
    {
        if (!CanUseBrush || !StudioOpen || points.Length == 0) return;
        var stroke = new MaskStroke(points, Diameter / 100d, Strength / 100d, Tool == "还原笔");
        if (UpdateLayers(layer => layer with { Strokes = [.. layer.Strokes ?? [], stroke] }, true) is { } change)
            await ChangeEditsAsync(change, "正在应用画笔…");
    }

    [RelayCommand]
    public async Task ClearBrushAsync()
    {
        if (!CanPickFrames) return;
        if (UpdateLayers(layer => layer with { Strokes = null }, true) is { } change)
            await ChangeEditsAsync(change, "正在移除画笔调整…");
    }

    private async Task SetKeyAsync(BackgroundKey? key)
    {
        bool all = Scope == "整段";
        var edits = UpdateLayers(layer => layer with { OverrideKey = !all, Key = all ? null : key });
        if (edits == null) return;
        ChangeTool("浏览");
        CompareOriginal = false;
        if (all) edits = edits with { Key = key };
        await ChangeEditsAsync(edits, key == null ? "正在还原背景…" : "正在处理透明背景…");
    }

    private static int Rounded(double n) => (int)Math.Round(n);

    [RelayCommand]
    public async Task ApplyGradeAsync(string? mode = null)
    {
        ColorGrade? grade = mode == "reset" ? null : new(Rounded(Hue), Rounded(Saturation),
            Rounded(Brightness), Rounded(Contrast), Rounded(Opacity));
        bool all = Scope == "整段";
        var edits = UpdateLayers(layer => layer with { Grade = all ? null : grade ?? new() });
        if (edits == null) return;
        if (all) edits = edits with { Grade = grade };
        CompareOriginal = false;
        await ChangeEditsAsync(edits, "正在应用调色…");
        if (mode == "reset") ReadGrade(new());
    }

    private void ReadGrade(ColorGrade grade)
    {
        Hue = grade.Hue;
        Saturation = grade.Saturation;
        Brightness = grade.Brightness;
        Contrast = grade.Contrast;
        Opacity = grade.Opacity;
    }

    [RelayCommand]
    public void ReadCurrent()
    {
        if (!CanPlay) return;
        ReadKey(_edits.KeyAt(RawIndex));
        ReadGrade(_edits.LayerAt(RawIndex)?.Grade ?? _edits.Grade ?? new());
        StatusText = "已读取当前帧参数，可应用到勾选帧或整段。";
    }

    private void ReadKey(BackgroundKey? key)
    {
        Matte = MatteModes[(int)(key?.Mode ?? MatteMode.Solid)];
        KeyColor = key != null ? "自定义" : "自动取色";
        CustomColor = key?.Hex ?? "#00FF00";
        Tolerance = key?.Tolerance ?? 42;
        Feather = key?.Feather ?? 32;
        EdgeOnly = key?.EdgeOnly ?? false;
        Despill = key?.Despill ?? true;
        Mix = key?.Mix ?? 100;
        Cleanup = key?.Cleanup ?? 0;
        ProtectRadius = key?.ProtectRadius ?? 24;
        ProtectedColors = key?.Protect ?? [];
    }

    private void SyncEffects()
    {
        ReadKey(_edits.Key);
        ReadGrade(_edits.Grade ?? new());
        ReadCanvas(_edits.Canvas);
        OnPropertyChanged(nameof(ActualSize));
        OnPropertyChanged(nameof(StudioFrameTitle));
    }

    partial void OnUniformScaleChanged(bool value) { if (value) ScaleY = ScaleX; }
    partial void OnScaleXChanged(decimal? value) { if (UniformScale) ScaleY = value; }
    private void ReadCanvas(CanvasLayout? layout)
    {
        CanvasWidth = layout?.Width ?? Source?.Width;
        CanvasHeight = layout?.Height ?? Source?.Height;
        UniformScale = layout?.ScaleX == layout?.ScaleY;
        ScaleX = (decimal)(layout?.ScaleX ?? 100);
        ScaleY = (decimal)(layout?.ScaleY ?? 100);
        OffsetX = (decimal)(layout?.OffsetX ?? 0);
        OffsetY = (decimal)(layout?.OffsetY ?? 0);
        MirrorX = layout?.MirrorX ?? false;
        MirrorY = layout?.MirrorY ?? false;
        PixelArt = layout?.PixelArt ?? false;
    }

    [RelayCommand]
    public void CanvasPreset(string value)
    {
        if (value == "source") { ReadCanvas(null); return; }
        if (int.TryParse(value, out int side)) CanvasWidth = CanvasHeight = side;
    }

    [RelayCommand]
    public async Task ApplyCanvasAsync(string? mode = null)
    {
        if (!CanPlay || Source == null || _originalPreview == null) return;
        CanvasLayout? layout = null;
        if (mode == "crop")
        {
            if (Sampled) { ReportError("统一裁边需要完整预览，请缩短选段。"); return; }
            await RunAsync("正在合并各帧主体边界…", async ct =>
            {
                var raw = _originalPreview;
                var video = Source;
                layout = await Task.Run(() =>
                {
                    var images = FrameProcessor.Preview(raw, _edits with { Canvas = null }, ct);
                    return FrameAnalyzer.Bounds(images, video.Width, video.Height, 2, ct);
                }, ct);
                ct.ThrowIfCancellationRequested();
            });
            if (layout == null || HasError) return;
            layout = layout with { PixelArt = PixelArt };
        }
        else if (mode != "reset")
        {
            if (CanvasWidth is not { } w || CanvasHeight is not { } h || w != decimal.Truncate(w) || h != decimal.Truncate(h) ||
                w is < 1 or > 16384 || h is < 1 or > 16384 || ScaleX == null || ScaleY == null || OffsetX == null || OffsetY == null)
            { ReportError("请填写有效的画布尺寸、缩放和偏移。"); return; }
            layout = new((int)w, (int)h, (double)ScaleX.Value, (double)ScaleY.Value, (double)OffsetX.Value,
                (double)OffsetY.Value, MirrorX, MirrorY, PixelArt);
        }
        CompareOriginal = false;
        await ChangeEditsAsync(_edits with { Canvas = layout }, "正在调整画布…");
        if (!HasError) ReadCanvas(_edits.Canvas);
        OnPropertyChanged(nameof(StudioFrameTitle));
    }
}
