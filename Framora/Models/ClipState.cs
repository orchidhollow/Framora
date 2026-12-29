using System.Text.Json.Serialization;

namespace Framora.Models;

/// <summary>保留每个素材的取帧参数、播放节奏和非破坏性编辑。撤销历史仅在本次运行中持有。</summary>
internal sealed record ClipState(VideoInfo Source, FrameRange Range, FrameEdits Edits, int Index, bool FramesPanel,
    bool Unity, bool Sheet, decimal? Columns, string Format, int PlaybackFps)
{
    public AnimationExtras Extras { get; init; }
    [JsonIgnore] public FrameEdits[] History { get; init; } = [];
}
