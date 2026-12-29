using System.Text.Json;
using Framora.Services;
using Xunit;

namespace Framora.Tests;

public class BatchConnectionTests
{
    [Fact]
    public void ImageEventsRequireFilesWithinAnApprovedRootWithoutLinkedParents()
    {
        using var temp = new ScratchDirectory();
        string root = Directory.CreateDirectory(Path.Combine(temp.Folder, "generated_images")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(root, "thread")).FullName;
        string outside = Directory.CreateDirectory(root + "-other").FullName;
        string image = Path.Combine(nested, "image.png");
        string other = Path.Combine(outside, "image.png");
        File.Copy(AnimationTests.Fox, image);
        File.Copy(AnimationTests.Fox, other);
        Assert.True(CodexConnection.IsTrustedImage(image, outside, root));
        Assert.False(CodexConnection.IsTrustedImage(other, root));
        Assert.False(CodexConnection.IsTrustedImage(Path.Combine(root, "..", "generated_images-other", "image.png"), root));
        Assert.False(CodexConnection.IsTrustedImage("image.png", root));
        if (OperatingSystem.IsWindows()) return;
        string link = Path.Combine(root, "symlink");
        Directory.CreateSymbolicLink(link, outside);
        Assert.False(CodexConnection.IsTrustedImage(Path.Combine(link, "image.png"), root));
        string fileLink = Path.Combine(nested, "linked.png");
        File.CreateSymbolicLink(fileLink, other);
        Assert.False(CodexConnection.IsTrustedImage(fileLink, root));
    }

    // 模拟 Codex 的标准输入输出，包括额外授权请求与无关线程事件。不访问已登录的模型。
    [Fact]
    public async Task ConnectionSendsOneReadOnlyTurnWithNoProjectPathsAndRejectsToolRequests()
    {
        if (OperatingSystem.IsWindows()) return;
        using var temp = new ScratchDirectory();
        var mock = Path.Combine(temp.Folder, "codex-test");
        var source = new BatchRequest("跳跃去绿幕，奔跑保留场景",
            [new(1, "跳跃.mp4", 2000, 24, 480, 352, [1, 2]), new(2, "奔跑.mp4", 4000, 24, 960, 540, [3, 4])],
            new("last", 2000, 12, "none", false, false, true, 6, true, 256, "none"));
        var plan = new
        {
            action = "preview", explanation = "已按素材分别建议。",
            steps = source.Sources.Select(v => source.Defaults.For(v) with { Key = v.Id == 1 ? "auto" : "none" }).ToArray()
        };
        var message = new
        {
            method = "item/completed", @params = new
            {
                threadId = "project", turnId = "answer",
                item = new { type = "agentMessage", text = JsonSerializer.Serialize(plan, JsonSerializerOptions.Web) }
            }
        };
        string script = """
            #!/bin/sh
            set -eu
            folder=$(dirname "$0")
            printf '%s\n' "$@" > "$folder/args.txt"
            for step in initialize initialized thread turn; do
              IFS= read -r data
              printf '%s\n' "$data" > "$folder/$step.json"
              case $step in
                initialize) echo '{"id":1,"result":{}}' ;;
                thread) echo '{"id":2,"result":{"thread":{"id":"project"}}}' ;;
                turn) echo '{"id":3,"result":{"turn":{"id":"answer"}}}' ;;
              esac
            done
            echo '{"method":"item/commandExecution/requestApproval","id":71,"params":{}}'
            IFS= read -r reject
            printf '%s\n' "$reject" > "$folder/reject.json"
            printf '%s\n' 'REPLY'
            echo '{"method":"item/completed","params":{"threadId":"another","item":{"type":"agentMessage","text":"wrong"}}}'
            echo '{"method":"turn/completed","params":{"threadId":"project","turn":{"id":"answer","status":"completed","items":[]}}}'
            """.Replace("REPLY", JsonSerializer.Serialize(message), StringComparison.Ordinal);
        await File.WriteAllTextAsync(mock, script);
        File.SetUnixFileMode(mock, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var result = await new CodexService(() => mock).PlanBatchAsync(source, lifetime.Token);
        Assert.Equal("auto", result.Steps[0].Key);
        Assert.Equal("none", result.Steps[1].Key);
        string Read(string file) => File.ReadAllText(Path.Combine(temp.Folder, file));
        Assert.Contains("features.image_generation=false", Read("args.txt"));
        using var thread = JsonDocument.Parse(Read("thread.json"));
        Assert.True(thread.RootElement.GetProperty("params").GetProperty("ephemeral").GetBoolean());
        Assert.Equal("read-only", thread.RootElement.GetProperty("params").GetProperty("sandbox").GetString());
        Assert.DoesNotContain(temp.Folder, Read("turn.json"));
        using var turn = JsonDocument.Parse(Read("turn.json"));
        var parameters = turn.RootElement.GetProperty("params");
        Assert.False(parameters.GetProperty("sandboxPolicy").GetProperty("networkAccess").GetBoolean());
        var input = parameters.GetProperty("input");
        Assert.Equal(3, input.GetArrayLength());
        using var json = JsonDocument.Parse(input[0].GetProperty("text").GetString()!);
        Assert.Equal(source.Instruction, json.RootElement.GetProperty("instruction").GetString());
        Assert.Equal("跳跃.mp4", json.RootElement.GetProperty("sources")[0].GetProperty("name").GetString());
        Assert.EndsWith("AQI=", input[1].GetProperty("url").GetString());
        Assert.EndsWith("AwQ=", input[2].GetProperty("url").GetString());
        Assert.False(parameters.GetProperty("outputSchema").GetProperty("properties").GetProperty("steps")
            .GetProperty("items").GetProperty("additionalProperties").GetBoolean());
        using var error = JsonDocument.Parse(Read("reject.json"));
        Assert.Equal(-32601, error.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }
}
