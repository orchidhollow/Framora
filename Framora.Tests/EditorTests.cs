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
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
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
        using var model = new MainWindowViewModel(new FrameExtractorService(), assistant, api, new MediaCatalog(temp.Folder))
            { OutputDirectory = Path.Combine(temp.Folder, "results") };
        var window = new MainWindow { DataContext = model };
        window.Show();
        async Task WaitAsync()
        {
            await Task.Delay(40, ct);
            while (model.IsBusy || model.ConnectCommand.IsRunning) await Task.Delay(10, ct);
        }
        void Click(string name) => Press(window.FindControl<Button>(name)!);
        void Press(Button button)
        {
            Assert.True(button.IsEffectivelyEnabled);
            var point = button.TranslatePoint(new Rect(button.Bounds.Size).Center, window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
        try
        {
            await WaitAsync();
            Assert.False(model.HasProject);
            model.ProjectParent = temp.Folder;
            var home = window.FindControl<ProjectHome>("HomeScreen")!;
            Assert.True(home.IsEffectivelyVisible);
            Press(home.FindControl<Button>("DemoProject")!);
            await WaitAsync();
            Assert.True(model.HasProject, model.StatusText);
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
            await model.OpenAsync(model.Library.Single(i => i.Name == "暮色疾跑").Path);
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

            Assert.Equal(5, model.Library.Count);
            foreach (var video in model.Library.Where(i => i.CanBatch).Take(2)) video.Checked = true;
            model.Pause();
            var beforeBatch = model.Source;
            string output = model.OutputDirectory;
            model.OutputDirectory = Path.Combine(temp.Folder, "batch-export");
            Press(window.FindControl<LibraryPanel>("Assets")!.FindControl<Button>("BatchButton")!);
            await WaitAsync();
            Assert.Equal(4, model.BatchRows.Count);
            Assert.Equal(2, model.BatchRows.Count(r => r.Item.Checked));
            Assert.True(model.CanBatchPreview && !model.CanBatchAsk);
            model.Batch.Prompt = "各取最后 1 秒，绿幕抠图，统一 128 像素";
            model.Batch.Unity = true;
            await WaitAsync();
            Press(window.FindControl<BatchPanel>("BatchScreen")!.FindControl<Button>("PlanBatch")!);
            await WaitAsync();
            Assert.Null(assistant.LastBatch!.Sources[0].Storyboard);
            Assert.Equal("暮色疾跑 (Dusk-Run.mp4)", assistant.LastBatch.Sources[0].Name);
            Assert.Equal("绿幕 · 跳跃 (Fox-Green.mp4)", assistant.LastBatch.Sources[1].Name);
            Assert.All(assistant.LastBatch.Sources, x => Assert.DoesNotContain("/", x.Name));
            Assert.True(model.CanBatchExport, model.StatusText);
            Assert.All(model.BatchRows, row => Assert.Equal(row.Item.Checked, row.Ready));
            Assert.Null(model.BatchRows[0].Snapshot!.Output.Edits?.Key);
            Assert.NotNull(model.BatchRows[1].Snapshot!.Output.Edits?.Key);
            var batchScreen = window.FindControl<BatchPanel>("BatchScreen")!;
            var untouched = model.BatchRows[0].Snapshot;
            var initialPreview = model.BatchRows[1].Snapshot;
            var request = assistant.LastBatch;
            model.FocusBatchItem(model.BatchRows[1]);
            await WaitAsync();
            var adjustment = Assert.IsType<BatchAdjustment>(model.BatchFocus);
            Assert.Equal(initialPreview!.Step, adjustment.Read());
            Assert.False(model.CanBatchExport);
            adjustment.Start = 1.5m;
            adjustment.Hue = 80;
            adjustment.Playback = 6;
            adjustment.Form.Extra = "APNG";
            Press(batchScreen.FindControl<Button>("RepreviewItem")!);
            await WaitAsync();
            Assert.True(adjustment.CanApply, model.StatusText);
            Assert.Equal(6, adjustment.Shown.Snapshot!.Count);
            Assert.Same(initialPreview, model.BatchRows[1].Snapshot);
            adjustment.End = 3;
            Assert.False(adjustment.CanApply);
            model.ApplyAdjustment();
            Assert.True(model.HasBatchFocus);
            adjustment.End = 2;
            await WaitAsync();
            Press(batchScreen.FindControl<Button>("AdoptItem")!);
            await WaitAsync();
            Assert.False(model.HasBatchFocus);
            Assert.Same(request, assistant.LastBatch);
            Assert.Same(untouched, model.BatchRows[0].Snapshot);
            Assert.Equal(80, model.BatchRows[1].Snapshot!.Step.Hue);
            Assert.Equal("apng", model.BatchRows[1].Snapshot!.Step.Extra);
            Assert.Equal(6, model.BatchRows[1].Snapshot!.Step.PlaybackFps);
            Assert.True(model.CanBatchExport);
            model.FocusBatchItem(model.BatchRows[0]);
            model.BatchFocus!.Form.Size = 192;
            await model.PreviewAdjustmentAsync();
            Assert.True(model.BatchFocus.CanApply);
            model.CloseBatchFocus();
            Assert.Same(untouched, model.BatchRows[0].Snapshot);
            Assert.True(model.CanBatchExport);
            Assert.False(Directory.Exists(model.OutputDirectory));
            await model.ConfirmBatchAsync();
            Assert.False(Directory.Exists(model.OutputDirectory));
            model.ReviewBatch();
            Assert.Equal(2, model.BatchChecklist.Length);
            model.BatchRows[1].Item.Checked = false;
            Assert.False(model.BatchReview);
            Assert.Empty(model.BatchChecklist);
            model.Batch.Boards = true;
            Assert.False(model.CanBatchExport);
            await model.PreviewBatchAsync("ai");
            Assert.NotNull(Assert.Single(assistant.LastBatch.Sources).Storyboard);
            Assert.False(model.BatchRows[1].Ready);
            model.ReviewBatch();
            Assert.True(model.BatchReview);
            await model.ConfirmBatchAsync();
            Assert.True(model.HasResult, model.StatusText);
            var batch = Assert.Single(Directory.GetDirectories(model.ResultFolder!));
            Assert.Equal(12, Directory.GetFiles(batch, "frame_*.png").Length);
            Assert.True(File.Exists(Path.Combine(batch, "Animation.unitypackage")));
            model.SelectBatch("all");
            assistant.WaitForCancellation = true;
            var job = model.PreviewBatchAsync("ai");
            model.Cancel();
            await job;
            assistant.WaitForCancellation = false;
            Assert.False(model.CanBatchExport);
            model.Batch.Boards = false;
            await model.PreviewBatchAsync();
            Assert.True(model.CanBatchExport, model.StatusText);
            model.CloseBatch();
            Assert.Equal(beforeBatch, model.Source);
            Assert.Empty(model.BatchRows);
            Assert.False(model.BatchOpen);
            Assert.True(model.CanExport);
            model.OutputDirectory = output;
            string clipPath = Path.Combine(temp.Folder, "测试 动作 01.mp4");
            string secondPath = Path.Combine(temp.Folder, "测试 动作 02.mp4");
            string imagePath = Path.Combine(temp.Folder, "角色.png");
            File.Copy(AnimationTests.Green, clipPath);
            File.Copy(MainWindowViewModel.SamplePath, secondPath);
            File.Copy(AnimationTests.Fox, imagePath);
            await model.ImportAsync([clipPath, secondPath, clipPath, imagePath, Path.Combine(temp.Folder, "missing.mp4")]);
            Assert.Equal(8, model.Library.Count);
            string CopyOf(string path) => Path.Combine(model.ProjectFolder, "Media", Path.GetFileName(path));
            Assert.NotEqual(clipPath, model.Source!.FilePath);
            clipPath = CopyOf(clipPath);
            secondPath = CopyOf(secondPath);
            imagePath = CopyOf(imagePath);
            Assert.Equal(clipPath, model.Source!.FilePath);
            Assert.Equal(8, ProjectWorkspace.Open(model.ProjectFolder).Paths.Length);
            Assert.Equal(24, model.Cells.Count);
            model.Format = "JPG";
            await model.ApplyKeyAsync();
            Assert.True(model.HasColorKey, model.StatusText);
            Assert.Equal("PNG", model.Format);
            Click("StudioButton");
            await WaitAsync();
            Assert.True(model.StudioOpen && model.Analyzed, model.StatusText);
            Assert.NotEmpty(model.Loops);
            var loop = model.Loops[0];
            model.TryLoop(loop);
            Assert.True(model.HasLoop && model.IsPlaying);
            await model.TrimLoopAsync();
            Assert.Equal(loop.Length, model.Cells.Count);
            Assert.False(model.HasLoop);
            await model.UndoFramesAsync();
            Assert.Equal(24, model.Cells.Count);
            model.SwitchTab("抠图");
            model.ChangeTool("吸取底色");
            Assert.NotNull(model.RawView);
            await WaitAsync();
            var surface = window.FindControl<FrameStudio>("FrameLab")!.FindControl<Grid>("ArtSurface")!;
            var picked = surface.TranslatePoint(new Point(10, 10), window)!.Value;
            window.MouseMove(picked);
            window.MouseDown(picked, MouseButton.Left);
            window.MouseUp(picked, MouseButton.Left);
            await WaitAsync();
            Assert.Equal("自定义", model.KeyColor);
            Assert.Null(model.RawView);
            model.ChangeTool("保护颜色");
            model.PickColor(new(0.3, 0.3));
            Assert.Single(model.ProtectedColors);
            model.RemoveProtected(model.Swatches[0]);
            model.SwitchTab("精修");
            model.Scope = "勾选帧";
            model.Cells[0].Selected = true;
            model.Cells[1].Selected = true;
            model.Hue = 90;
            await model.ApplyGradeAsync();
            Assert.Equal(2, model.Cells.Count(c => c.Selected));
            model.ChangeTool("橡皮擦");
            await model.StrokeAsync([new(0.5, 0.5)]);
            Assert.False(model.HasError, model.StatusText);
            await model.UndoFramesAsync();
            await model.UndoFramesAsync();
            model.SwitchTab("画布");
            model.CanvasPreset("256");
            await model.ApplyCanvasAsync();
            Assert.Equal(256, model.CurrentFrame!.PixelSize.Width);
            Assert.Equal(256, model.CurrentFrame.PixelSize.Height);
            await model.UndoFramesAsync();
            Assert.Equal(480, model.CurrentFrame!.PixelSize.Width);
            model.CloseStudio();
            Assert.False(model.StudioOpen);
            model.FrameTab("frames");
            model.MarkFrames("alternate");
            Assert.Equal(12, model.Cells.Count(c => c.Selected));
            await model.EditFramesAsync("keep");
            Assert.Equal(12, model.Cells.Count);
            await model.EditFramesAsync("reverse");
            model.InspectFrame(model.Cells[0]);
            Assert.Equal(1833, model.PlayheadMs);
            await model.UndoFramesAsync();
            model.InspectFrame(model.Cells[0]);
            Assert.Equal(0, model.PlayheadMs);
            model.UnityPackage = true;
            model.IncludeSheet = true;
            model.ReviewExport();
            Assert.Contains("Unity", model.ConfirmationText);
            Assert.Contains("12 帧", model.ConfirmationText);
            await model.ConfirmExportAsync();
            Assert.True(File.Exists(Path.Combine(model.ResultFolder!, UnityPackageWriter.PackageName)), model.StatusText);
            await model.ChooseAssetAsync(model.Library.Single(i => i.Path == secondPath));
            Assert.False(model.HasFrameEdits);
            Assert.False(model.UnityPackage);
            await model.ChooseAssetAsync(model.Library.Single(i => i.Path == clipPath));
            Assert.Equal(12, model.Cells.Count);
            Assert.True(model.HasColorKey && model.UnityPackage && model.FramesPanel);
            await model.ChooseAssetAsync(model.Library.Single(i => i.Path == imagePath));
            Assert.True(model.HasReference);
            Assert.True(model.IsCreateMode);
            Assert.False(model.CanAsk);
            Assert.False(model.CanExport);
            model.Prompt = "向右奔跑";
            await WaitAsync();
            Click("GenerateButton");
            await WaitAsync();
            Assert.True(model.IsReviewingArtwork && model.IsSheetReview, model.StatusText);
            Assert.NotNull(model.CandidatePose);
            Assert.False(model.CanExport || model.CanEdit);
            Assert.False(Directory.Exists(model.GeneratedDirectory));
            Assert.Single(assistant.LastImages);
            Assert.DoesNotContain(imagePath, assistant.LastArtPrompt);
            Assert.Contains(model.Prompt, assistant.LastArtPrompt);
            model.RejectArtwork();
            Assert.False(Directory.Exists(model.GeneratedDirectory));
            Assert.False(model.IsReviewingArtwork);
            Assert.True(model.IsCreateMode);
            Assert.Equal(clipPath, model.Source.FilePath);

            // 图片参考与选段文字彼此隔离，修帧仅发送编辑后的当前帧及相邻帧。
            Click("RepairTab");
            await WaitAsync();
            Assert.True(model.CanRepair);
            Assert.Empty(model.Prompt);
            model.InspectFrame(model.Cells[3]);
            var current = model.CurrentFrame;
            var target = model.PlayheadMs;
            model.Prompt = "修正围巾";
            await WaitAsync();
            Click("RepairButton");
            await WaitAsync();
            Assert.True(model.IsReviewingArtwork && !model.IsSheetReview, model.StatusText);
            Assert.Same(current, model.CurrentFrame);
            Assert.Equal(3, assistant.LastImages.Count);
            Assert.Contains("修正围巾", assistant.LastArtPrompt);
            Assert.Contains(model.ActiveColor, assistant.LastArtPrompt);
            var originalFrames = await new FrameExtractorService().PreviewAsync(model.Source, new(0, 2000, 12), ct);
            Assert.Equal(originalFrames.Images[6], assistant.LastImages[0]);
            Assert.Equal(originalFrames.Images[4], assistant.LastImages[1]);
            Assert.Equal(originalFrames.Images[8], assistant.LastImages[2]);
            model.RejectArtwork();
            Assert.Same(current, model.CurrentFrame);
            Assert.DoesNotContain(model.Cells, c => c.Repaired);
            await model.RepairAsync();
            await model.AcceptArtworkAsync();
            Assert.Equal(target, model.PlayheadMs);
            Assert.Equal(3, Assert.Single(model.Cells, c => c.Repaired).Position);
            model.PlaybackFps = 6;
            Assert.Equal("2 秒", model.AnimationLength);
            model.ReviewExport();
            Assert.Contains("播放 6 fps", model.ConfirmationText);
            model.BackToEditor();
            Assert.True(model.CanSaveProgress);
            await model.SaveProgressAsync();
            Assert.False(model.HasError, model.StatusText);
            using (var restarted = new MainWindowViewModel(new FrameExtractorService(), assistant, api, new MediaCatalog(temp.Folder)))
            {
                await restarted.OpenProjectAsync(model.ProjectFolder);
                Assert.Equal(clipPath, restarted.Source?.FilePath);
                Assert.True(restarted.HasColorKey && restarted.FramesPanel && restarted.UnityPackage, restarted.StatusText);
                Assert.Equal(12, restarted.Cells.Count);
                Assert.Equal(6, restarted.PlaybackFps);
                Assert.Equal(3, Assert.Single(restarted.Cells, c => c.Repaired).Position);
                Assert.Equal(target, restarted.PlayheadMs);
                Assert.Empty(restarted.Prompt);
                Assert.False(restarted.CanUndo);
            }
            model.StartSeconds = .5m;
            Assert.False(model.CanExport);
            await model.RestoreRangeAsync();
            Assert.Equal(0m, model.StartSeconds);
            model.StartSeconds = .5m;
            await model.PreviewAsync();
            Assert.Equal(18, model.Cells.Count);
            Assert.True(model.HasColorKey);
            Assert.DoesNotContain(model.Cells, c => c.Repaired);
            Assert.True(model.CanRestoreRange);
            await model.RestoreRangeAsync();
            model.Pause();
            Assert.Equal(12, model.Cells.Count);
            Assert.Equal(3, Assert.Single(model.Cells, c => c.Repaired).Position);
            Assert.Equal(6, model.PlaybackFps);
            Assert.True(model.CanUndo);
            await model.EditFramesAsync("reverse");
            Assert.Equal(8, Assert.Single(model.Cells, c => c.Repaired).Position);
            await model.UndoFramesAsync();
            await model.UndoFramesAsync();
            Assert.DoesNotContain(model.Cells, c => c.Repaired);
            Assert.Equal(12, model.Cells.Count);
            Assert.True(model.HasColorKey && model.CanRepair);
            Click("CreateTab");
            await WaitAsync();
            Assert.Equal("向右奔跑", model.Prompt);
            assistant.WaitForCancellation = true;
            var waiting = model.GenerateCharacterAsync();
            model.Cancel();
            await waiting.WaitAsync(ct);
            Assert.False(model.IsReviewingArtwork || model.IsBusy);
            Assert.False(Directory.Exists(model.GeneratedDirectory));
            assistant.WaitForCancellation = false;

            model.RemoveAsset(model.Library.Single(i => i.Path == imagePath));
            Assert.True(File.Exists(imagePath));
            Assert.False(model.HasReference);
            Assert.Equal(7, ProjectWorkspace.Open(model.ProjectFolder).Paths.Length);

            var gridPath = Path.Combine(temp.Folder, "九宫格.png");
            await File.WriteAllBytesAsync(gridPath, AnimationTests.NinePoses(), ct);
            await model.ImportAsync([gridPath]);
            Assert.True(model.CanSplit);
            var calls = assistant.ArtCalls;
            await model.SplitCharacterAsync();
            Assert.Equal(calls, assistant.ArtCalls);
            Assert.True(model.IsReviewingArtwork && model.IsSheetReview);
            int oldExports = Directory.GetDirectories(model.OutputDirectory).Length;
            await model.AcceptArtworkAsync();
            Assert.True(model.GeneratedVideo && model.IsSelectionMode, model.StatusText);
            Assert.True(model.FramesPanel && model.IncludeSheet && model.UnityPackage && model.HasColorKey);
            Assert.Equal(3, model.Columns);
            Assert.Equal(9, model.Cells.Count);
            Assert.Equal(9m, model.Fps);
            Assert.False(model.HasReference);
            Assert.True(File.Exists(model.Source!.FilePath));
            Assert.Contains(model.Source!.FilePath, ProjectWorkspace.Open(model.ProjectFolder).Paths);
            Assert.Equal(oldExports, Directory.GetDirectories(model.OutputDirectory).Length);
            model.ReviewExport();
            Assert.True(model.IsConfirming);
            Assert.Contains("9 帧", model.ConfirmationText);
            await model.ConfirmExportAsync();
            Assert.Equal(9, Directory.GetFiles(model.ResultFolder!, "frame_*.png").Length);
            Assert.True(File.Exists(Path.Combine(model.ResultFolder!, UnityPackageWriter.PackageName)));

            // 显式选择 API 后，只有点击图像命令才发图片，禁用后重新走本机助手。
            model.OpenSettings();
            model.DraftEnabled = true;
            model.DraftImageModel = "image-preview";
            await model.SaveSettingsAsync();
            Assert.True(model.ApiMode);
            model.ChooseMode("repair");
            handler.Image = AnimationTests.NinePoses();
            Assert.Equal(2, handler.Calls);
            await model.RepairAsync();
            Assert.Equal(3, handler.Calls);
            Assert.Contains("image-preview", handler.Body);
            Assert.EndsWith("/images/edits", handler.Address);
            Assert.True(model.IsReviewingArtwork, model.StatusText);
            model.RejectArtwork();
            model.OpenSettings();
            model.DraftEnabled = false;
            await model.SaveSettingsAsync();
            Assert.False(model.ApiMode);
            await model.ChooseAssetAsync(model.Library.Single(i => i.Name == "角色 · 小狐狸"));
            model.Prompt = "抬手";
            await model.GenerateCharacterAsync();
            Assert.True(model.IsReviewingArtwork);
            Assert.Equal(3, handler.Calls);
            model.RejectArtwork();
            await model.ProjectHomeAsync();
            Assert.False(model.HasProject, model.StatusText);
            Assert.False(model.HasReference);
            Assert.Empty(model.Prompt);
            Assert.Empty(model.Library);
            Assert.Single(model.RecentProjects);
            model.NewName = "另一个项目";
            await model.CreateProjectAsync();
            Assert.True(model.HasProject);
            Assert.Empty(model.Library);
            Assert.False(model.CanBatch);
            model.PrepareSequence([gridPath]);
            Assert.True(model.SequenceDialog);
            model.TileColumns = 3;
            model.TileRows = 3;
            model.TileCount = 8;
            model.SequenceRate = 8;
            await model.ImportSequenceAsync();
            Assert.False(model.SequenceDialog);
            Assert.True(model.FramesPanel);
            Assert.Equal(8, model.Cells.Count);
            await model.ApplyKeyAsync();
            await model.OpenStudioAsync("精修");
            await WaitAsync();
            model.InspectFrame(model.Cells[3]);
            model.Scope = "当前帧";
            model.ChangeTool("橡皮擦");
            model.Diameter = 23;
            var from = surface.TranslatePoint(new Point(surface.Bounds.Width * .32, surface.Bounds.Height * .45), window)!.Value;
            var to = surface.TranslatePoint(new Point(surface.Bounds.Width * .68, surface.Bounds.Height * .55), window)!.Value;
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left);
            await WaitAsync();
            model.Hue = 60;
            await model.ApplyGradeAsync();
            model.CanvasPreset("128");
            await model.ApplyCanvasAsync();
            model.CloseStudio();
            model.ExportZip = model.ExportApng = true;
            var project = model.ProjectFolder;
            var latest = model.Source!;
            var saved = new ClipStore(Path.Combine(project, "Drafts"), ProjectWorkspace.Open(project));
            Assert.Null(await saved.LoadAsync(latest, ct));
            window.Close();
            for (int i = 0; i < 100 && window.IsVisible; i++) await Task.Delay(20, ct);
            Assert.False(window.IsVisible, model.StatusText);
            var draft = await saved.LoadAsync(latest, ct);
            Assert.NotNull(draft);
            Assert.Equal(60, draft.Edits.LayerAt(3)?.Grade?.Hue);
            Assert.Single(draft.Edits.LayerAt(3)!.Strokes!);
            Assert.Equal(128, draft.Edits.Canvas?.Width);
            Assert.Equal(AnimationExtras.Zip | AnimationExtras.Apng, draft.Extras);
            using var reopened = new MainWindowViewModel(new FrameExtractorService(), assistant, api, new MediaCatalog(temp.Folder));
            await reopened.OpenProjectAsync(project);
            Assert.Equal(latest, reopened.Source);
            Assert.True(reopened.ExportApng && reopened.ExportZip);
            Assert.Equal(128, reopened.CurrentFrame!.PixelSize.Width);
        }
        finally { if (window.IsVisible) window.Close(); }
    }

    private sealed class TestAssistant : ICodexService
    {
        public BatchRequest? LastBatch { get; private set; }
        public async Task<BatchProposal> PlanBatchAsync(BatchRequest request, CancellationToken ct)
        {
            LastBatch = request;
            if (WaitForCancellation) await Task.Delay(Timeout.Infinite, ct);
            if (Fail) throw new InvalidOperationException("模拟服务不可用");
            return new("只对绿幕抠图，取各自最后一秒。", request.Sources.Select(video => request.Defaults.For(video)
                with { StartMs = video.DurationMs - 1000, Key = video.Name.Contains("Green") ? "auto" : "none",
                    Size = 128, Columns = 4, PlaybackFps = 8 }).ToArray());
        }
        public bool Fail { get; set; }
        public bool WaitForCancellation { get; set; }
        public SelectionRequest? Last { get; private set; }
        public int ArtCalls { get; private set; }
        public string LastArtPrompt { get; private set; } = "";
        public IReadOnlyList<byte[]> LastImages { get; private set; } = [];
        public async Task<byte[]> GenerateImageAsync(string prompt, IReadOnlyList<byte[]> images, CancellationToken ct)
        {
            ArtCalls++;
            LastImages = images;
            LastArtPrompt = prompt;
            if (WaitForCancellation) await Task.Delay(Timeout.Infinite, ct);
            return images.Count == 1 ? AnimationTests.NinePoses() : images[1];
        }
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
