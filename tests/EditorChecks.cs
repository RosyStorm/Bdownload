using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Bdownload;

internal static class EditorChecks
{
    public static async Task RunAsync(string tools, string root)
    {
        var sample = Directory.EnumerateDirectories(root, "水印 *")
            .Select(d => Path.Combine(d, "测试 & 100%.mp4")).Where(File.Exists)
            .MaxBy(File.GetLastWriteTimeUtc) ?? throw new Exception("Missing editor sample");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        async Task Wait(Func<bool> condition)
        {
            while (!condition()) await Task.Delay(50, timeout.Token);
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var win = new WatermarkWindow(new DownloadEngine(tools), sample) {
            ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Top = -30000, Left = -30000
        };
        win.Show();
        await Wait(() => win.Frame.Source != null && win.Selection.IsEnabled);
        void Select(double x, double y, double w, double h) => win.AddRegion(
            new Point(x * win.Picture.Width, y * win.Picture.Height),
            new Point((x + w) * win.Picture.Width, (y + h) * win.Picture.Height));
        Select(.4, .25, .25, .32);
        Select(0, 0, .125, .2);
        Click(win.Undo);
        if (win.Selection.Children.Count != 1) throw new Exception("Could not undo a selection");
        Select(0, 0, .125, .2);
        win.Width -= 80;
        win.Seek.Value = .45;
        await Wait(() => win.FrameStatus.Visibility != Visibility.Visible);
        win.UpdateLayout();
        if (win.Selection.Children.Count != 2 || !win.SaveCopy.IsEnabled) throw new Exception("Selection lost");
        var content = (Grid)win.Content;
        var image = new RenderTargetBitmap((int)content.ActualWidth + 48, (int)content.ActualHeight + 39, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(win.Background, null, new Rect(0, 0, image.PixelWidth, image.PixelHeight));
            dc.DrawRectangle(new VisualBrush(content), null, new Rect(24, 19, content.ActualWidth, content.ActualHeight));
        }
        image.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var file = File.Create(Path.Combine(root, "editor.png"))) encoder.Save(file);
        var frame = win.Frame.Source;
        Click(win.Preview);
        await Wait(() => win.Frame.Source != frame && win.Frame.Source != null);
        if (win.Selection.Children.Count != 0 || win.Selection.IsEnabled || !win.SaveCopy.IsEnabled)
            throw new Exception("Processed preview still has a selection overlay");
        Click(win.SaveCopy);
        await Wait(() => win.OpenResult.Visibility == Visibility.Visible);
        if (!File.Exists(win.Hint.ToolTip?.ToString()) || !File.Exists(sample)) throw new Exception("Missing editor output");
        win.Close();
    }
}
