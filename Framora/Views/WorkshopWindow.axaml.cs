using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Framora.Services;

namespace Framora.Views;

internal sealed record WorkshopChoice(SpriteAction Action, AnimationSheet Sheet, bool Import, string Directory);

public partial class WorkshopWindow : Window
{
    private readonly DispatcherTimer _timer = new();
    private readonly List<Bitmap> _poses = [];
    private List<SpriteAction> _actions = [];
    private string _directory = "";
    private AnimationSheet? _sheet;
    private bool _updating;

    public WorkshopWindow()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => { if (_poses.Count > 0) Display((int)FrameSlider.Value % _poses.Count); };
        FrameSlider.ValueChanged += (_, _) => { if (!_updating) Seek((int)FrameSlider.Value - 1); };
        Search.TextChanged += (_, _) => Filter();
        Skeletons.SelectionChanged += (_, _) => Filter();
        Results.SelectionChanged += (_, _) => Preview();
        Closed += (_, _) => Reset();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    internal void LoadLibrary(string directory, string prompt = "")
    {
        _directory = directory;
        _actions = [];
        try
        {
            _actions = SpriteWorkshop.Load(directory).OrderByDescending(a => a.Relevance(prompt)).ToList();
            Skeletons.ItemsSource = new[] { "全部骨架" }.Concat(_actions.Select(a => a.SkeletonLabel).Distinct()).ToArray();
            Skeletons.SelectedIndex = 0;
            Filter();
        }
        catch (Exception ex)
        {
            Filter();
            Notice.Text = $"无法读取工坊，请重新选择目录。{ex.Message}";
        }
    }

    private async void Browse(object? sender, RoutedEventArgs e)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "选择 sprite-action-studio 根目录" });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } directory) LoadLibrary(directory);
        }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }

    private void Filter()
    {
        var list = _actions.Where(a => (Skeletons.SelectedIndex <= 0 || a.SkeletonLabel == Skeletons.SelectedItem as string) &&
            a.Matches(Search.Text ?? "")).ToList();
        Summary.Text = list.Count == _actions.Count
            ? $"{_actions.Select(a => a.Skeleton).Distinct().Count()} 套骨架  ·  {list.Count} 条动作"
            : $"匹配 {list.Count} 条动作  /  共 {_actions.Count} 条";
        Results.ItemsSource = list;
        if (list.Count > 0) Results.SelectedIndex = 0;
        else
        {
            Reset();
            Notice.Text = _actions.Count == 0
                ? "请选择含 presets 和 resources 的 sprite-action-studio 目录。可将扩展动作库放在它的同级目录。"
                : "没有匹配的动作，请更换关键词或骨架。";
        }
    }

    private void Reset()
    {
        _timer.Stop();
        Toggle.IsEnabled = FrameSlider.IsEnabled = Guide.IsEnabled = Import.IsEnabled = false;
        TitleLabel.Text = Stats.Text = FrameNumber.Text = Notice.Text = "";
        Player.Source = null;
        Thumbnails.Children.Clear();
        foreach (var frame in _poses) frame.Dispose();
        _poses.Clear();
        _sheet = null;
    }

    private void Preview()
    {
        Reset();
        if (Results.SelectedItem is not SpriteAction action) return;
        try
        {
            _sheet = SpriteWorkshop.Read(action);
            TitleLabel.Text = action.Label;
            Stats.Text = action.Detail;
            foreach (var bytes in _sheet.Frames)
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var pose = new Bitmap(stream);
                int index = _poses.Count;
                _poses.Add(pose);
                var button = new Button { Width = 52, Height = 52, Padding = new(0), Content = new Image { Source = pose } };
                button.Click += (_, _) => Seek(index);
                Thumbnails.Children.Add(button);
            }
            _updating = true;
            FrameSlider.Maximum = Math.Max(2, _poses.Count);
            Display(0);
            Toggle.IsEnabled = FrameSlider.IsEnabled = _poses.Count > 1;
            Guide.IsEnabled = Import.IsEnabled = true;
            _timer.Interval = TimeSpan.FromSeconds(1d / action.Rate);
            Play(_poses.Count > 1);
        }
        catch (Exception ex) { Reset(); Notice.Text = ex.Message; }
    }

    private void Display(int index)
    {
        _updating = true;
        FrameSlider.Value = index + 1;
        _updating = false;
        Player.Source = _poses[index];
        FrameNumber.Text = $"{index + 1:00} / {_poses.Count:00}";
        for (int i = 0; i < _poses.Count; ++i)
            Thumbnails.Children[i].Opacity = i == index ? 1 : .58;
    }

    private void Seek(int index)
    {
        if (index < 0 || index >= _poses.Count) return;
        Play(false);
        Display(index);
    }

    private void Play(bool enabled)
    {
        _timer.IsEnabled = enabled;
        Toggle.Content = enabled ? "暂停" : "播放";
    }

    private void TogglePlay(object? sender, RoutedEventArgs e) => Play(!_timer.IsEnabled);
    private void Dismiss(object? sender, RoutedEventArgs e) => Close();
    private void Choose(object? sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is SpriteAction action && _sheet != null)
            Close(new WorkshopChoice(action, _sheet, sender == Import, _directory));
    }
}
