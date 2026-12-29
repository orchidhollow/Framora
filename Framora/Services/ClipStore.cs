using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Framora.Models;

namespace Framora.Services;

/// <summary>已应用的操作保存在项目中。每份进度属于一条源视频，不含提示词、密钥或撤销历史。</summary>
internal sealed class ClipStore(string directory, ProjectWorkspace? project = null)
{
    private sealed record Draft(int Version, ClipState Clip);
    private const int SchemaVersion = 1;
    private const long MaxFileSize = 256L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { IgnoreReadOnlyProperties = true };

    private VideoInfo Portable(VideoInfo source) => project == null ? source :
        source with { FilePath = project.Relative(source.FilePath) };

    private string DraftPath(VideoInfo source)
    {
        source = Portable(source);
        project?.DirectoryPath("Drafts");
        string path = project == null && OperatingSystem.IsWindows() ? source.FilePath.ToUpperInvariant() : source.FilePath;
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        var file = Path.Combine(directory, id + ".json");
        ProjectWorkspace.CheckLink(file);
        return file;
    }

    private static void Validate(ClipState clip, VideoInfo source)
    {
        if (clip.Source != source)
            throw new InvalidDataException("原视频已更改，已跳过旧进度。");
        if (clip.Range == null || clip.Edits == null || clip.Format is not ("PNG" or "JPG") ||
            clip.Columns is not (>= 1 and <= 32) || decimal.Truncate(clip.Columns.Value) != clip.Columns ||
            clip.Index is < 0 or >= FrameRange.PreviewLimit || clip.Edits.Order?.Length > FrameRange.PreviewLimit ||
            clip.Edits.Patches?.Count > FrameRange.PreviewLimit || clip.Edits.Layers?.Count > FrameRange.PreviewLimit ||
            (clip.Range.PreviewStride != 1 && (clip.Edits.Order != null || clip.Edits.Patches != null || clip.Edits.Layers != null)))
            throw new InvalidDataException("进度数据无效。");
        clip.Range.Validate(source.DurationMs);
        clip.Edits.Validate(clip.Range.EstimatedFrames);
        new OutputOptions(clip.Format.ToLowerInvariant(), clip.Sheet, (int)clip.Columns.Value,
            clip.Unity, clip.Edits, clip.PlaybackFps, clip.Extras).Validate();
    }

    public async Task SaveAsync(ClipState clip, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        clip.Source.EnsureUnchanged();
        Validate(clip, clip.Source);
        project?.DirectoryPath("Drafts");
        Directory.CreateDirectory(directory);
        using var temp = new ScratchDirectory(directory);
        var staging = Path.Combine(temp.Folder, "draft.json");
        await using (var stream = File.Create(staging))
        {
            await JsonSerializer.SerializeAsync(stream, new Draft(SchemaVersion, clip with { Source = Portable(clip.Source) }), JsonOptions, ct).ConfigureAwait(false);
            if (stream.Position > MaxFileSize) throw new InvalidOperationException("进度大于 256 MB，请先导出原尺寸帧序列。");
        }
        ct.ThrowIfCancellationRequested();
        clip.Source.EnsureUnchanged();
        File.Move(staging, DraftPath(clip.Source), overwrite: true);
    }

    public async Task<ClipState?> LoadAsync(VideoInfo source, CancellationToken ct)
    {
        var path = DraftPath(source);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > MaxFileSize) throw new InvalidDataException("已跳过超大进度文件。");
        await using var stream = File.OpenRead(path);
        var draft = await JsonSerializer.DeserializeAsync<Draft>(stream, JsonOptions, ct).ConfigureAwait(false);
        if (draft is not { Version: SchemaVersion, Clip: { } clip })
            throw new InvalidDataException("进度文件版本无法识别。");
        Validate(clip, Portable(source));
        clip = clip with { Source = source };
        if (clip.Edits.Patches != null)
            foreach (var patch in clip.Edits.Patches.Values)
            {
                ct.ThrowIfCancellationRequested();
                if (patch is not { Length: > 0 }) throw new InvalidDataException("进度中有无效的修正帧。");
                using var verified = FrameProcessor.Decode(patch);
            }
        return clip;
    }
}
