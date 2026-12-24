using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace Bdownload;

public partial class WatermarkWindow : Window
{
    private readonly DownloadEngine _engine;
    private readonly string _source;
    private readonly List<WatermarkRegion> _regions = [];
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _frameJob, _export;
    private Point? _start;
    private bool _preview, _ready;
    private string? _result;

    internal WatermarkWindow(DownloadEngine engine, string source)
    {
        _engine = engine;
        _source = source;
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        SourceName.Text = Path.GetFileName(source);
        SourceName.ToolTip = source;
    }

    private static string Clock(double seconds) => TimeSpan.FromSeconds(seconds)
        .ToString(seconds >= 3600 ? @"hh\:mm\:ss" : @"mm\:ss");

    private async void WindowLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var duration = await _engine.LocalVideoSecondsAsync(_source, _lifetime.Token);
            Length.Text = Clock(duration);
            Seek.Maximum = Math.Max(0, duration - .15);
            Seek.Value = Math.Min(duration * .1, 3);
            Seek.IsEnabled = _ready = true;
            await RefreshFrameAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception) { FrameStatus.Text = "无法打开视频，请检查本机 MP4 文件和下载组件。"; }
    }

    private async void SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_ready) await RefreshFrameAsync(debounce: true);
    }

    private async Task RefreshFrameAsync(bool debounce = false)
    {
        _frameJob?.Cancel();
        using var job = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _frameJob = job;
        Position.Text = Clock(Seek.Value);
        SaveCopy.IsEnabled = false;
        FrameStatus.Text = "正在读取画面…";
        FrameStatus.Visibility = Visibility.Visible;
        Selection.IsEnabled = false;
        try
        {
            if (debounce) await Task.Delay(170, job.Token);
            var bytes = await _engine.PreviewFrameAsync(_source, Seek.Value, _preview ? _regions.ToArray() : [], job.Token);
            job.Token.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(bytes);
            var frame = new BitmapImage();
            frame.BeginInit();
            frame.CacheOption = BitmapCacheOption.OnLoad;
            frame.StreamSource = stream;
            frame.EndInit();
            frame.Freeze();
            Frame.Source = frame;
            Fit();
            FrameStatus.Visibility = Visibility.Collapsed;
            Selection.IsEnabled = !_preview && _export == null && _result == null;
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception)
        {
            Frame.Source = null;
            FrameStatus.Text = "无法预览这一帧，请拖动进度条换一个时间点。";
        }
        finally
        {
            if (_frameJob == job) { _frameJob = null; UpdateButtons(); }
        }
    }

    private void ResizeFrame(object sender, SizeChangedEventArgs e) => Fit();

    private void Fit()
    {
        if (Frame.Source is not BitmapSource image) return;
        var scale = Math.Min(StageArea.ActualWidth / image.PixelWidth, StageArea.ActualHeight / image.PixelHeight);
        Picture.Width = Math.Floor(scale * image.PixelWidth);
        Picture.Height = Math.Floor(scale * image.PixelHeight);
        Redraw();
    }

    private void Redraw(Rect? pending = null)
    {
        Selection.Children.Clear();
        if (_preview) return;
        foreach (var area in _regions)
            Draw(new Rect(area.X * Picture.Width, area.Y * Picture.Height,
                area.Width * Picture.Width, area.Height * Picture.Height));
        if (pending is { } rect) Draw(rect);

        void Draw(Rect rect)
        {
            var shape = new Rectangle
            {
                Width = rect.Width, Height = rect.Height, IsHitTestVisible = false,
                Stroke = new SolidColorBrush(Color.FromRgb(85, 219, 255)), StrokeThickness = 2,
                Fill = new SolidColorBrush(Color.FromArgb(75, 0, 145, 255))
            };
            Canvas.SetLeft(shape, rect.Left);
            Canvas.SetTop(shape, rect.Top);
            Selection.Children.Add(shape);
        }
    }

    private Point InFrame(Point point) => new(Math.Clamp(point.X, 0, Picture.Width), Math.Clamp(point.Y, 0, Picture.Height));

    private void StartRegion(object sender, MouseButtonEventArgs e)
    {
        if (_regions.Count >= 16 || Frame.Source == null || _preview) return;
        if (Selection.CaptureMouse()) _start = InFrame(e.GetPosition(Selection));
    }

    private void DragRegion(object sender, MouseEventArgs e)
    {
        if (_start is { } p) Redraw(new Rect(p, InFrame(e.GetPosition(Selection))));
    }

    private void LostSelection(object sender, MouseEventArgs e) { _start = null; Redraw(); }

    private void FinishRegion(object sender, MouseButtonEventArgs e)
    {
        if (_start is not { } p) return;
        var end = e.GetPosition(Selection);
        Selection.ReleaseMouseCapture();
        AddRegion(p, end);
    }

    internal void AddRegion(Point start, Point end)
    {
        if (!Selection.IsEnabled || _preview || Frame.Source == null || _regions.Count >= 16) return;
        var rect = new Rect(InFrame(start), InFrame(end));
        if (rect.Width < 4 || rect.Height < 4) return;
        _regions.Add(new(rect.X / Picture.Width, rect.Y / Picture.Height, rect.Width / Picture.Width, rect.Height / Picture.Height));
        Redraw();
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        RegionCount.Text = $"已选 {_regions.Count} / 16";
        bool selected = _regions.Count > 0;
        Preview.IsEnabled = selected;
        Preview.Content = _preview ? "返回框选" : "预览效果";
        Clear.IsEnabled = Undo.IsEnabled = selected && !_preview;
        SaveCopy.IsEnabled = _result != null || (_export == null && selected && Frame.Source != null && _frameJob == null);
    }

    private void UndoClick(object sender, RoutedEventArgs e)
    {
        if (_regions.Count > 0) _regions.RemoveAt(_regions.Count - 1);
        Redraw();
        UpdateButtons();
    }

    private void ClearClick(object sender, RoutedEventArgs e)
    {
        _regions.Clear();
        Redraw();
        UpdateButtons();
    }

    private async void TogglePreview(object sender, RoutedEventArgs e)
    {
        _preview = !_preview;
        Instruction.Text = _preview ? "正在预览处理效果，拖动进度条可检查其他时间点。" : "在画面上拖动框选固定水印，选区会应用到整段视频。";
        Redraw();
        UpdateButtons();
        await RefreshFrameAsync();
    }

    private async void SaveClick(object sender, RoutedEventArgs e)
    {
        if (_result != null) { Open(_result); return; }
        if (_export != null || _regions.Count == 0 || _frameJob != null) return;
        using var job = new CancellationTokenSource();
        _export = job;
        Toolbar.IsEnabled = Selection.IsEnabled = Seek.IsEnabled = SaveCopy.IsEnabled = false;
        Cancel.Content = "取消导出";
        ExportProgress.Value = 0;
        ExportProgress.Visibility = Visibility.Visible;
        Instruction.Text = "正在导出副本…";
        var progress = new Progress<double>(n =>
        {
            if (_export != job) return;
            ExportProgress.Value = n;
            Instruction.Text = $"正在导出副本  ·  {n:0}%";
        });
        try
        {
            _result = await _engine.RemoveWatermarkAsync(_source, _regions, progress, job.Token);
            Instruction.Text = "已另存到原目录";
            Hint.Text = Path.GetFileName(_result);
            Hint.ToolTip = _result;
            OpenResult.Visibility = Visibility.Visible;
            SaveCopy.Content = "播放副本";
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { Instruction.Text = "已取消导出，原文件未改动。"; }
        catch (Exception ex)
        {
            Instruction.Text = ex is InvalidDataException && ex.Message.Length < 90 ? ex.Message :
                "导出失败，请检查目录权限和磁盘空间。原文件已保留。";
        }
        finally
        {
            _export = null;
            Toolbar.IsEnabled = Seek.IsEnabled = _result == null;
            Selection.IsEnabled = !_preview && _result == null;
            ExportProgress.Visibility = Visibility.Collapsed;
            Cancel.Content = "关闭";
            UpdateButtons();
        }
    }

    private void ShowFolder(object sender, RoutedEventArgs e) => Open(Path.GetDirectoryName(_source)!);
    private void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception) { Instruction.Text = "无法打开文件，请在原目录查看副本。"; }
    }

    private void CancelClick(object sender, RoutedEventArgs e)
    {
        if (_export != null) _export.Cancel();
        else Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_export != null) { _export.Cancel(); e.Cancel = true; return; }
        _lifetime.Cancel();
        base.OnClosing(e);
    }
}
