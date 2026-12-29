using Framora.Models;
using Framora.Services;
using Xunit;

namespace Framora.Tests;

public class ProjectTests
{
    private static MediaEntry Entry(string path) => new(path, false, "视频", null);

    [Fact]
    public async Task MovingTheWholeProjectPreservesEditsAndKeepsOtherProjectsSeparate()
    {
        using var temp = new ScratchDirectory();
        var catalog = new MediaCatalog(temp.Folder);
        var project = ProjectWorkspace.Create(temp.Folder, "冬日 · 狐狸");
        var other = ProjectWorkspace.Create(temp.Folder, "夏天");
        var source = Path.Combine(temp.Folder, "动作.mov");
        await File.WriteAllBytesAsync(source, [0, 9, 2]);
        var entry = Assert.Single(await project.ImportAsync([Entry(source)], default));
        Assert.NotEqual(source, entry.Path);
        File.Delete(source);
        var file = new FileInfo(entry.Path);
        var video = new VideoInfo(entry.Path, 1000, 300, 400, 9, 0, file.Length, file.LastWriteTimeUtc);
        var store = new ClipStore(project.DirectoryPath("Drafts"), project);
        await store.SaveAsync(new(video, new(0, 1000, 9), new([1, 2, 4], new(24, 124, 34)), 1, true, true, true, 3, "PNG", 6), default);
        catalog.Track(project);
        catalog.Track(other);
        Assert.Empty(other.Paths);
        Assert.Equal(2, catalog.Recent().Length);
        catalog.Forget(catalog.Recent()[1]);
        Assert.Equal(other.Root, Assert.Single(catalog.Recent()).Folder);
        var moved = Path.Combine(temp.Folder, "迁移后的目录");
        Directory.Move(project.Root, moved);
        var opened = ProjectWorkspace.Open(Path.Combine(moved, ProjectWorkspace.ManifestName));
        var copy = Assert.Single(opened.Paths);
        Assert.True(File.Exists(copy));
        Assert.True(File.ReadAllBytes(copy).SequenceEqual(new byte[] { 0, 9, 2 }));
        Assert.DoesNotContain(temp.Folder, File.ReadAllText(Path.Combine(moved, ProjectWorkspace.ManifestName)));
        Assert.DoesNotContain(temp.Folder, File.ReadAllText(Assert.Single(Directory.GetFiles(opened.DirectoryPath("Drafts")))));
        var restored = await new ClipStore(opened.DirectoryPath("Drafts"), opened).LoadAsync(video with { FilePath = copy }, default);
        Assert.Equal(copy, restored!.Source.FilePath);
        Assert.Equal([1, 2, 4], restored.Edits.Order!);
        Assert.Equal(6, restored.PlaybackFps);
        Assert.Throws<InvalidDataException>(() => other.Relative(copy));
        opened.Save([]);
        Assert.True(File.Exists(copy));
    }

    [Fact]
    public async Task SameNameDifferentBytesAreRetainedAndFailedImportsRollBack()
    {
        using var temp = new ScratchDirectory();
        using var second = new ScratchDirectory();
        var project = ProjectWorkspace.Create(temp.Folder, "a");
        var a = Path.Combine(temp.Folder, "a.mov");
        var b = Path.Combine(second.Folder, "a.mov");
        await File.WriteAllTextAsync(a, "a");
        await File.WriteAllTextAsync(b, "b");
        var result = await project.ImportAsync([Entry(a), Entry(a), Entry(b)], default);
        Assert.Equal(2, result.Length);
        Assert.Equal("a", File.ReadAllText(result[0].Path));
        Assert.Equal("b", File.ReadAllText(result[1].Path));
        Assert.Equal(result[1].Path, Assert.Single(await project.ImportAsync([Entry(b)], default)).Path);
        Assert.Equal(2, project.Paths.Length);
        var stale = ProjectWorkspace.Open(project.Root);
        project.Save([result[0].Path]);
        await File.WriteAllTextAsync(b, "c");
        await Assert.ThrowsAsync<IOException>(() => stale.ImportAsync([Entry(b)], default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => project.ImportAsync([Entry(b)], new(true)));
        Assert.Equal(2, Directory.GetFiles(project.DirectoryPath("Media")).Length);
        Assert.Single(ProjectWorkspace.Open(project.Root).Paths);
        Assert.Empty(Directory.GetDirectories(project.Root, "*.partial"));
        Assert.Throws<IOException>(() => ProjectWorkspace.Create(temp.Folder, "a"));
        Assert.Throws<ArgumentException>(() => ProjectWorkspace.Create(temp.Folder, "../escape"));
    }

    [Theory]
    [InlineData("../other.mov")]
    [InlineData("Media/../other.mov")]
    [InlineData("Media/..")]
    [InlineData("Media/a\\b")]
    [InlineData("/outside.mov")]
    [InlineData("Drafts/private")]
    public void RejectPathsOutsideMedia(string malicious)
    {
        using var temp = new ScratchDirectory();
        var project = ProjectWorkspace.Create(temp.Folder, "a");
        var data = new { Name = "a", Version = 1, Files = new[] { malicious } };
        File.WriteAllBytes(Path.Combine(project.Root, ProjectWorkspace.ManifestName),
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(data));
        Assert.Throws<InvalidDataException>(() => ProjectWorkspace.Open(project.Root));
    }

    [Fact]
    public void RefuseLinkedMediaAndDraftFolders()
    {
        if (OperatingSystem.IsWindows()) return;
        using var temp = new ScratchDirectory();
        var project = ProjectWorkspace.Create(temp.Folder, "a");
        var dir = project.DirectoryPath("Media");
        Directory.CreateDirectory(dir);
        File.CreateSymbolicLink(Path.Combine(dir, "evil.mp4"), Path.Combine(temp.Folder, "other-file"));
        Assert.Throws<InvalidDataException>(() => project.Relative(Path.Combine(dir, "evil.mp4")));
        Directory.CreateSymbolicLink(project.DirectoryPath("Drafts"), temp.Folder);
        Assert.Throws<InvalidDataException>(() => ProjectWorkspace.Open(project.Root));
    }
}
