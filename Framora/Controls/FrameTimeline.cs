using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Framora.ViewModels;

namespace Framora.Controls;

/// <summary>整片缩略图。拖两端调整选区，拖选区内部定位已预览的帧。</summary>
public sealed class FrameTimeline : Control
{
    private const double Padding = 8;
    private static readonly Cursor Hand = new(StandardCursorType.Hand);
    private static readonly Cursor Resize = new(StandardCursorType.SizeWestEast);
    private static readonly IBrush Accent = Brush.Parse("#78E0C0");
    private static readonly IBrush Shade = Brush.Parse("#AB0C1015");
    private static readonly IPen TrimPen = new Pen(Accent, 2.5);
    private static readonly IPen HandlePen = new Pen(Brush.Parse("#123C33"), 2);
    private static readonly IPen PlayPen = new Pen(Brushes.White, 2);
    private static readonly IPen DividerPen = new Pen(Brush.Parse("#990B0F12"), 1);
    private enum Drag { None, In, Out, Scrub }
    private Drag _drag;
    private MainWindowViewModel? _model;

    public FrameTimeline()
    {
        DataContextChanged += (_, _) => BindModel(DataContext as MainWindowViewModel);
        Cursor = Hand;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        BindModel(DataContext as MainWindowViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        BindModel(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void BindModel(MainWindowViewModel? model)
    {
        if (_model != null) _model.PropertyChanged -= Changed;
        _model = model;
        if (model != null) model.PropertyChanged += Changed;
        InvalidateVisual();
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.Storyboard) or nameof(MainWindowViewModel.Source)
            or nameof(MainWindowViewModel.PlayheadMs) or nameof(MainWindowViewModel.StartSeconds)
            or nameof(MainWindowViewModel.EndSeconds) or nameof(MainWindowViewModel.IsFresh))
            InvalidateVisual();
    }

    private double TrackWidth => Math.Max(1, Bounds.Width - 2 * Padding);
    private double X(decimal? value) => Padding + Math.Clamp((double)((value ?? 0) /
        (_model?.DurationSeconds > 0 ? _model.DurationSeconds : 1)), 0, 1) * TrackWidth;

    public override void Render(DrawingContext context)
    {
        var h = Bounds.Height;
        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        var track = new Rect(Padding, 5, TrackWidth, h - 10);
        context.DrawRectangle(Brush.Parse("#262932"), null, track, 5, 5);
        if (_model is not { Source: not null, Storyboard: { } sheet } model) return;
        var left = X(model.StartSeconds);
        var right = Math.Max(left, X(model.EndSeconds));
        using (context.PushClip(new RoundedRect(track, 4)))
        {
            double tileW = sheet.Size.Width / 4, tileH = sheet.Size.Height / 3;
            var cell = TrackWidth / 12;
            double cropW = Math.Min(tileW, tileH * cell / track.Height);
            double cropH = Math.Min(tileH, tileW * track.Height / cell);
            for (int i = 0; i < 12; ++i)
            {
                var source = new Rect(i % 4 * tileW + (tileW - cropW) / 2, i / 4 * tileH + (tileH - cropH) / 2, cropW, cropH);
                var destination = new Rect(Padding + i * cell, 5, cell + .5, h - 10);
                context.DrawImage(sheet, source, destination);
                context.DrawLine(DividerPen, destination.TopLeft, destination.BottomLeft);
            }
            context.DrawRectangle(Shade, null, new Rect(0, 0, left, h));
            context.DrawRectangle(Shade, null, new Rect(right, 0, Bounds.Width - right, h));
        }
        context.DrawRectangle(null, TrimPen, new Rect(left, 5, right - left, h - 10), 4, 4);
        foreach (var x in new[] { left, right })
        {
            context.DrawRectangle(Accent, null, new Rect(x - 6, 3.5, 12, h - 7), 4, 4);
            context.DrawLine(HandlePen, new(x, h / 2 - 7), new(x, h / 2 + 7));
        }
        if (model.IsFresh)
        {
            var x = X(model.PlayheadMs / 1000m);
            context.DrawLine(PlayPen, new(x, 4), new(x, h));
            context.DrawRectangle(Brushes.White, null, new Rect(x - 4, 0, 8, 7), 2, 2);
        }
    }

    private Drag Hit(double x)
    {
        if (_model == null) return Drag.None;
        double left = X(_model.StartSeconds), right = X(_model.EndSeconds);
        if (x > left + 10 && x < right - 10) return Drag.Scrub;
        return Math.Abs(x - left) <= Math.Abs(x - right) ? Drag.In : Drag.Out;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (_model?.CanAdjust != true || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _drag = Hit(e.GetPosition(this).X);
        e.Pointer.Capture(this);
        _model.Pause();
        if (_drag == Drag.Scrub) Move(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var x = e.GetPosition(this).X;
        if (_drag != Drag.None) Move(x);
        else
        {
            Cursor = Hit(x) == Drag.Scrub ? Hand : Resize;
        }
    }

    private void Move(double x)
    {
        if (_model is not { Source: { } source, CanAdjust: true } model) return;
        var time = (long)Math.Round(Math.Clamp((x - Padding) / TrackWidth, 0, 1) * source.DurationMs);
        var minLength = Math.Min(0.04m, model.DurationSeconds);
        switch (_drag)
        {
            case Drag.In:
                model.StartSeconds = Math.Max(0, Math.Min(time / 1000m, (model.EndSeconds ?? model.DurationSeconds) - minLength));
                break;
            case Drag.Out:
                model.EndSeconds = Math.Min(model.DurationSeconds, Math.Max(time / 1000m, (model.StartSeconds ?? 0) + minLength));
                break;
            case Drag.Scrub:
                model.Seek(time);
                break;
        }
    }

    protected override async void OnPointerReleased(PointerReleasedEventArgs e)
    {
        var changed = _drag is Drag.In or Drag.Out;
        _drag = Drag.None;
        e.Pointer.Capture(null);
        if (changed && _model is { IsFresh: false, CanPreview: true } model) await model.PreviewAsync();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _drag = Drag.None;
        base.OnPointerCaptureLost(e);
    }
}
