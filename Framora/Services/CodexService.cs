namespace Framora.Services;

/// <summary>一次请求一个临时会话。Codex 管理登录，客户端接收选段参数或候选图片。</summary>
public sealed class CodexService : ICodexService
{
    private readonly Func<string> _locate;
    public CodexService() : this(FindExecutable) { }
    public CodexService(Func<string> locate) => _locate = locate;

    public async Task<bool> CheckAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            // 只需要本机登录状态。无需查询账户详情或在启动时向模型发起请求。
            using var workspace = new ScratchDirectory();
            return await LocalProcess.ExitCodeAsync(_locate(), workspace.Folder,
                ["login", "status"], limit.Token).ConfigureAwait(false) == 0;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("连接 Codex 超时，请重试。");
        }
    }

    public async Task<SelectionProposal> SelectAsync(SelectionRequest request, CancellationToken ct)
    {
        var json = await PlanAsync(SelectionProtocol.Instructions, SelectionProtocol.Describe(request),
            request.Storyboard is { Length: > 0 } sheet ? [sheet] : [], SelectionProtocol.ResultSchema, ct).ConfigureAwait(false);
        return SelectionProtocol.ParseProposal(json, request.DurationMs, "Codex");
    }

    public async Task<BatchProposal> PlanBatchAsync(BatchRequest request, CancellationToken ct)
    {
        var json = await PlanAsync(BatchProtocol.Instructions, BatchProtocol.Describe(request),
            BatchProtocol.Boards(request), BatchProtocol.Schema, ct).ConfigureAwait(false);
        return BatchProtocol.Parse(json, request);
    }

    private async Task<string> PlanAsync(string instructions, string text, byte[][] boards, object schema, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(100));
        try
        {
            await using var client = new CodexConnection(_locate());
            await client.InitializeAsync(limit.Token).ConfigureAwait(false);
            var input = new List<object> { new { type = "text", text } };
            foreach (var sheet in boards)
                input.Add(new { type = "image", url = SelectionProtocol.ImageUrl(sheet) });

            return await client.RequestPlanAsync(instructions, input, schema, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Codex 响应超时。请重试，或直接调整时间轴。");
        }
    }

    public async Task<byte[]> GenerateImageAsync(string prompt, IReadOnlyList<byte[]> images, CancellationToken ct)
    {
        if (images.Count is < 1 or > 3) throw new ArgumentException("请提供一至三张参考图。");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(8));
        try
        {
            await using var client = new CodexConnection(_locate(), allowImage: true);
            await client.InitializeAsync(limit.Token).ConfigureAwait(false);
            return await client.RequestImageAsync(prompt, images, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Codex 图像生成超时，请检查服务状态。");
        }
    }

    private static string FindExecutable()
    {
        var configured = Environment.GetEnvironmentVariable("FRAMORA_CODEX_PATH");
        if (!string.IsNullOrEmpty(configured))
            return ProgramPaths.IsExecutable(configured) ? configured :
                throw new FileNotFoundException("FRAMORA_CODEX_PATH 没有指向可执行的 Codex 程序。");
        var paths = new List<string>();
        if (OperatingSystem.IsMacOS())
        {
            foreach (var root in new[] { "/Applications", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications") })
                foreach (var name in new[] { "Codex.app", "ChatGPT.app" })
                {
                    var resources = Path.Combine(root, name, "Contents", "Resources");
                    paths.Add(Path.Combine(resources, "codex-cli/CodexCLI.app/Contents/MacOS/codex"));
                    paths.Add(Path.Combine(resources, "codex"));
                    paths.Add(Path.Combine(resources, "codex-cli/bin/codex"));
                }
        }
        foreach (var directory in ProgramPaths.SearchDirectories())
        {
            paths.Add(Path.Combine(directory, OperatingSystem.IsWindows() ? "codex.exe" : "codex"));
            if (OperatingSystem.IsWindows())
                paths.Add(Path.Combine(directory, "node_modules", "@openai", "codex", "node_modules", "@openai",
                    "codex-win32-x64", "vendor", "x86_64-pc-windows-msvc", "codex", "codex.exe"));
        }
        return paths.FirstOrDefault(ProgramPaths.IsExecutable) ??
               throw new FileNotFoundException("未找到 Codex。请安装 Codex CLI 或通过 FRAMORA_CODEX_PATH 指定路径。");
    }
}
