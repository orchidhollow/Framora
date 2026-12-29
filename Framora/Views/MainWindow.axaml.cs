using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Framora.ViewModels;

namespace Framora.Views;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private MainWindowViewModel Model => (MainWindowViewModel)DataContext!;
    private bool _closing;
    public string? StartupPath { get; init; }
    private static readonly FilePickerFileType VideoFiles = new("视频文件")
    {
        Patterns = ["*.mp4", "*.avi", "*.mkv", "*.mov", "*.wmv", "*.flv", "*.webm", "*.m4v", "*.mpg", "*.mpeg"]
    };

    public MainWindow()
    {
        InitializeComponent();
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
        _timer.Start();
        var connect = vm.InitializeAssistantAsync();
        if (StartupPath != null) await vm.OpenAsync(StartupPath);
        else if (File.Exists(MainWindowViewModel.SamplePath)) await vm.OpenAsync(MainWindowViewModel.SamplePath);
        await connect;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SavingSettings: true }) { e.Cancel = true; return; }
        if (DataContext is MainWindowViewModel { IsBusy: true } vm)
        {
            e.Cancel = true;
            if (!_closing)
            {
                _closing = true;
                vm.Cancel();
                vm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(vm.IsBusy) && !vm.IsBusy) Dispatcher.UIThread.Post(Close);
                };
            }
        }
        base.OnClosing(e);
    }

    private async void BrowseInput(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                { Title = "导入视频", AllowMultiple = false, FileTypeFilter = [VideoFiles, FilePickerFileTypes.All] });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) await Model.OpenAsync(path);
        }
        catch (Exception ex) { Model.ReportError($"无法打开视频。{ex.Message}"); }
    }

    private async void BrowseOutput(object? sender, RoutedEventArgs e)
    {
        try
        {
            var items = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择保存位置" });
            if (items.FirstOrDefault()?.TryGetLocalPath() is { } path) Model.OutputDirectory = path;
        }
        catch (Exception ex) { Model.ReportError($"无法打开文件夹。{ex.Message}"); }
    }

    private async void OpenSample(object? sender, RoutedEventArgs e) => await Model.OpenAsync(MainWindowViewModel.SamplePath);

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = Model.CanEdit && e.DataTransfer.TryGetFiles() is { Length: 1 }
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!Model.CanEdit) return;
        var files = e.DataTransfer.TryGetFiles();
        if (files is [IStorageFile file] && file.TryGetLocalPath() is { } path) await Model.OpenAsync(path);
        else Model.ReportError("请拖入一个本地视频文件。");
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

    private void ShowOutput(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (Model.ResultFolder is not { } folder || !Directory.Exists(folder))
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
        if (e.Key == Key.Escape)
        {
            if (Model.IsSettingsOpen) Model.CloseSettings();
            else if (Model.IsConfirming) Model.BackToEditor();
            else if (Model.IsBusy) Model.Cancel();
            e.Handled = true;
        }
        if (e.Source is TextBox or NumericUpDown || !Model.CanPlay) return;
        switch (e.Key)
        {
            case Key.Space: Model.TogglePlay(); e.Handled = true; break;
            case Key.Left: Model.Step("back"); e.Handled = true; break;
            case Key.Right: Model.Step("next"); e.Handled = true; break;
        }
    }
}
