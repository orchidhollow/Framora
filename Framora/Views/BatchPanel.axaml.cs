using Avalonia.Controls;
using Avalonia.Interactivity;
using Framora.ViewModels;

namespace Framora.Views;

public partial class BatchPanel : UserControl
{
    public BatchPanel() => InitializeComponent();

    private void ViewPreview(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BatchItem { Ready: true } item } && DataContext is MainWindowViewModel vm)
            vm.BatchFocus = item;
    }

    private async void BrowseOutput(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window) await window.SelectOutputAsync();
    }

    private void ShowOutput(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window && DataContext is MainWindowViewModel vm)
            window.OpenDirectory(vm.ResultFolder);
    }
}
