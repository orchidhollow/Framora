using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Framora.ViewModels;

namespace Framora.Views;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private MainWindowViewModel Model => (MainWindowViewModel)DataContext!;
    private bool _closing, _allowClose;
    public string[] StartupPaths { get; init; } = [];
    private static readonly FilePickerFileType ImageFiles = new("图片")
    {
        Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.svg"]
    };
    private static readonly FilePickerFileType VideoFiles = new("视频和图片")
    {
        Patterns = ["*.mp4", "*.avi", "*.mkv", "*.mov", "*.wmv", "*.flv", "*.webm", "*.m4v", "*.mpg", "*.mpeg", "*.gif", "*.apng", "*.zip", "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.svg"]
    };

    public MainWindow()
    {
        InitializeComponent();
        TimelinePanel.SizeChanged += (_, e) =>
        {
            // 在窄窗口里把宽度留给数值本身，可继续键入或用上下键微调。
            bool compact = e.NewSize.Width < 640;
            StartField.ShowButtonSpinner = EndField.ShowButtonSpinner = RateField.ShowButtonSpinner = !compact;
            AnimationRateField.ShowButtonSpinner = !compact;
            AnimationRateField.Width = compact ? 68 : 124;
            PlayerDuration.IsVisible = e.NewSize.Width >= 520;
        };
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, OnDragOver);
        DragDrop.AddDropHandler(this, OnDrop);
        _timer.Tick += (_, _) => Model.Tick();
        Opened += OnOpened;
        Closed += (_, _) =>
        {
            _timer.Stop();
            if (DataContext is MainWindowViewModel vm) vm.Dispose();
        };
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (Bounds.Width < 1160) vm.LibraryOpen = false;
        _timer.Start();
        var connect = vm.InitializeAssistantAsync();
        if (StartupPaths.Length != 0) await vm.HandleFilesAsync(StartupPaths);
        await connect;
    }

    internal async void OpenDocuments(string[] paths)
    {
        if (_closing || _allowClose || DataContext is not MainWindowViewModel vm) return;
        try
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            if (!vm.CanUseMain || !vm.CanEdit)
            {
                vm.ReportError("请先完成当前操作，再打开其他项目。");
                return;
            }
            await vm.HandleFilesAsync(paths);
        }
        catch (Exception ex) { vm.ReportError($"无法打开文件。{ex.Message}"); }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _allowClose || DataContext is not MainWindowViewModel vm) return;
        if (!vm.HasProject && !vm.SavingSettings && !vm.IsBusy) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        vm.Cancel();
        Dispatcher.UIThread.Post(() => SaveBeforeClosing(vm));
    }

    private async void SaveBeforeClosing(MainWindowViewModel vm)
    {
        try
        {
            if (vm.IsBusy || vm.SavingSettings)
            {
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Check(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (!vm.IsBusy && !vm.SavingSettings) ready.TrySetResult();
                }
                vm.PropertyChanged += Check;
                try { await ready.Task; }
                finally { vm.PropertyChanged -= Check; }
            }
            if (await vm.SaveWorkspaceAsync())
            {
                _allowClose = true;
                Close();
            }
            else
            {
                ContentLayer.IsEnabled = false;
                SaveFailure.IsVisible = true;
                RetryClose.Focus();
            }
        }
        catch (Exception ex)
        {
            vm.ReportError(ex.Message);
            ContentLayer.IsEnabled = false;
            SaveFailure.IsVisible = true;
        }
        finally { _closing = false; }
    }

    private void ContinueEditing(object? sender, RoutedEventArgs e)
    {
        SaveFailure.IsVisible = false;
        ContentLayer.IsEnabled = true;
    }
    private void RetrySave(object? sender, RoutedEventArgs e)
    {
        ContinueEditing(sender, e);
        Close();
    }
    private void DiscardUnsaved(object? sender, RoutedEventArgs e)
    {
        _allowClose = true;
        Close();
    }

    private async void BrowseInput(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                { Title = "批量导入视频和角色图", AllowMultiple = true, FileTypeFilter = [VideoFiles, FilePickerFileTypes.All] });
            if (files.Count > 0) await Model.ImportAsync(files.Select(f => f.TryGetLocalPath()).OfType<string>());
        }
        catch (Exception ex) { Model.ReportError($"无法导入素材。{ex.Message}"); }
    }

    internal async Task BrowseSequenceAsync()
    {
        if (!Model.CanEdit) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择一组图片、一张精灵图或一个 ZIP 压缩包",
                AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("静态图片或 ZIP") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp", "*.svg", "*.zip"] }]
            });
            if (files.Count > 0) await Model.PrepareSequenceAsync(files.Select(file => file.TryGetLocalPath()).OfType<string>());
        }
        catch (Exception ex) { Model.ReportError(ex.Message); }
    }

    private string? _workshopDirectory;
    private async void BrowseWorkshop(object? sender, RoutedEventArgs e)
    {
        if (!Model.CanEdit || !Model.IsCreateMode) return;
        try
        {
            var window = new WorkshopWindow();
            window.LoadLibrary(_workshopDirectory ?? Model.WorkshopDirectory, Model.Prompt);
            if (await window.ShowDialog<WorkshopChoice?>(this) is not { } choice) return;
            _workshopDirectory = choice.Directory;
            await Model.ApplyWorkshopAsync(choice.Action, choice.Sheet, choice.Import);
        }
        catch (Exception ex) { Model.ReportError($"无法打开动作工坊。{ex.Message}"); }
    }

    private async void BrowseReference(object? sender, RoutedEventArgs e) => await SelectPictureAsync(false);
    private async void BrowsePatch(object? sender, RoutedEventArgs e) => await SelectPictureAsync(true);

    private async Task SelectPictureAsync(bool patch)
    {
        if (!Model.CanEdit) return;
        Model.Pause();
        try
        {
            var items = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                { Title = patch ? "选择替换帧" : "选择角色或九宫格图片", FileTypeFilter = [ImageFiles] });
            if (items.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            if (patch) await Model.ReplaceFromFileAsync(path);
            else await Model.ImportAsync([path]);
        }
        catch (Exception ex) { Model.ReportError($"无法打开图片。{ex.Message}"); }
    }

    private async void PasteReference(object? sender, RoutedEventArgs e)
    {
        if (!Model.CanEdit || Clipboard == null) return;
        try
        {
            if (await Clipboard.TryGetFilesAsync() is { } items)
            {
                var files = items.OfType<IStorageFile>().Select(f => f.TryGetLocalPath()).OfType<string>()
                    .Where(Services.MediaCatalog.IsImage).ToArray();
                if (files.Length != 0) { await Model.ImportAsync(files); return; }
            }
            using var bitmap = await Clipboard.TryGetBitmapAsync();
            if (bitmap == null) { Model.ReportError("剪贴板里没有可读取的图片。"); return; }
            await Model.ImportPastedImageAsync(bitmap);
        }
        catch (Exception) { Model.ReportError("无法读取剪贴板，请尝试从文件中选择图片。"); }
    }

    private async void BrowseOutput(object? sender, RoutedEventArgs e) => await SelectOutputAsync();

    internal async Task SelectOutputAsync()
    {
        try
        {
            var items = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择保存位置" });
            if (items.FirstOrDefault()?.TryGetLocalPath() is { } path) Model.OutputDirectory = path;
        }
        catch (Exception ex) { Model.ReportError($"无法打开文件夹。{ex.Message}"); }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = Model.CanEdit && Model.CanUseMain && e.DataTransfer.TryGetFiles() is { Length: > 0 }
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!Model.CanEdit || !Model.CanUseMain) return;
        var files = e.DataTransfer.TryGetFiles();
        if (files is { Length: > 0 })
            await Model.HandleFilesAsync(files.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray());
        else Model.ReportError("请拖入本机视频或图片。");
    }

    private void UsePrompt(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string text })
        {
            Model.Prompt = text;
            AssistantInput.Focus();
            AssistantInput.CaretIndex = text.Length;
        }
    }

    private void UseVisualPrompt(object? sender, RoutedEventArgs e)
    {
        UsePrompt(sender, e);
        if (!Model.ShareStoryboard)
            Model.AssistantText = "请先勾选「参考画面」，再生成预览。助手将根据 12 张缩略图估算动作范围。";
    }

    private void ShowOutput(object? sender, RoutedEventArgs e) => OpenDirectory(Model.ResultFolder);
    private void ShowGenerated(object? sender, RoutedEventArgs e) => OpenDirectory(Model.GeneratedDirectory);

    internal void OpenDirectory(string? folder)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                Model.ReportError("输出文件夹已移动或删除。");
                return;
            }
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) { Model.ReportError($"无法打开输出文件夹。{ex.Message}"); }
    }

    private void OnKeyDownWindow(object? sender, KeyEventArgs e)
    {
        if (SaveFailure.IsVisible)
        {
            if (e.Key == Key.Escape) { ContinueEditing(sender, e); e.Handled = true; }
            return;
        }
        if (e.Key == Key.S && e.KeyModifiers is KeyModifiers.Meta or KeyModifiers.Control && Model.CanSaveProgress)
        {
            Model.SaveProgressCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (Model.IsSettingsOpen) Model.CloseSettings();
            else if (Model.IsReviewingArtwork) Model.RejectArtwork();
            else if (Model.IsConfirming) Model.BackToEditor();
            else if (Model.IsBusy) Model.Cancel();
            else if (Model.SequenceDialog) Model.DismissSequence();
            else if (Model.StudioOpen) Model.CloseStudio();
            else if (Model.BatchReview) Model.DeclineBatch();
            else if (Model.HasBatchFocus) Model.CloseBatchFocus();
            else if (Model.BatchOpen) Model.CloseBatch();
            e.Handled = true;
        }
        if (e.Source is TextBox or NumericUpDown || !Model.CanPlay || Model.IsCreateMode) return;
        switch (e.Key)
        {
            case Key.Space: Model.TogglePlay(); e.Handled = true; break;
            case Key.Left: Model.Step("back"); e.Handled = true; break;
            case Key.Right: Model.Step("next"); e.Handled = true; break;
        }
    }
}
