using System.Runtime.InteropServices;

namespace Framora.Services;

/// <summary>只寻找可执行的本机程序。不要给用户安装的程序改权限。</summary>
public sealed record FFmpegService(string Encoder, string Probe)
{
    public static FFmpegService Find()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "FFmpeg", RuntimeInformation.RuntimeIdentifier);
        var candidates = new[] { Environment.GetEnvironmentVariable("FRAMORA_FFMPEG_DIR"), folder }
            .Concat(ProgramPaths.SearchDirectories());
        foreach (var directory in candidates)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory)) continue;
            var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
            var encoder = Path.Combine(directory, "ffmpeg" + suffix);
            var probe = Path.Combine(directory, "ffprobe" + suffix);
            if (ProgramPaths.IsExecutable(encoder) && ProgramPaths.IsExecutable(probe))
                return new(encoder, probe);
        }
        throw new FileNotFoundException("缺少 FFmpeg 或 FFprobe。请安装两者并加入 PATH，或设置 FRAMORA_FFMPEG_DIR 后重新打开。");
    }
}

internal static class ProgramPaths
{
    public static IEnumerable<string> SearchDirectories()
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var value = directory.Trim('"');
            if (Path.IsPathFullyQualified(value)) yield return value;
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Path.Combine(home, ".local", "bin");
        if (!OperatingSystem.IsWindows())
        {
            yield return "/opt/homebrew/bin";
            yield return "/usr/local/bin";
            yield return "/usr/bin";
        }
    }

    public static bool IsExecutable(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) return false;
        if (OperatingSystem.IsWindows()) return true;
        try
        {
            const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            return (File.GetUnixFileMode(path) & execute) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
