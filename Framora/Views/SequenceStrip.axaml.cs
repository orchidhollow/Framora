using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Framora.ViewModels;

namespace Framora.Views;

public partial class SequenceStrip : UserControl
{
    private MainWindowViewModel? _model;
    private bool _queued;

    public SequenceStrip()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Observe(DataContext as MainWindowViewModel);
        AttachedToVisualTree += (_, _) => Observe(DataContext as MainWindowViewModel);
        DetachedFromVisualTree += (_, _) => Observe(null);
        SizeChanged += (_, _) => RevealCurrent();
    }

    private void Observe(MainWindowViewModel? model)
    {
        if (_model != null) _model.PropertyChanged -= Changed;
        _model = model;
        if (_model != null) _model.PropertyChanged += Changed;
    }

    private void Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainWindowViewModel.CurrentPosition) or nameof(MainWindowViewModel.FramesPanel)
            or nameof(MainWindowViewModel.IsPlaying) or nameof(MainWindowViewModel.Cells)) RevealCurrent();
    }

    // 仅在暂停定位时跟随当前帧，播放过程允许用户自由滚动挑帧。
    private void RevealCurrent()
    {
        if (_queued || _model is not { FramesPanel: true, IsPlaying: false }) return;
        _queued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _queued = false;
            if (_model is { FramesPanel: true, IsPlaying: false } model && IsEffectivelyVisible)
                FrameItems.ContainerFromIndex(model.CurrentPosition)?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void SeekFrame(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: FrameCell cell } && DataContext is MainWindowViewModel model)
            model.InspectFrame(cell);
    }
}
