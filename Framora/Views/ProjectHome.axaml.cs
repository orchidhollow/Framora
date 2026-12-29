using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Framora.Services;
using Framora.ViewModels;

namespace Framora.Views;

public partial class ProjectHome : UserControl
{
    public ProjectHome() => InitializeComponent();
    private MainWindowViewModel Model => (MainWindowViewModel)DataContext!;
    private async void ChooseLocation(object? sender, RoutedEventArgs e) => await BrowseAsync(false);
    private async void OpenFolderClick(object? sender, RoutedEventArgs e) => await BrowseAsync(true);
    private async Task BrowseAsync(bool existing)
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is not { } window) return;
            var selected = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                { Title = existing ? "选择含 project.framora 的文件夹" : "选择存放新项目的文件夹" });
            if (selected.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            if (existing) await Model.OpenProjectAsync(path);
            else Model.ProjectParent = path;
        }
        catch (Exception ex) { Model.ReportError($"无法打开文件夹。{ex.Message}"); }
    }

    private async void OpenRecent(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: RecentProject item }) await Model.OpenProjectAsync(item.Folder);
    }

    private void Forget(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: RecentProject item }) Model.ForgetRecent(item);
    }
}
