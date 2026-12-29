using System.Diagnostics;
using System.Text;
using Framora.Utilities;

namespace Framora.Services;

internal static class LocalProcess
{
    public static Process Start(string executable, string workingDirectory, IEnumerable<string> arguments, bool stdin = false)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (stdin) start.StandardInputEncoding = new UTF8Encoding(false);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new InvalidOperationException($"无法启动 {Path.GetFileName(executable)}。");
    }

    public static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
        }
    }

    /// <summary>仅检查退出状态，忽略输出中的账号信息。</summary>
    public static async Task<int> ExitCodeAsync(string executable, string directory,
        IEnumerable<string> arguments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var process = Start(executable, directory, arguments);
        using var registration = ct.Register(() => Stop(process));
        await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null),
            process.StandardError.BaseStream.CopyToAsync(Stream.Null), process.WaitForExitAsync()).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return process.ExitCode;
    }

    /// <summary>并行消费两个管道，取消时等待进程退出后再让调用者清理临时目录。</summary>
    public static async Task<string> RunAsync(string executable, string directory, IEnumerable<string> arguments,
        CancellationToken ct, Action<string>? onLine = null)
    {
        ct.ThrowIfCancellationRequested();
        using var process = Start(executable, directory, arguments);
        using var registration = ct.Register(() => Stop(process));
        var errors = process.StandardError.ReadToEndAsync();
        var output = new StringBuilder();
        try
        {
            while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (onLine is null) output.AppendLine(line);
                else onLine(line);
            }
            await process.WaitForExitAsync().ConfigureAwait(false);
            var error = await errors.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
            {
                Logger.Warn($"{Path.GetFileName(executable)} 退出码 {process.ExitCode}");
                if (error.Contains("Operation not permitted", StringComparison.OrdinalIgnoreCase) ||
                    error.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
                    throw new UnauthorizedAccessException("请检查素材与输出目录的访问权限。");
                if (error.Contains("No space left", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("磁盘空间不足，请改用其他输出位置。");
                throw new InvalidOperationException($"视频处理失败。{error.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim()}");
            }
            return output.ToString();
        }
        finally
        {
            if (!process.HasExited)
            {
                Stop(process);
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
        }
    }
}

internal sealed class ScratchDirectory : IDisposable
{
    public string Folder { get; }
    public ScratchDirectory(string? parent = null)
    {
        if (parent is null)
            Folder = Directory.CreateTempSubdirectory("framora-").FullName;
        else
            Folder = Directory.CreateDirectory(Path.Combine(parent, $".framora-{Guid.NewGuid():N}.partial")).FullName;
    }

    public void Dispose()
    {
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Logger.Warn($"清理任务临时目录失败，{error.GetType().Name}"); }
    }
}
