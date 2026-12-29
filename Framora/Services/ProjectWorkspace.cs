using System.Security.Cryptography;
using System.Text.Json;

namespace Framora.Services;

public sealed record RecentProject(string Name, string Folder, int Count, DateTime OpenedUtc)
{
    public string Details => $"{Count} 个素材   ·   {OpenedUtc.ToLocalTime():yyyy-MM-dd  HH:mm}";
}

/// <summary>项目清单只含项目内相对路径。素材和编辑进度跟随整个项目目录移动。</summary>
internal sealed class ProjectWorkspace
{
    internal const string ManifestName = "project.framora";
    private sealed record Manifest(int Version, string Name, string[] Files, bool Demo, string? Active = null);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public string Root { get; }
    public string Name { get; }
    public bool Demo { get; }
    public string[] Paths { get; private set; }
    public string? ActivePath { get; private set; }
    private byte[] _revision;
    private string ManifestPath => Path.Combine(Root, ManifestName);

    private ProjectWorkspace(string root, Manifest manifest, byte[] revision)
    {
        Root = root;
        Name = CheckName(manifest.Name);
        Demo = manifest.Demo;
        _revision = revision;
        foreach (var directory in new[] { "Media", "Pictures", "Generated", "Drafts", "Exports", "Sequences" })
            CheckLink(Path.Combine(Root, directory));
        Paths = manifest.Files.Select(Resolve).Distinct(MediaCatalog.PathComparer).ToArray();
        if (manifest.Active is { } active && manifest.Files.Contains(active, MediaCatalog.PathComparer)) ActivePath = Resolve(active);
    }

    internal static string CheckName(string? value)
    {
        var name = value?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 80 || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Any(c => char.IsControl(c) || "\\/:*?\"<>|".Contains(c)))
            throw new ArgumentException("请输入 1 到 80 个字符的项目名，避免路径符号和结尾的句点。");
        return name;
    }

    internal static void CheckLink(string path)
    {
        if (new FileInfo(path).LinkTarget != null || new DirectoryInfo(path).LinkTarget != null)
            throw new InvalidDataException("项目内的目录或素材是符号链接。请换用项目内的实体文件。");
    }

    private string Resolve(string relative)
    {
        var parts = relative?.Split('/');
        if (parts is not ["Media" or "Generated" or "Pictures" or "Sequences", var name] ||
            string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Contains('\\') ||
            name.Contains(':') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Any(char.IsControl))
            throw new InvalidDataException("项目清单包含无效的素材路径。");
        string folder = Path.Combine(Root, parts[0]);
        CheckLink(folder);
        string path = Path.Combine(folder, name);
        CheckLink(path);
        return path;
    }

    public string Relative(string path)
    {
        var relative = Path.GetRelativePath(Root, path).Replace(Path.DirectorySeparatorChar, '/');
        if (!MediaCatalog.PathComparer.Equals(Resolve(relative), Path.GetFullPath(path)))
            throw new InvalidDataException("素材必须位于当前项目内。");
        return relative;
    }

    public string DirectoryPath(string name)
    {
        var path = Path.Combine(Root, name);
        CheckLink(path);
        return path;
    }

    public static ProjectWorkspace Create(string parent, string name, bool demo = false)
    {
        name = CheckName(name);
        if (!Path.IsPathFullyQualified(parent)) throw new ArgumentException("请选择项目的保存位置。");
        parent = Path.GetFullPath(parent);
        Directory.CreateDirectory(parent);
        var folder = Path.Combine(parent, name);
        if (Directory.Exists(folder) || File.Exists(folder)) throw new IOException("同名文件夹已存在，请换个项目名或打开已有项目。");
        using var staging = new ScratchDirectory(parent);
        var manifest = new Manifest(1, name, [], demo);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(manifest, Json);
        File.WriteAllBytes(Path.Combine(staging.Folder, ManifestName), json);
        Directory.Move(staging.Folder, folder);
        return new(folder, manifest, json);
    }

    public static ProjectWorkspace Open(string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (File.Exists(root) && Path.GetFileName(root) == ManifestName) root = Path.GetDirectoryName(root)!;
        var file = Path.Combine(root, ManifestName);
        CheckLink(file);
        if (!File.Exists(file)) throw new InvalidDataException("未找到 project.framora，请选择 Framora 的项目文件夹。");
        if (new FileInfo(file).Length > 4_000_000) throw new InvalidDataException("项目清单过大。");
        try
        {
            var data = File.ReadAllBytes(file);
            if (JsonSerializer.Deserialize<Manifest>(data) is { Version: 1, Files.Length: <= 10000 } manifest)
                return new(root, manifest, data);
        }
        catch (JsonException) { }
        throw new InvalidDataException("无法读取项目清单，请检查项目版本或文件是否完整。");
    }

    public void Save(IEnumerable<string> paths) => Save(paths, ActivePath);

    internal void RememberActive(string path)
    {
        if (MediaCatalog.PathComparer.Equals(path, ActivePath)) return;
        if (Paths.Contains(path, MediaCatalog.PathComparer)) Save(Paths, path);
    }

    private void Save(IEnumerable<string> paths, string? active)
    {
        var files = paths.Distinct(MediaCatalog.PathComparer).ToArray();
        if (active != null && !files.Contains(active, MediaCatalog.PathComparer)) active = null;
        var manifest = new Manifest(1, Name, files.Select(Relative).ToArray(), Demo, active == null ? null : Relative(active));
        var data = JsonSerializer.SerializeToUtf8Bytes(manifest, Json);
        if (files.Length > 10000 || data.Length > 4_000_000) throw new InvalidOperationException("项目素材过多，请分到另一个项目。");
        CheckLink(ManifestPath);
        if (new FileInfo(ManifestPath).Length != _revision.Length || !File.ReadAllBytes(ManifestPath).AsSpan().SequenceEqual(_revision))
            throw new IOException("项目已在别处更新，请重新打开再操作。");
        using var temp = new ScratchDirectory(Root);
        var staging = Path.Combine(temp.Folder, ManifestName);
        File.WriteAllBytes(staging, data);
        File.Move(staging, ManifestPath, overwrite: true);
        _revision = data;
        Paths = files;
        ActivePath = active;
    }

    // 只在同名时比对内容。允许不同动作使用内容相同、名称不同的占位素材。
    private static async Task<bool> SameAsync(string first, string second, CancellationToken ct)
    {
        if (new FileInfo(first).Length != new FileInfo(second).Length) return false;
        await using var a = File.OpenRead(first);
        await using var b = File.OpenRead(second);
        var hash = await SHA256.HashDataAsync(a, ct).ConfigureAwait(false);
        var other = await SHA256.HashDataAsync(b, ct).ConfigureAwait(false);
        return hash.AsSpan().SequenceEqual(other);
    }

    public async Task<MediaEntry[]> ImportAsync(MediaEntry[] entries, CancellationToken ct)
    {
        var created = new List<string>();
        var result = new List<MediaEntry>();
        var media = Directory.CreateDirectory(DirectoryPath("Media")).FullName;
        using var temp = new ScratchDirectory(Root);
        try
        {
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                var source = entry.Path;
                var parent = Path.GetDirectoryName(source);
                if (new[] { "Generated", "Pictures", "Sequences", "Media" }
                    .Any(name => MediaCatalog.PathComparer.Equals(parent, DirectoryPath(name))))
                {
                    Relative(source);
                    result.Add(entry);
                    continue;
                }
                var name = Path.GetFileNameWithoutExtension(source);
                var ext = Path.GetExtension(source);
                for (int i = 1; ; i++)
                {
                    string path = Path.Combine(media, i == 1 ? name + ext : $"{name} ({i}){ext}");
                    Relative(path);
                    if (Directory.Exists(path)) continue;
                    if (File.Exists(path))
                    {
                        if (!await SameAsync(source, path, ct).ConfigureAwait(false)) continue;
                    }
                    else
                    {
                        var staging = Path.Combine(temp.Folder, "asset");
                        await using (var input = File.OpenRead(source))
                        await using (var output = File.Create(staging))
                            await input.CopyToAsync(output, ct).ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();
                        File.Move(staging, path);
                        created.Add(path);
                    }
                    result.Add(entry with { Path = path });
                    break;
                }
            }
            ct.ThrowIfCancellationRequested();
            var imported = result.DistinctBy(e => e.Path, MediaCatalog.PathComparer).ToArray();
            if (imported.Any(x => !Paths.Contains(x.Path, MediaCatalog.PathComparer)))
                Save(imported.Select(e => e.Path).Concat(Paths));
            return imported;
        }
        catch
        {
            foreach (var path in created)
                try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
