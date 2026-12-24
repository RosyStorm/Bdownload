using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Bdownload;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        int douyin = Array.IndexOf(args, "--douyin-online");
        bool clean = args.Contains("--douyin-clean");
        if ((clean && douyin < 0) || (douyin >= 0 && (douyin + 1 >= args.Length ||
            args[douyin + 1].StartsWith("--", StringComparison.Ordinal))))
        {
            Console.Error.WriteLine("Usage: --douyin-online <public Douyin share or video link> [--douyin-clean]");
            return 2;
        }
        int wx = Array.IndexOf(args, "--wechat-online");
        if (wx >= 0 && (wx + 1 >= args.Length || !BiliLinks.IsWeChat(args[wx + 1])
            || wx != Array.LastIndexOf(args, "--wechat-online")))
        {
            Console.Error.WriteLine("Usage: --wechat-online https://weixin.qq.com/sph/<ID> [destination]");
            Console.Error.WriteLine("This test allows a third-party resolver to receive the supplied link.");
            return 2;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                var tools = Path.GetFullPath("tools");
                var root = Path.GetFullPath(".check");
                Directory.CreateDirectory(root);
                LinkChecks.Run();
                await EngineChecks.RunAsync(tools, root, args.Contains("--online"));
                await WeChatChecks.RunAsync(tools, root);
                await DouyinChecks.RunAsync(tools, root);
                Console.WriteLine("Link and engine checks passed.");
                await TestWindow(Path.Combine(root, "ui"), tools, args.Contains("--ui-online"));
                if (douyin >= 0)
                    await TestDouyinWindow(root, tools, args[douyin + 1], clean);
                if (wx >= 0)
                {
                    var destination = wx + 2 < args.Length && !args[wx + 2].StartsWith("--", StringComparison.Ordinal)
                        ? Path.GetFullPath(args[wx + 2]) : Path.Combine(root, "wechat-online");
                    await TestWeChatWindow(root, tools, args[wx + 1], destination);
                }
                Console.WriteLine("Window and history checks passed.");
                app.Shutdown(0);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static async Task TestWeChatWindow(string root, string tools, string share, string destination)
    {
        var settings = Path.Combine(root, "wechat-window.json");
        new Preferences(destination, 480, []).Save(settings);
        var window = new MainWindow(settings, tools) {
            ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -30000, Top = -30000
        };
        window.Show();
        Check(window.Resolver.IsChecked == false, "Consent must default to off");
        window.Links.Text = share;
        Check(window.WeChatOptions.IsVisible && !window.BiliOptions.IsVisible, "Hide Bilibili-only options");
        window.Resolver.IsChecked = true;
        await Capture(window, "wechat-share");
        Click(window.StartButton);
        Check(window.Items.Count == 1 && window.Items[0].Request.AllowPublicResolver, "Explicit consent missing");
        using var timer = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        while (window.Items.Any(i => i.IsActive)) await Task.Delay(150, timer.Token);
        var item = window.Items[0];
        Console.WriteLine($"{item.Title} | {item.Detail} | {item.FilePath}");
        await Capture(window, "wechat-result");
        window.Close();
        Check(item.Completed && File.Exists(item.FilePath), "Missing WeChat MP4 from UI");
        var video = await new DownloadEngine(tools).ProbeAsync(item.FilePath!, timer.Token);
        Console.WriteLine(video);
        Check(video.HasAudio && video.Duration.TotalSeconds > 1, "Missing test video audio or duration");
        var restored = Preferences.Read(settings).History.Single();
        Check(restored.Request.Link == share && !restored.Request.AllowPublicResolver,
            "Persist share, never persist permission");
    }

    private static async Task TestDouyinWindow(string root, string tools, string link, bool clean)
    {
        var canonical = BiliLinks.Parse(link).Single();
        Check(BiliLinks.IsDouyin(canonical), "Use a Douyin link");
        var folder = Path.Combine(root, "Douyin");
        var settings = Path.Combine(folder, "window.json");
        new Preferences(folder, 720, []).Save(settings);
        var window = new MainWindow(settings, tools) {
            ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -30000, Top = -30000
        };
        window.Show();
        window.Resolver.IsChecked = true;
        window.Links.Text = link;
        Check(window.DouyinOptions.IsVisible && !window.BiliOptions.IsVisible && !window.ResolverPanel.IsVisible &&
            window.DouyinNoWatermark.IsVisible && window.DouyinNoWatermark.IsChecked == false,
            "Incorrect Douyin controls");
        window.DouyinNoWatermark.IsChecked = clean;
        await Capture(window, "douyin-share");
        Click(window.StartButton);
        var task = window.Items.Single();
        Check(task.Request.DouyinNoWatermark == clean, "Incorrect Douyin download version");
        Check(task.IsDouyin && !task.Request.AllowPublicResolver && !task.Request.AllParts && task.Request.Quality == 0,
            "Do not use Bilibili or WeChat settings for Douyin");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        while (task.IsActive) await Task.Delay(100, timeout.Token);
        Console.WriteLine($"{task.Title} | {task.Detail} | {task.FilePath}");
        await Capture(window, "douyin-result");
        window.Close();
        Check(task.Completed && File.Exists(task.FilePath), "Missing Douyin MP4");
        var video = await new DownloadEngine(tools).ProbeAsync(task.FilePath!, timeout.Token);
        Console.WriteLine(video);
        var restored = Preferences.Read(settings).History.Single().Request;
        Check(restored.Link == canonical && restored.DouyinNoWatermark == clean, "Restore Douyin version and link");
    }

    private static async Task TestWindow(string folder, string tools, bool online)
    {
        const string link = "https://www.bilibili.com/video/BV1gE411a7hi";
        var settings = Path.Combine(folder, "test.json");
        new Preferences(folder, 480, []).Save(settings);
        MainWindow OpenWindow()
        {
            var win = new MainWindow(settings, tools) {
                ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -30000, Top = -30000
            };
            win.Show();
            return win;
        }
        var window = OpenWindow();
        await Capture(window, "empty");
        Check(window.Quality.SelectedIndex == 4 && window.Empty.IsVisible && !window.DouyinNoWatermark.IsVisible,
            "Default form");
        window.Links.Text = "https://v.douyin.com/Mock1/";
        Check(window.DouyinOptions.IsVisible && !window.WeChatOptions.IsVisible && !window.ResolverPanel.IsVisible &&
            window.DouyinNoWatermark.IsVisible && window.DouyinNoWatermark.IsChecked == false,
            "Show only Douyin controls");
        var share = window.RequestFor(window.Links.Text);
        Check(!share.DouyinNoWatermark, "The original share must remain the default");
        window.DouyinNoWatermark.IsChecked = true;
        window.Links.AppendText("\r\nhttps://weixin.qq.com/sph/MockShare1");
        Check(window.DouyinOptions.IsVisible && window.WeChatOptions.IsVisible && window.ResolverPanel.IsVisible &&
            window.DouyinNoWatermark.IsVisible,
            "Show both platforms");
        window.Links.AppendText("\r\n" + link);
        Check(window.BiliOptions.IsVisible && !window.DirectOptions.IsVisible && window.DouyinNoWatermark.IsVisible,
            "Keep Bilibili and Douyin options for mixed queues");
        window.Resolver.IsChecked = true;
        var mixed = BiliLinks.Parse(window.Links.Text).Select(window.RequestFor).ToArray();
        Check(mixed[0] == (share with { DouyinNoWatermark = true }) &&
            mixed[1].AllowPublicResolver && !mixed[1].DouyinNoWatermark &&
            mixed[2] == new DownloadRequest(link, folder, 480, false), "Keep mixed queue settings platform-specific");
        window.Resolver.IsChecked = false;
        window.DouyinNoWatermark.IsChecked = false;
        new Preferences(folder, 480, [new DownloadItem(mixed[0]).Snapshot()]).Save(settings);
        var resumed = new DownloadItem(Preferences.Read(settings).History.Single());
        Check(resumed.CanRetry && resumed.Request == mixed[0] && resumed.Request.DouyinNoWatermark,
            "A resumed Douyin task must retain the version chosen when enqueued");
        window.Links.Text = mixed[1].Link;
        Check(!window.DouyinNoWatermark.IsVisible && window.ResolverPanel.IsVisible, "WeChat-only controls");
        window.Links.Text = "https://www.bilibili.com/";
        Click(window.StartButton);
        Check(window.Notice.IsVisible && window.Items.Count == 0, "Homepage must be rejected");
        window.Links.Text = link;
        Check(!window.Placeholder.IsVisible && !window.Notice.IsVisible && !window.DouyinNoWatermark.IsVisible,
            "Bilibili-only controls");
        var request = new DownloadRequest(link, folder, 480, false);
        var test = new DownloadItem(request);
        window.Items.Add(test);
        test.Start();
        test.Update(new("测试视频 第一集", "852x480  ·  视频  65.0%  /  1.5 MB  ·  1.2 MB/s", 65));
        var failed = new DownloadItem(request);
        failed.Fail("视频或所选格式不可用，请检查链接和分 P 编号。");
        window.Items.Add(failed);
        var done = new DownloadItem(request);
        done.Start();
        done.Update(new("测试视频 第二集", "已保存  ·  852 × 480  ·  1.6 MB", 100, Path.Combine(folder, "test.mp4")));
        done.Finish();
        window.Items.Add(done);
        window.RefreshQueue();
        await Capture(window, "queue");
        var saved = new DownloadItem(test.Snapshot());
        Check(saved.State == Stage.Stopped && saved.CanRetry, "Unfinished jobs must not start automatically");
        window.Items.Clear();
        window.RefreshQueue();
        if (online)
        {
            window.Quality.SelectedIndex = 0;
            window.Links.Text = link + "\r\nBV1X4411u7bH";
            Click(window.StartButton);
            Check(window.Items.Count == 2 && window.Links.Text == "", "Add from UI");
            using var timer = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            while (window.Items.Any(i => i.IsActive)) await Task.Delay(150, timer.Token);
            var item = window.Items[0];
            foreach (var task in window.Items)
            {
                Console.WriteLine($"{task.Title} | {task.Detail} | {task.FilePath}");
                Check(task.Completed && File.Exists(task.FilePath), "Missing MP4 from UI");
            }
            Check(window.Items[1].Detail.Contains("无音轨"), "Silent clip");
            await Capture(window, "completed");
            window.Close();
            window = OpenWindow();
            Check(window.Items.Count == 2 && window.Items[0].FilePath == item.FilePath, "Restore history");
            Click(window.ClearHistory);
            Check(window.Items.Count == 0 && File.Exists(item.FilePath), "Clear history must leave the file intact");
        }
        window.Close();
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task Capture(MainWindow window, string name)
    {
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var content = (Grid)window.Content;
        content.UpdateLayout();
        var bounds = VisualTreeHelper.GetDescendantBounds(content);
        int width = (int)content.ActualWidth + 60, height = (int)content.ActualHeight + 47;
        var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None }, null,
                new Rect(30 + bounds.X, 21 + bounds.Y, bounds.Width, bounds.Height));
        }
        bmp.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var file = File.Create(Path.Combine(".check", name + ".png"));
        encoder.Save(file);
    }
}
