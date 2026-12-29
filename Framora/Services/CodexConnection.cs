using System.Diagnostics;
using System.Text.Json;

namespace Framora.Services;

/// <summary>使用本地 Codex App Server 的 JSONL 接口。每次只发送一个在途请求。</summary>
internal sealed class CodexConnection : IAsyncDisposable
{
    private readonly ScratchDirectory _workspace = new();
    private readonly Process _process;
    private readonly Task _stderr;
    private int _id;
    private string? _answer;
    private string? _threadId;
    private string? _turnId;
    private bool _completed;

    public CodexConnection(string executable)
    {
        try
        {
            _process = LocalProcess.Start(executable, _workspace.Folder,
                ["app-server", "--listen", "stdio://", "-c", "web_search=\"disabled\"",
                 "-c", "features.shell_tool=false", "-c", "features.unified_exec=false",
                 "-c", "features.multi_agent=false", "-c", "features.multi_agent_v2=false",
                 "-c", "features.apps=false", "-c", "features.plugins=false", "-c", "features.hooks=false",
                 "-c", "features.computer_use=false", "-c", "mcp_servers={}"], stdin: true);
            _stderr = _process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        }
        catch { _workspace.Dispose(); throw; }
    }

    public async Task InitializeAsync(CancellationToken token)
    {
        await CallAsync("initialize", new
        {
            clientInfo = new { name = "framora", title = "Framora", version = "0.1.0" },
            capabilities = new { }
        }, token).ConfigureAwait(false);
        await WriteAsync(new { method = "initialized", @params = new { } }, token).ConfigureAwait(false);
    }

    public async Task<string> RequestPlanAsync(string instructions, List<object> input, object schema, CancellationToken token)
    {
        var thread = await CallAsync("thread/start", new
        {
            cwd = _workspace.Folder, ephemeral = true, approvalPolicy = "never",
            sandbox = "read-only", developerInstructions = instructions
        }, token).ConfigureAwait(false);
        _threadId = thread.GetProperty("thread").GetProperty("id").GetString();
        var turn = await CallAsync("turn/start", new
        {
            threadId = _threadId, input, outputSchema = schema, effort = "low",
            sandboxPolicy = new { type = "readOnly", networkAccess = false }
        }, token).ConfigureAwait(false);
        _turnId = turn.GetProperty("turn").GetProperty("id").GetString();
        while (!_completed) await ReceiveAsync(token).ConfigureAwait(false);
        return _answer ?? throw new InvalidDataException("Codex 没有返回选段，请稍后重试。");
    }

    private async Task WriteAsync(object message, CancellationToken token)
    {
        await _process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), token).ConfigureAwait(false);
        await _process.StandardInput.FlushAsync(token).ConfigureAwait(false);
    }

    private async Task<JsonElement> CallAsync(string method, object parameters, CancellationToken token)
    {
        var id = ++_id;
        await WriteAsync(new { method, id, @params = parameters }, token).ConfigureAwait(false);
        while (true)
        {
            var message = await ReceiveAsync(token).ConfigureAwait(false);
            if (!message.TryGetProperty("id", out var responseId) || responseId.ValueKind != JsonValueKind.Number ||
                responseId.GetInt32() != id || message.TryGetProperty("method", out _)) continue;
            if (message.TryGetProperty("error", out var error)) throw ConnectionError(error, method);
            return message.GetProperty("result");
        }
    }

    private async Task<JsonElement> ReceiveAsync(CancellationToken token)
    {
        var line = await _process.StandardOutput.ReadLineAsync(token).ConfigureAwait(false);
        if (line is null) throw new IOException("Codex 连接已关闭，请检查安装与登录状态。");
        var message = JsonSerializer.Deserialize<JsonElement>(line);
        if (!message.TryGetProperty("method", out var method)) return message;
        if (message.TryGetProperty("id", out var requestId))
        {
            // 此客户端只做选段。拒绝代理发起的授权、文件、命令和工具请求。
            await WriteAsync(new { id = requestId, error = new { code = -32601, message = "Unsupported by Framora" } }, token)
                .ConfigureAwait(false);
            return message;
        }
        if (_threadId is null || !message.TryGetProperty("params", out var data) ||
            !data.TryGetProperty("threadId", out var thread) || thread.GetString() != _threadId) return message;
        if (_turnId != null && data.TryGetProperty("turnId", out var id) && id.GetString() != _turnId) return message;
        switch (method.GetString())
        {
            case "item/completed":
                ReadItem(data.GetProperty("item"));
                break;
            case "turn/completed":
                var turn = data.GetProperty("turn");
                if (_turnId != null && turn.GetProperty("id").GetString() != _turnId) break;
                _completed = true;
                if (turn.GetProperty("status").GetString() != "completed")
                    throw ConnectionError(turn.TryGetProperty("error", out var problem) ? problem : default);
                if (turn.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                    foreach (var item in items.EnumerateArray()) ReadItem(item);
                break;
        }
        return message;
    }

    private void ReadItem(JsonElement item)
    {
        if (item.TryGetProperty("type", out var type) && type.GetString() == "agentMessage" &&
            item.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
            _answer = text.GetString();
    }

    // 不把原始协议响应、账号或密钥写入日志或界面。
    private static InvalidOperationException ConnectionError(JsonElement error, string stage = "turn/completed")
    {
        string detail = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message)
            ? message.ToString() : "";
        var category = "";
        if (error.ValueKind == JsonValueKind.Object)
        {
            if (error.TryGetProperty("codexErrorInfo", out var info))
                category = info.ValueKind == JsonValueKind.Object ? info.EnumerateObject().Select(p => p.Name).FirstOrDefault() ?? "" : info.ToString();
            else if (error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number)
                category = code.ToString();
        }
        var safeCategory = category.Length is > 0 and <= 48 && category.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
            ? category : "unknown";
        Framora.Utilities.Logger.Warn($"Codex {stage} ({safeCategory})");
        var reason = (safeCategory + " " + detail).ToLowerInvariant() switch
        {
            var e when e.Contains("ratelimit") || e.Contains("too many requests") => "Codex 请求过于频繁，请稍后重试。",
            var e when e.Contains("limit") || e.Contains("quota") || e.Contains("budget") => "Codex 当前额度不足，请稍后再试。",
            var e when e.Contains("login") || e.Contains("authentication") || e.Contains("unauthorized") => "请在 Codex 完成登录，再点击重连。",
            var e when e.Contains("overloaded") || e.Contains("servererror") || e.Contains("unavailable") => "Codex 服务暂时繁忙，请稍后重试。",
            var e when e.Contains("network") || e.Contains("connect") || e.Contains("stream") || e.Contains("failedattempt") => "Codex 网络连接中断，请稍后重试。",
            var e when e.Contains("modelnotfound") || e.Contains("model is") => "当前 Codex 模型不可用，请检查模型设置。",
            var e when e.Contains("invalid") || e.Contains("badrequest") => "Codex 不支持本次请求，请检查 CLI 版本、模型或画面输入。",
            _ => $"Codex 未完成选段（{stage} / {safeCategory}），请重试。"
        };
        return new InvalidOperationException(reason);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                using var stop = new CancellationTokenSource(750);
                try
                {
                    if (_turnId != null && !_completed)
                        await WriteAsync(new { id = ++_id, method = "turn/interrupt", @params = new { threadId = _threadId, turnId = _turnId } }, stop.Token)
                            .ConfigureAwait(false);
                    _process.StandardInput.Close();
                    await _process.WaitForExitAsync(stop.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or OperationCanceledException or InvalidOperationException)
                { LocalProcess.Stop(_process); }
            }
            await _process.WaitForExitAsync().ConfigureAwait(false);
            await _stderr.ConfigureAwait(false);
        }
        finally
        {
            _process.Dispose();
            _workspace.Dispose();
        }
    }
}
