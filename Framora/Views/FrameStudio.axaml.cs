using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Framora.Models;
using Framora.Services;
using Framora.ViewModels;

namespace Framora.Views;

public partial class FrameStudio : UserControl
{
    private MainWindowViewModel Model => (MainWindowViewModel)DataContext!;
    private MainWindowViewModel? _observed;
    private List<BrushPoint>? _stroke;
    private double _zoom = 1;

    public FrameStudio()
    {
        InitializeComponent();
        Stage.SizeChanged += (_, _) => ResizeStage();
        DataContextChanged += (_, _) => Observe(DataContext as MainWindowViewModel);
        AttachedToVisualTree += (_, _) => Observe(DataContext as MainWindowViewModel);
        DetachedFromVisualTree += (_, _) => Observe(null);
    }

    private void Observe(MainWindowViewModel? vm)
    {
        if (_observed != null) _observed.PropertyChanged -= Changed;
        _observed = vm;
        if (vm != null) vm.PropertyChanged += Changed;
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (_observed is not { StudioOpen: true } vm) return;
        switch (e.PropertyName)
        {
            case nameof(vm.StudioOpen):
                ZoomFit(null, new());
                ToolsScroll.ScrollToHome();
                break;
            case nameof(vm.StudioTab): ToolsScroll.ScrollToHome(); break;
            case nameof(vm.StudioFrame): ResizeStage(); break;
            case nameof(vm.Tool):
                BrushCursor.IsVisible = false;
                ArtSurface.Cursor = vm.IsPicking || vm.IsBrush ? new Cursor(StandardCursorType.Cross) : Cursor.Default;
                break;
            case nameof(vm.CurrentPosition):
                if (!vm.IsPlaying) Dispatcher.UIThread.Post(() =>
                {
                    if (IsEffectivelyVisible) Thumbnails.ContainerFromIndex(vm.CurrentPosition)?.BringIntoView();
                }, DispatcherPriority.Loaded);
                break;
        }
    }

    private void ResizeStage()
    {
        if (_observed is not { StudioOpen: true, StudioFrame: { } image } || Stage.Bounds.Width < 20 || Stage.Bounds.Height < 20)
            return;
        var size = image.PixelSize;
        var scale = Math.Min((Stage.Bounds.Width - 2) / size.Width, (Stage.Bounds.Height - 2) / size.Height) * _zoom;
        ArtSurface.Width = size.Width * scale;
        ArtSurface.Height = size.Height * scale;
        FitButton.Content = _zoom == 1 ? "适应" : $"{_zoom:0.#}×";
    }

    private void ZoomIn(object? sender, RoutedEventArgs e)
    {
        _zoom = Math.Min(8, _zoom * 2);
        ResizeStage();
    }
    private void ZoomOut(object? sender, RoutedEventArgs e)
    {
        _zoom = Math.Max(1, _zoom / 2);
        ResizeStage();
    }
    private void ZoomFit(object? sender, RoutedEventArgs e) { _zoom = 1; ResizeStage(); }

    private BrushPoint? RelativePoint(Point point, bool raw = false)
    {
        var bounds = ArtSurface.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return null;
        var x = point.X / bounds.Width;
        var y = point.Y / bounds.Height;
        if (x is < 0 or > 1 || y is < 0 or > 1) return null;
        return raw ? new(x, y) : Model.MapStroke(x, y);
    }

    private void Press(object? sender, PointerPressedEventArgs e)
    {
        if (!Model.CanPlay || !e.GetCurrentPoint(ArtSurface).Properties.IsLeftButtonPressed) return;
        var point = e.GetPosition(ArtSurface);
        if (Model.IsPicking && RelativePoint(point, true) is { } sample)
        {
            Model.PickColor(sample);
            e.Handled = true;
            return;
        }
        if (!Model.CanUseBrush || RelativePoint(point) is not { } normalized) return;
        Model.Pause();
        _stroke = [normalized];
        Trail.StrokeThickness = Model.BrushPixels(ArtSurface.Bounds.Width, ArtSurface.Bounds.Height);
        Trail.Points = new Points { point };
        e.Pointer.Capture(ArtSurface);
        e.Handled = true;
    }

    private void Drag(object? sender, PointerEventArgs e)
    {
        if (!Model.CanUseBrush) return;
        var point = e.GetPosition(ArtSurface);
        double d = Model.BrushPixels(ArtSurface.Bounds.Width, ArtSurface.Bounds.Height);
        BrushCursor.IsVisible = true;
        BrushCursor.Width = BrushCursor.Height = d;
        Canvas.SetLeft(BrushCursor, point.X - d / 2);
        Canvas.SetTop(BrushCursor, point.Y - d / 2);
        if (_stroke is { Count: < 8192 } && RelativePoint(point) is { } normalized)
        {
            _stroke.Add(normalized);
            Trail.Points.Add(point);
        }
    }

    private void Leave(object? sender, PointerEventArgs e) => BrushCursor.IsVisible = false;
    private void CaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _stroke = null;
        Trail.Points = new Points();
    }

    private async void Release(object? sender, PointerReleasedEventArgs e)
    {
        if (_stroke is not { } stroke) return;
        var point = e.GetPosition(ArtSurface);
        if (RelativePoint(point) is { } last && last != stroke[^1] && stroke.Count < 8192) stroke.Add(last);
        _stroke = null;
        Trail.Points = new Points();
        e.Pointer.Capture(null);
        await Model.StrokeAsync(stroke.ToArray());
    }

    private void RemoveSwatch(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: string color }) Model.RemoveProtected(color);
    }
    private void ChooseFrame(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: FrameCell cell }) Model.InspectFrame(cell);
    }
    private void TryCandidate(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LoopCandidate loop }) Model.TryLoop(loop);
    }
    private void RepairHere(object? sender, RoutedEventArgs e)
    {
        Model.CloseStudio();
        Model.ChooseMode("repair");
    }
}
