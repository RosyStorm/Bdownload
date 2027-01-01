using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Path = System.IO.Path;

namespace Bdownload;

internal sealed class WatermarkWindow : Window
{
    private const string Guide = "在画面上拖动框选固定水印，选区会应用到整段视频。";
    private const string PreviewGuide = "正在预览处理效果，拖动进度条可检查其他时间点。";
    private static readonly IBrush Blue = Brush.Parse("#1665E5");
    private static readonly IBrush Muted = Brush.Parse("#586C87");
    private static readonly IBrush Stroke = Brush.Parse("#55DBFF");
    private static readonly IBrush Fill = Brush.Parse("#4B0091FF");

    private readonly DownloadEngine _engine;
    private readonly string _source;
    private readonly List<WatermarkRegion> _regions = [];
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _frameJob, _export;
    private Point? _start;
    private bool _preview, _ready;

    private readonly TextBlock _count = new() { Foreground = Brush.Parse("#2257B1"), FontSize = 13 };
    private readonly TextBlock _length = TimeLabel(), _position = TimeLabel();
    private readonly Grid _stage = new() { ClipToBounds = true };
    private readonly TextBlock _instruction = new() { Text = Guide, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly ProgressBar _progress = new() { Height = 5, Foreground = Blue, IsVisible = false, Margin = new Thickness(0, 0, 0, 12) };
    private readonly Button _cancel = ActionButton("关闭");

    internal readonly Button Undo = ActionButton("撤销"), Clear = ActionButton("清空选区"),
        Preview = ActionButton("预览效果"), SaveCopy = ActionButton("导出副本"), OpenResult = ActionButton("打开目录");
    internal readonly Slider Seek = new() { Minimum = 0, Maximum = 1, IsEnabled = false, Margin = new Thickness(14, 0) };
    internal readonly Grid Picture = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    internal readonly Image Frame = new() { Stretch = Stretch.Fill };
    internal readonly Canvas Selection = new()
    {
        Background = Brushes.Transparent, ClipToBounds = true, Cursor = new Cursor(StandardCursorType.Cross)
    };
    internal readonly TextBlock FrameStatus = new()
    {
        Text = "正在读取画面…", Padding = new Thickness(14, 7), Background = Brush.Parse("#D4203049"), Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
    };
    internal readonly TextBlock Hint = new()
    {
        Text = "仅处理有权编辑的视频。选区可能留下模糊痕迹，副本保存在原目录。",
        FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0)
    };
    internal string? ResultPath { get; private set; }

    internal WatermarkWindow(DownloadEngine engine, string source)
    {
        _engine = engine;
        _source = source;
        Title = "本地去水印  ·  Bdownload";
        Width = 890;
        Height = Screens.Primary is { } screen
            ? Math.Clamp(screen.WorkingArea.Height / screen.Scaling - 48, 520, 710) : 710;
        MinWidth = 700;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        RequestedThemeVariant = ThemeVariant.Light;
        Background = Brush.Parse("#F3F6FB");
        Foreground = Brush.Parse("#17263F");
        FontSize = 14;

        var filename = new TextBlock
        {
            Text = Path.GetFileName(source), TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 2, 0, 0)
        };
        ToolTip.SetTip(filename, source);
        var heading = new TextBlock { Text = "框选去水印", FontSize = 21, FontWeight = FontWeight.Bold };
        var badge = new Border
        {
            Child = _count, Background = Brush.Parse("#E1EBFE"), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6), VerticalAlignment = VerticalAlignment.Center
        };
        Preview.Foreground = Blue;
        Preview.Background = Brush.Parse("#E3EDFF");
        SaveCopy.Classes.Add("accent");
        SaveCopy.Background = Blue;
        SaveCopy.Foreground = Brushes.White;
        SaveCopy.FontWeight = FontWeight.SemiBold;
        OpenResult.IsVisible = false;
        ToolTip.SetTip(Undo, "移除最后一个选区  ⌘Z");
        ToolTip.SetTip(SaveCopy, "另存副本  ⌘S");
        AutomationProperties.SetName(Seek, "选择预览时间");
        RenderOptions.SetBitmapInterpolationMode(Frame, BitmapInterpolationMode.HighQuality);
        Picture.Children.Add(Frame);
        Picture.Children.Add(Selection);
        _stage.Children.Add(Picture);
        _stage.Children.Add(FrameStatus);

        var toolbar = Row("*,Auto", Actions(badge, Undo, Clear), Preview);
        toolbar.Margin = new Thickness(0, 12, 0, 10);
        var stage = new Border { Child = _stage, Background = Brush.Parse("#101927"), CornerRadius = new CornerRadius(10), Padding = new Thickness(6) };
        var timeline = Row("Auto,*,Auto", _position, Seek, _length);
        timeline.Margin = new Thickness(0, 8, 0, 10);
        var notes = new StackPanel
        {
            Children = { _instruction, Hint }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0)
        };
        var footer = Row("*,Auto", notes, Actions(OpenResult, _cancel, SaveCopy));
        var layout = new Grid { Margin = new Thickness(24, 19, 24, 20), RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto,Auto") };
        foreach (var child in new Control[] { Row("Auto,*", heading, filename), toolbar, stage, timeline, _progress, footer })
        {
            Grid.SetRow(child, layout.Children.Count);
            layout.Children.Add(child);
        }
        Content = layout;

        _stage.SizeChanged += (_, _) => Fit();
        Selection.PointerPressed += StartRegion;
        Selection.PointerMoved += DragRegion;
        Selection.PointerReleased += FinishRegion;
        Selection.PointerCaptureLost += (_, _) => { _start = null; Redraw(); };
        Seek.ValueChanged += async (_, _) => { if (_ready) await RefreshFrameAsync(debounce: true); };
        Undo.Click += (_, _) => RemoveRegions(all: false);
        Clear.Click += (_, _) => RemoveRegions(all: true);
        Preview.Click += async (_, _) =>
        {
            _preview = !_preview;
            _instruction.Text = _preview ? PreviewGuide : Guide;
            Redraw();
            await RefreshFrameAsync();
        };
        SaveCopy.Click += async (_, _) => await SaveAsync();
        _cancel.Click += (_, _) => CancelOrClose();
        OpenResult.Click += (_, _) => OpenResultFile(reveal: true);
        Opened += async (_, _) => await LoadVideoAsync();
        UpdateButtons();
    }

    private static Button ActionButton(string text) => new()
    {
        Content = text, Padding = new Thickness(14, 8), CornerRadius = new CornerRadius(8),
        Background = Brushes.White, BorderBrush = Brush.Parse("#DFE6F1"), Foreground = Brush.Parse("#344762"),
        VerticalAlignment = VerticalAlignment.Center, FontSize = 13
    };

    private static TextBlock TimeLabel() => new()
    {
        Text = "00:00", Foreground = Muted, FontFamily = new FontFamily("Menlo, Consolas"),
        VerticalAlignment = VerticalAlignment.Center
    };

    private static StackPanel Actions(params Control[] actions)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (var action in actions) panel.Children.Add(action);
        return panel;
    }

    private static Grid Row(string columns, params Control[] controls)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(columns) };
        foreach (var control in controls)
        {
            Grid.SetColumn(control, grid.Children.Count);
            grid.Children.Add(control);
        }
        return grid;
    }

    private static string Clock(double seconds) => TimeSpan.FromSeconds(seconds)
        .ToString(seconds >= 3600 ? @"hh\:mm\:ss" : @"mm\:ss");

    private async Task LoadVideoAsync()
    {
        try
        {
            var duration = await _engine.LocalVideoSecondsAsync(_source, _lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            _length.Text = Clock(duration);
            Seek.Maximum = Math.Max(0, duration - .15);
            Seek.Value = Math.Min(duration * .1, 3);
            _ready = true;
            await RefreshFrameAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception) { FrameStatus.Text = "无法打开视频，请检查本机 MP4 文件和下载组件。"; }
    }

    private async Task RefreshFrameAsync(bool debounce = false)
    {
        _frameJob?.Cancel();
        using var job = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _frameJob = job;
        _position.Text = Clock(Seek.Value);
        FrameStatus.Text = "正在读取画面…";
        FrameStatus.IsVisible = true;
        UpdateButtons();
        try
        {
            if (debounce) await Task.Delay(170, job.Token);
            var bytes = await _engine.PreviewFrameAsync(_source, Seek.Value, _preview ? _regions.ToArray() : [], job.Token);
            job.Token.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(bytes);
            SetFrame(new Bitmap(stream));
            FrameStatus.IsVisible = false;
        }
        // A superseded FFmpeg job may report an I/O error as it is terminated.
        catch (Exception) when (job.IsCancellationRequested) { }
        catch (Exception)
        {
            SetFrame(null);
            FrameStatus.Text = "无法预览这一帧，请拖动进度条换一个时间点。";
        }
        finally
        {
            if (_frameJob == job) { _frameJob = null; UpdateButtons(); }
        }
    }

    private void SetFrame(Bitmap? bitmap)
    {
        var old = Frame.Source as Bitmap;
        Frame.Source = bitmap;
        old?.Dispose();
        if (bitmap != null) Fit();
        else Selection.Children.Clear();
    }

    private void Fit()
    {
        if (Frame.Source is not Bitmap image) return;
        // Stage bounds are logical points. Normalize the overlay against the rendered image, including on Retina.
        var pixels = image.PixelSize;
        var scale = Math.Min(_stage.Bounds.Width / pixels.Width, _stage.Bounds.Height / pixels.Height);
        Picture.Width = Math.Floor(scale * pixels.Width);
        Picture.Height = Math.Floor(scale * pixels.Height);
        Redraw();
    }

    private void Redraw(Rect? pending = null)
    {
        Selection.Children.Clear();
        if (_preview || Frame.Source == null) return;
        foreach (var area in _regions)
            Draw(new Rect(area.X * Picture.Width, area.Y * Picture.Height, area.Width * Picture.Width, area.Height * Picture.Height));
        if (pending is { } rect) Draw(rect);

        void Draw(Rect rect)
        {
            var shape = new Rectangle
            {
                Width = rect.Width, Height = rect.Height, IsHitTestVisible = false,
                Stroke = Stroke, StrokeThickness = 2, Fill = Fill
            };
            Canvas.SetLeft(shape, rect.Left);
            Canvas.SetTop(shape, rect.Top);
            Selection.Children.Add(shape);
        }
    }

    private Point InFrame(Point point) => new(Math.Clamp(point.X, 0, Picture.Width), Math.Clamp(point.Y, 0, Picture.Height));

    private void StartRegion(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(Selection).Properties.IsLeftButtonPressed || !Selection.IsEnabled || _regions.Count >= 16) return;
        e.Pointer.Capture(Selection);
        _start = InFrame(e.GetPosition(Selection));
        e.Handled = true;
    }

    private void DragRegion(object? sender, PointerEventArgs e)
    {
        if (_start is { } p) Redraw(new Rect(p, InFrame(e.GetPosition(Selection))).Normalize());
    }

    private void FinishRegion(object? sender, PointerReleasedEventArgs e)
    {
        if (_start is not { } p) return;
        var end = e.GetPosition(Selection);
        _start = null;
        e.Pointer.Capture(null);
        AddRegion(p, end);
        e.Handled = true;
    }

    internal void AddRegion(Point start, Point end)
    {
        if (!Selection.IsEnabled || _regions.Count >= 16) return;
        var rect = new Rect(InFrame(start), InFrame(end)).Normalize();
        if (rect.Width < 4 || rect.Height < 4) return;
        _regions.Add(new(rect.X / Picture.Width, rect.Y / Picture.Height, rect.Width / Picture.Width, rect.Height / Picture.Height));
        Redraw();
        UpdateButtons();
    }

    private void RemoveRegions(bool all)
    {
        if (!Undo.IsEnabled) return;
        if (all) _regions.Clear();
        else _regions.RemoveAt(_regions.Count - 1);
        Redraw();
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        _count.Text = $"已选 {_regions.Count} / 16";
        bool editable = _ready && _export == null && ResultPath == null;
        bool selected = editable && _regions.Count > 0;
        Seek.IsEnabled = editable;
        Preview.IsEnabled = selected;
        Preview.Content = _preview ? "返回框选" : "预览效果";
        Clear.IsEnabled = Undo.IsEnabled = selected && !_preview;
        bool loaded = Frame.Source != null && _frameJob == null;
        Selection.IsEnabled = editable && !_preview && loaded;
        SaveCopy.IsEnabled = ResultPath != null || (selected && loaded);
    }

    private async Task SaveAsync()
    {
        if (!SaveCopy.IsEnabled) return;
        if (ResultPath != null) { OpenResultFile(reveal: false); return; }
        using var job = new CancellationTokenSource();
        _export = job;
        UpdateButtons();
        _cancel.Content = "取消导出";
        _progress.Value = 0;
        _progress.IsVisible = true;
        _instruction.Text = "正在导出副本…";
        var progress = new Progress<double>(n =>
        {
            if (_export != job) return;
            _progress.Value = n;
            _instruction.Text = $"正在导出副本  ·  {n:0}%";
        });
        try
        {
            ResultPath = await _engine.RemoveWatermarkAsync(_source, _regions, progress, job.Token);
            _instruction.Text = "已另存到原目录";
            Hint.Text = Path.GetFileName(ResultPath);
            ToolTip.SetTip(Hint, ResultPath);
            OpenResult.IsVisible = true;
            SaveCopy.Content = "播放副本";
            ToolTip.SetTip(SaveCopy, null);
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { _instruction.Text = "已取消导出，原文件未改动。"; }
        catch (Exception ex)
        {
            _instruction.Text = ex is InvalidDataException && ex.Message.Length < 90 ? ex.Message :
                "导出失败，请检查目录权限和磁盘空间。原文件已保留。";
        }
        finally
        {
            _export = null;
            _progress.IsVisible = false;
            _cancel.Content = "关闭";
            UpdateButtons();
        }
    }

    private void OpenResultFile(bool reveal)
    {
        if (ResultPath == null) return;
        try
        {
            var start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            if (reveal) start.ArgumentList.Add("-R");
            start.ArgumentList.Add(ResultPath);
            using var process = Process.Start(start);
        }
        catch (Exception) { _instruction.Text = "无法打开文件，请在原目录查看副本。"; }
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        if (e.Key == Key.Escape) { e.Handled = true; CancelOrClose(); return; }
        if (e.KeyModifiers is not (KeyModifiers.Meta or KeyModifiers.Control)) return;
        switch (e.Key)
        {
            case Key.Z: e.Handled = true; RemoveRegions(all: false); break;
            case Key.S when ResultPath == null: e.Handled = true; await SaveAsync(); break;
            case Key.W: e.Handled = true; Close(); break;
        }
    }

    private void CancelOrClose()
    {
        if (_export != null) _export.Cancel();
        else Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_export != null) { _export.Cancel(); e.Cancel = true; }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _ready = false;
        _lifetime.Cancel();
        _lifetime.Dispose();
        SetFrame(null);
        base.OnClosed(e);
    }
}
