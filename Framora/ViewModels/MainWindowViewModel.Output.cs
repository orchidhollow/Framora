using CommunityToolkit.Mvvm.ComponentModel;
using Framora.Models;
using Framora.Services;

namespace Framora.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty] private AnimationExtras _extras;
    public string ExtrasTitle => Extras == AnimationExtras.None ? "附加动图、视频与 ZIP" : AnimationWriter.Labels(Extras);

    public bool ExportSvg { get => Extras.HasFlag(AnimationExtras.Svg); set => SetExtra(AnimationExtras.Svg, value); }
    public bool ExportZip { get => Extras.HasFlag(AnimationExtras.Zip); set => SetExtra(AnimationExtras.Zip, value); }
    public bool ExportGif { get => Extras.HasFlag(AnimationExtras.Gif); set => SetExtra(AnimationExtras.Gif, value); }
    public bool ExportApng { get => Extras.HasFlag(AnimationExtras.Apng); set => SetExtra(AnimationExtras.Apng, value); }
    public bool ExportWebM { get => Extras.HasFlag(AnimationExtras.WebM); set => SetExtra(AnimationExtras.WebM, value); }
    public bool ExportMp4 { get => Extras.HasFlag(AnimationExtras.Mp4); set => SetExtra(AnimationExtras.Mp4, value); }
    public bool ExportMov { get => Extras.HasFlag(AnimationExtras.Mov); set => SetExtra(AnimationExtras.Mov, value); }

    private void SetExtra(AnimationExtras flag, bool enabled) => Extras = enabled ? Extras | flag : Extras & ~flag;

    partial void OnExtrasChanged(AnimationExtras value)
    {
        if (RequiresPng) Format = "PNG";
        foreach (var name in new[] { nameof(ExportZip), nameof(ExportGif), nameof(ExportApng), nameof(ExportWebM),
                     nameof(ExportMp4), nameof(ExportMov), nameof(ExportSvg), nameof(RequiresPng), nameof(ExtrasTitle) })
            OnPropertyChanged(name);
        RefreshActions();
    }
}
