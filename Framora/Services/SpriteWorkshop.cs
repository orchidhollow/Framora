using System.Text.Json;
using SkiaSharp;

namespace Framora.Services;

internal sealed record SpriteAction(string Skeleton, string SkeletonLabel, string Id, string Label, string Keywords,
    string Strip, int Size, int Count, int Rate, string? Mount, string? Foreground)
{
    public int Columns => (int)Math.Ceiling(Math.Sqrt(Count));
    public int Rows => (Count + Columns - 1) / Columns;
    public string Detail => $"{Size} × {Size} px   ·   {Count} 帧   ·   {Rate} fps";
    // 用描述与动作名称重合的连续汉字排序，保留未命中的候选，用户仍可搜索和改选。
    public int Relevance(string prompt)
    {
        if (prompt.Length == 0) return 0;
        if (prompt.Contains(Id, StringComparison.OrdinalIgnoreCase) || prompt.Contains(Label, StringComparison.Ordinal)) return 100;
        int hits = 0;
        for (int i = 1; i < Label.Length; i++)
            if (Label[i - 1] >= '一' && Label[i] >= '一' && prompt.AsSpan().Contains(Label.AsSpan(i - 1, 2), StringComparison.Ordinal))
                hits++;
        return hits;
    }

    public bool Matches(string query) => query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .All(word => Keywords.Contains(word, StringComparison.OrdinalIgnoreCase));
}

internal static class SpriteWorkshop
{
    // Read only the two upstream data formats. Never import scripts or follow paths outside the chosen roots.
    private static bool Identifier(string value) => value.Length is > 0 and <= 100 &&
        value.All(c => char.IsLetterOrDigit(c) || c is '-' or '_');

    private static string Local(string root, params string[] parts)
    {
        foreach (var part in parts)
        {
            if (part is "" or "." or ".." || part.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
                throw new InvalidDataException("动作库包含无效路径。");
            root = Path.Combine(root, part);
            if (new FileInfo(root).LinkTarget != null) throw new InvalidDataException("动作库中的链接无法读取。");
        }
        return root;
    }

    private static JsonDocument Index(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length > 4_000_000) throw new InvalidDataException("动作索引过大。");
        return JsonDocument.Parse(stream, new() { MaxDepth = 24 });
    }

    internal static List<SpriteAction> Load(string studio)
    {
        studio = Path.GetFullPath(studio);
        var presets = Local(studio, "presets");
        if (!Directory.Exists(presets)) return [];
        var library = Local(Directory.GetParent(studio)?.FullName ?? studio, "sprite-action-library");
        string index = Local(library, "catalog.json");
        using var catalog = File.Exists(index) ? Index(index) : null;
        var actions = new List<SpriteAction>();
        foreach (string path in Directory.EnumerateFiles(presets, "*.json").OrderBy(p => Path.GetFileName(p) != "64px_3h.json").ThenBy(p => p))
        {
            string skeleton = Path.GetFileNameWithoutExtension(path);
            if (!Identifier(skeleton)) continue;
            using var preset = Index(Local(presets, Path.GetFileName(path)));
            var root = preset.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("grid", out var grid)
                || !root.TryGetProperty("actions", out _)) continue;
            int size = grid.GetProperty("cell_width").GetInt32();
            if (size is < 8 or > 512 || grid.GetProperty("cell_height").GetInt32() != size) continue;
            string label = root.GetProperty("label").GetString() ?? skeleton;
            Add(root, false);
            if (catalog != null && catalog.RootElement.TryGetProperty(skeleton, out var extra)) Add(extra, true);

            void Add(JsonElement group, bool extended)
            {
                if (!group.TryGetProperty("actions", out var items)) return;
                var aliases = group.TryGetProperty("aliases", out var names)
                    ? names.EnumerateObject().ToLookup(p => p.Value.GetString(), p => p.Name) : null;
                foreach (var entry in items.EnumerateObject())
                {
                    var item = entry.Value;
                    string id = entry.Name;
                    string[] parts = (item.GetProperty("strip").GetString() ?? "").Split('/');
                    if (!Identifier(id) || parts.Length != 2 || !Identifier(parts[0]) ||
                        !parts[1].EndsWith(".png", StringComparison.OrdinalIgnoreCase) || !Identifier(parts[1][..^4])) continue;
                    int count = item.TryGetProperty("frame_count", out var n) ? n.GetInt32() :
                        item.TryGetProperty("frames", out var list) ? list.GetArrayLength() : 1;
                    double fps = item.TryGetProperty("fps", out var rate) ? rate.GetDouble() : 8;
                    if (count is < 1 or > 36 || fps is < 1 or > 120) continue;
                    var strip = extended ? Local(library, skeleton, id, parts[1])
                        : Local(studio, "resources", skeleton, "strips", parts[0], parts[1]);
                    if (!File.Exists(strip)) continue;
                    string? Layer(string field) => extended && item.TryGetProperty(field, out var file)
                        && file.GetString() is { } name && name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                        ? Local(library, skeleton, id, name) : null;
                    string title = item.TryGetProperty("label", out var text) ? text.GetString() ?? id : id;
                    string terms = $"{label} {skeleton} {title} {id} {parts[0]} {string.Join(' ', aliases?[id] ?? [])}";
                    actions.Add(new(skeleton, label, id, title, terms, strip, size, count, (int)Math.Round(fps),
                        Layer("mount_strip"), Layer("foreground_strip")));
                }
            }
        }
        return actions;
    }

    internal static AnimationSheet Read(SpriteAction action)
    {
        int size = action.Size;
        SKBitmap Decode(string path)
        {
            if (new FileInfo(path).Length > 16_000_000) throw new InvalidDataException("动作帧条过大。");
            var bytes = File.ReadAllBytes(path);
            using var data = new SKMemoryStream(bytes);
            using var codec = SKCodec.Create(data);
            if (codec?.EncodedFormat != SKEncodedImageFormat.Png || codec.Info.Width != size * action.Count || codec.Info.Height != size)
                throw new InvalidDataException("帧条与动作索引的尺寸或帧数不符。");
            return FrameProcessor.Decode(bytes);
        }

        using var strip = Decode(action.Strip);
        using var mount = action.Mount == null ? null : Decode(action.Mount);
        using var front = action.Foreground == null ? null : Decode(action.Foreground);
        using var composite = mount == null && front == null ? null : new SKBitmap(strip.Width, strip.Height);
        if (composite != null)
        {
            using var canvas = new SKCanvas(composite);
            canvas.Clear(SKColors.Transparent);
            if (mount != null) canvas.DrawBitmap(mount, 0, 0);
            canvas.DrawBitmap(strip, 0, 0);
            if (front != null) canvas.DrawBitmap(front, 0, 0);
        }
        var frames = new byte[action.Count][];
        const int cell = 256;
        using var guide = new SKBitmap(action.Columns * cell, action.Rows * cell);
        using var draw = new SKCanvas(guide);
        draw.Clear(SKColors.Transparent);
        for (int i = 0; i < frames.Length; ++i)
        {
            using var pose = new SKBitmap();
            if (!(composite ?? strip).ExtractSubset(pose, SKRectI.Create(i * size, 0, size, size)))
                throw new InvalidDataException("无法切分动作帧条。");
            frames[i] = FrameProcessor.Png(pose);
            draw.DrawBitmap(pose, SKRect.Create(i % action.Columns * cell, i / action.Columns * cell, cell, cell));
        }
        return new(frames, null, FrameProcessor.Png(guide), action.Rate, action.Id);
    }
}
