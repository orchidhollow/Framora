using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Framora.Controls;
using Framora.Models;
using Framora.Services;
using Framora.Services.Api;
using Framora.ViewModels;
using Framora.Views;
using Xunit;

namespace Framora.Tests;

public class EditorTests
{
    [MediaFact]
    public void StudioRequiresCurrentPreviewAndExplicitConfirmation()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        AppBuilder.Configure<App>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        Exception? failure = null;
        var finished = false;
        Dispatcher.UIThread.Post(async () =>
        {
            try { await ExerciseEditorAsync(limit.Token); finished = true; }
            catch (Exception error) { failure = error; }
            finally { limit.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(limit.Token);
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        Assert.True(finished);
    }

    private static async Task ExerciseEditorAsync(CancellationToken ct)
    {
        using var temp = new ScratchDirectory();
        var assistant = new TestAssistant();
        var handler = new FakeApi();
        using var api = new ApiKeyService(new ApiConfiguration(Path.Combine(temp.Folder, "api.json"), new FakeVault()), handler);
        using var model = new MainWindowViewModel(new FrameExtractorService(), assistant, api)
            { OutputDirectory = Path.Combine(temp.Folder, "results") };
        var window = new MainWindow { DataContext = model };
        window.Show();
        async Task WaitAsync()
        {
            await Task.Delay(40, ct);
            while (model.IsBusy || model.ConnectCommand.IsRunning) await Task.Delay(10, ct);
        }
        void Click(string name)
        {
            var button = window.FindControl<Button>(name)!;
            Assert.True(button.IsEffectivelyEnabled);
            var point = button.TranslatePoint(new Rect(button.Bounds.Size).Center, window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
        try
        {
            await WaitAsync();
            Assert.True(model.Connected && model.CanPlay && model.IsPlaying, model.StatusText);
            Assert.True(model.IsSample);
            Assert.False(model.ShareStoryboard);
            model.Pause();
            model.Seek(0);
            model.Step("back");
            Assert.True(model.PlayheadMs > 3800);
            model.Step("next");
            Assert.Equal(0, model.PlayheadMs);
            model.TogglePlay();
            await Task.Delay(200, ct);
            Assert.True(model.PlayheadMs > 0);
            model.Pause();

            var timeline = window.FindControl<FrameTimeline>("Timeline")!;
            var start = timeline.TranslatePoint(new Point(8, 32), window)!.Value;
            var oneSecond = new Point(start.X + (timeline.Bounds.Width - 16) / 4, start.Y);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(oneSecond, RawInputModifiers.LeftMouseButton);
            window.MouseUp(oneSecond, MouseButton.Left);
            await WaitAsync();
            Assert.Equal(1m, model.StartSeconds);
            Assert.True(model.CanExport);
            model.Prompt = "截取中间两秒，生成 6 列精灵图";
            await WaitAsync();
            Click("AskButton");
            await WaitAsync();
            Assert.Null(assistant.Last!.Storyboard);
            Assert.True(model.IncludeSheet);
            Assert.Equal(3m, model.EndSeconds);
            Assert.True(model.IsFresh);
            Assert.False(Directory.Exists(model.OutputDirectory));
            await model.ConfirmExportAsync();
            Assert.False(Directory.Exists(model.OutputDirectory));

            var original = model.Source;
            await model.OpenAsync(Path.Combine(temp.Folder, "missing.mp4"));
            Assert.True(model.HasError);
            Assert.Same(original, model.Source);
            Assert.Equal(1m, model.StartSeconds);
            Assert.Equal(3m, model.EndSeconds);
            Assert.True(model.CanExport);

            assistant.WaitForCancellation = true;
            var pending = model.AskAsync();
            Assert.True(model.IsBusy);
            model.Cancel();
            await pending.WaitAsync(ct);
            Assert.False(model.IsBusy);
            Assert.False(model.CanExport);
            Assert.Equal("上次预览", model.PreviewLabel);
            Assert.Equal(3m, model.EndSeconds);
            Assert.False(Directory.Exists(model.OutputDirectory));
            assistant.WaitForCancellation = false;
            await model.PreviewAsync();
            Assert.True(model.CanExport);

            model.EndSeconds = 3.5m;
            Assert.False(model.CanExport);
            model.ReviewExport();
            Assert.False(model.IsConfirming);
            model.ShareStoryboard = true;
            assistant.Fail = true;
            await model.AskAsync();
            Assert.True(model.HasError);
            Assert.NotNull(assistant.Last.Storyboard);
            Assert.False(model.CanExport);
            Assert.False(Directory.Exists(model.OutputDirectory));
            assistant.Fail = false;
            await model.AskAsync();
            Assert.True(model.CanExport);
            Click("ExportButton");
            await WaitAsync();
            Assert.True(model.IsConfirming);
            Assert.Contains("24 帧", model.ConfirmationText);
            Assert.True(model.HasSheetPreview);
            Assert.False(Directory.Exists(model.OutputDirectory));
            model.BackToEditor();
            Assert.False(model.HasSheetPreview);
            Assert.False(Directory.Exists(model.OutputDirectory));
            model.ReviewExport();
            model.Columns = 5;
            await model.ConfirmExportAsync();
            Assert.False(Directory.Exists(model.OutputDirectory));
            model.Columns = 6;
            model.ReviewExport();
            await WaitAsync();
            Click("ConfirmButton");
            await WaitAsync();
            Assert.True(model.HasResult, model.StatusText);
            Assert.Contains("已导出 24 帧", model.StatusText);
            Assert.Equal(24, Directory.GetFiles(model.ResultFolder!, "frame_*.png").Length);
            Assert.True(File.Exists(Path.Combine(model.ResultFolder!, "sprite.json")));
            await model.OpenAsync(MainWindowViewModel.SamplePath);
            Assert.False(model.ShareStoryboard);
            Assert.False(model.HasResult);
            Click("SettingsButton");
            await WaitAsync();
            Assert.True(model.IsSettingsOpen);
            Assert.False(model.DraftEnabled);
            Assert.False(model.CanExport);
            model.DraftEnabled = true;
            await model.SaveSettingsAsync();
            Assert.True(model.IsSettingsOpen);
            Assert.NotEmpty(model.SettingsError);
            model.DraftKey = "temporary-secret";
            model.DraftBaseUrl = "https://custom.example/v1";
            Assert.Empty(model.DraftKey);
            model.CloseSettings();
            Assert.False(model.ApiMode);
            model.ShareStoryboard = true;
            model.OpenSettings();
            model.DraftEnabled = true;
            model.DraftKey = "temporary-secret";
            await model.SaveSettingsAsync();
            Assert.True(model.ApiMode);
            Assert.False(model.ShareStoryboard);
            Assert.Empty(model.DraftKey);
            Assert.Equal(0, handler.Calls);
            await model.ConnectAsync();
            Assert.Equal(1, handler.Calls);
            model.Prompt = "按时间选择";
            await model.AskAsync();
            Assert.Equal(2, handler.Calls);
            Assert.True(model.CanExport);
            model.OpenSettings();
            model.DraftEnabled = false;
            await model.SaveSettingsAsync();
            Assert.False(model.ApiMode);
            await model.AskAsync();
            Assert.Equal(2, handler.Calls);
            Assert.True(model.CanExport);
        }
        finally { window.Close(); }
    }

    private sealed class TestAssistant : ICodexService
    {
        public bool Fail { get; set; }
        public bool WaitForCancellation { get; set; }
        public SelectionRequest? Last { get; private set; }
        public Task<bool> CheckAsync(CancellationToken ct) => Task.FromResult(true);
        public async Task<SelectionProposal> SelectAsync(SelectionRequest request, CancellationToken ct)
        {
            Last = request;
            if (WaitForCancellation) await Task.Delay(Timeout.Infinite, ct);
            if (Fail) throw new InvalidOperationException("模拟服务不可用");
            return new SelectionProposal(new(1000, 3000, 12), new("png", true, 6), "已选取中间两秒。");
        }
    }
}
