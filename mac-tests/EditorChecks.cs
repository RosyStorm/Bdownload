using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace Bdownload;

// Simulate pointer drags against the real editor while leaving the desktop and user files alone.
internal sealed class EditorChecks(string tools, string sample) : Application
{
    internal static int Run(string tools, string root)
    {
        var sample = Directory.EnumerateDirectories(root, "水印 *")
            .Select(d => Path.Combine(d, "测试 & 100%.mp4")).Single(File.Exists);
        return AppBuilder.Configure(() => new EditorChecks(tools, sample)).UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
    }

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await CheckAsync();
                Console.WriteLine("Editor selection, seek, preview and save passed.");
                desktop.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                desktop.Shutdown(1);
            }
        });
        base.OnFrameworkInitializationCompleted();
    }

    private async Task CheckAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        async Task Wait(Func<bool> condition)
        {
            while (!condition()) await Task.Delay(50, timeout.Token);
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var window = new WatermarkWindow(new DownloadEngine(tools), sample);
        window.Show();
        await Wait(() => window.Frame.Source != null && window.Selection.IsEnabled);
        window.UpdateLayout();
        void Select(double x, double y, double width, double height)
        {
            Point At(double left, double top) => window.Selection.TranslatePoint(
                new Point(left * window.Picture.Width, top * window.Picture.Height), window)!.Value;
            var end = At(x + width, y + height);
            window.MouseDown(At(x, y), MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
        }
        Select(.4, .25, .25, .32);
        Select(.125, .2, -.14, -.22);
        Click(window.Undo);
        if (window.Selection.Children.Count != 1) throw new Exception("Could not undo a selection");
        Click(window.Clear);
        if (window.Selection.Children.Count != 0) throw new Exception("Could not clear selections");
        Select(.4, .25, .25, .32);
        Select(.125, .2, -.14, -.22);
        window.Width -= 80;
        window.Seek.Value = .45;
        window.Seek.Value = .05;
        window.Seek.Value = .42;
        await Wait(() => !window.FrameStatus.IsVisible);
        window.UpdateLayout();
        if (window.Selection.Children.Count != 2 || !window.SaveCopy.IsEnabled) throw new Exception("Selection lost");
        var frame = window.Frame.Source;
        Click(window.Preview);
        await Wait(() => window.Frame.Source != frame && window.Frame.Source != null);
        if (window.Selection.Children.Count != 0 || window.Selection.IsEnabled || !window.SaveCopy.IsEnabled)
            throw new Exception("Incorrect preview overlay or save state");
        Click(window.SaveCopy);
        await Wait(() => window.OpenResult.IsVisible);
        if (window.ResultPath == sample || !File.Exists(window.ResultPath) || !File.Exists(sample))
            throw new Exception("Missing editor output or source");
        window.Close();
    }
}
