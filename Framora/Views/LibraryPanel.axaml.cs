using Avalonia.Controls;
using Avalonia.Interactivity;
using Framora.ViewModels;

namespace Framora.Views;

public partial class LibraryPanel : UserControl
{
    public LibraryPanel() => InitializeComponent();
    private async void UseAsset(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && sender is Button { DataContext: LibraryItem item })
            await vm.ChooseAssetAsync(item);
    }

    private async void BrowseSequence(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window) await window.BrowseSequenceAsync();
    }

    private void ShowFolder(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window && DataContext is MainWindowViewModel vm)
            window.OpenDirectory(vm.ProjectFolder);
    }

    private void RemoveAsset(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && sender is Button { DataContext: LibraryItem item })
            vm.RemoveAsset(item);
    }
}
