using System.IO;
using System.Text.Json;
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
        int xhs = Array.IndexOf(args, "--xhs-online");
        bool InvalidShareOption(int index, string cleanFlag) => index < 0 ? args.Contains(cleanFlag) :
            index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal);
        if (InvalidShareOption(douyin, "--douyin-clean") || InvalidShareOption(xhs, "--xhs-clean") ||
            (args.Contains("--ui-clean") && !args.Contains("--ui-online")))
        {
            Console.Error.WriteLine("Usage: --douyin-online <public Douyin share or video link> [--douyin-clean]");
            Console.Error.WriteLine("       --xhs-online <public Xiaohongshu share or note link> [--xhs-clean]");
            Console.Error.WriteLine("       --ui-online [--ui-clean]");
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
                BiliPageChecks.Run();
                await UpdateChecks.RunAsync();
                await EngineChecks.RunAsync(tools, root, args.Contains("--online"));
                await DanmakuChecks.RunAsync(root);
                await MediaChecks.RunAsync(tools, root, args.Contains("--online"));
                await WeChatChecks.RunAsync(tools, root);
                await DouyinChecks.RunAsync(tools, root);
                await XiaohongshuChecks.RunAsync(tools, root);
                await WatermarkChecks.RunAsync(tools, root);
                await EditorChecks.RunAsync(tools, root);
                Console.WriteLine("Link and engine checks passed.");
                await TestWindow(Path.Combine(root, "ui"), tools, args.Contains("--ui-online"), args.Contains("--ui-clean"));
                if (douyin >= 0)
                    await TestShareWindow(root, tools, args[douyin + 1], args.Contains("--douyin-clean"), xhs: false);
                if (xhs >= 0)
                    await TestShareWindow(root, tools, args[xhs + 1], args.Contains("--xhs-clean"), xhs: true);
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

    private static async Task TestShareWindow(string root, string tools, string link, bool clean, bool xhs)
    {
        string platform = xhs ? "Xiaohongshu" : "Douyin";
        string screenshot = xhs ? "xhs" : "douyin";
        var canonical = BiliLinks.Parse(link).Single();
        Check(xhs ? BiliLinks.IsXiaohongshu(canonical) : BiliLinks.IsDouyin(canonical), $"Use a {platform} link");
        var folder = Path.Combine(root, platform);
        var settings = Path.Combine(folder, "window.json");
        new Preferences(folder, 720, []).Save(settings);
        var window = new MainWindow(settings, tools) {
            ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -30000, Top = -30000
        };
        window.Show();
        window.Resolver.IsChecked = true;
        window.Links.Text = link;
        Check(window.XiaohongshuOptions.IsVisible == xhs && window.DouyinOptions.IsVisible != xhs &&
            !window.WeChatOptions.IsVisible && !window.BiliOptions.IsVisible && !window.ResolverPanel.IsVisible &&
            window.NoWatermark.IsVisible && window.NoWatermark.IsChecked == false, $"Incorrect {platform} controls");
        window.NoWatermark.IsChecked = clean;
        // Keep public access parameters out of diagnostic screenshots.
        if (xhs && link.Contains('?')) window.Links.Text = canonical.Split('?')[0];
        await Capture(window, screenshot + "-share");
        window.Links.Text = link;
        Click(window.StartButton);
        var task = window.Items.Single();
        Check(task.Request.NoWatermark == clean && task.Request.Link == canonical, $"Incorrect {platform} request");
        Check(task.IsXiaohongshu == xhs && task.IsDouyin != xhs && !task.Request.AllowPublicResolver &&
            !task.Request.AllParts && task.Request.Quality == 0, $"Do not use Bilibili or WeChat settings for {platform}");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        while (task.IsActive) await Task.Delay(100, timeout.Token);
        Console.WriteLine($"{task.Title} | {task.Detail} | {task.FilePath}");
        await Capture(window, screenshot + "-result");
        window.Close();
        Check(task.Completed && File.Exists(task.FilePath), $"Missing {platform} MP4");
        var video = await new DownloadEngine(tools).ProbeAsync(task.FilePath!, timeout.Token);
        Console.WriteLine(video);
        var restored = Preferences.Read(settings).History.Single().Request;
        Check(restored.Link == canonical && restored.NoWatermark == clean, $"Restore {platform} version and link");
    }

    private static async Task TestWindow(string folder, string tools, bool online, bool clean)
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
        Check(window.Quality.SelectedIndex == 4 && window.Empty.IsVisible && window.ResolverPanel.IsVisible &&
            window.NoWatermark.IsVisible && window.NoWatermark.IsChecked == false &&
            window.Output.SelectedIndex == (int)OutputMode.Merged && window.KeepDanmaku.IsVisible &&
            window.KeepDanmaku.IsChecked == false, "Default form");
        const string note = "https://www.xiaohongshu.com/explore/0123456789abcdef01234567?xsec_token=MockAccess";
        window.Links.Text = note;
        Check(window.XiaohongshuOptions.IsVisible && !window.DouyinOptions.IsVisible && !window.BiliOptions.IsVisible &&
            !window.WeChatOptions.IsVisible && !window.ResolverPanel.IsVisible && window.NoWatermark.IsVisible,
            "Show only Xiaohongshu controls");
        var red = new DownloadItem(window.RequestFor(note));
        Check(red.IsXiaohongshu && !red.Title.Contains("MockAccess") && !red.Tooltip.Contains("MockAccess"),
            "Keep Xiaohongshu access parameters out of the queue");
        window.Links.Text = "https://v.douyin.com/Mock1/";
        Check(window.DouyinOptions.IsVisible && !window.WeChatOptions.IsVisible && !window.ResolverPanel.IsVisible &&
            !window.XiaohongshuOptions.IsVisible && window.NoWatermark.IsVisible, "Show only Douyin controls");
        window.Links.AppendText("\r\n" + note);
        Check(window.DouyinOptions.IsVisible && window.XiaohongshuOptions.IsVisible && !window.ResolverPanel.IsVisible,
            "No resolver for Douyin and Xiaohongshu");
        window.Links.AppendText("\r\nhttps://weixin.qq.com/sph/MockShare1");
        Check(window.DouyinOptions.IsVisible && window.XiaohongshuOptions.IsVisible && window.WeChatOptions.IsVisible &&
            window.ResolverPanel.IsVisible && window.NoWatermark.IsVisible && !window.KeepDanmaku.IsVisible,
            "Show all direct platforms without Bilibili options");
        window.Links.AppendText("\r\n" + link);
        Check(window.BiliOptions.IsVisible && !window.DirectOptions.IsVisible && window.NoWatermark.IsVisible &&
            window.ResolverPanel.IsVisible, "Keep Bilibili and WeChat options for mixed queues");
        var links = BiliLinks.Parse(window.Links.Text);
        var originals = links.Select(window.RequestFor).ToArray();
        Check(originals.Length == 4 && originals.All(r => !r.NoWatermark && !r.AllowPublicResolver &&
            r.Mode == OutputMode.Merged && !r.KeepDanmaku),
            "Original videos without third-party resolution must remain the default on all platforms");
        TestOutputChoices(window, originals, settings);
        window.NoWatermark.IsChecked = true;
        window.Resolver.IsChecked = true;
        var mixed = links.Select(window.RequestFor).ToArray();
        Check(mixed.All(r => r.NoWatermark && r.AllowPublicResolver == BiliLinks.IsWeChat(r.Link)) &&
            mixed.Take(3).All(r => !r.AllParts && r.Quality == 0) &&
            mixed[3] == new DownloadRequest(link, folder, 480, false, NoWatermark: true),
            "Apply the watermark option to all platforms and resolver consent only to WeChat");
        window.Resolver.IsChecked = false;
        window.NoWatermark.IsChecked = false;
        new Preferences(folder, 480, mixed.Select(r => new DownloadItem(r).Snapshot()).ToList()).Save(settings);
        using (var json = JsonDocument.Parse(File.ReadAllText(settings)))
            Check(json.RootElement.GetProperty("History")[0].GetProperty("Request").GetProperty("DouyinNoWatermark").GetBoolean(),
                "Keep the v1.3 watermark setting in saved history");
        var resumed = Preferences.Read(settings).History.Select(entry => new DownloadItem(entry)).ToArray();
        Check(resumed.Length == 4 && resumed.All(item => item.CanRetry && item.Request.NoWatermark &&
            !item.Request.AllowPublicResolver) && resumed[0].IsDouyin && resumed[1].IsXiaohongshu &&
            resumed[1].Request.Link == note && resumed[2].IsWeChat && resumed[3].Request.Quality == 480,
            "Retain queued version and platform on resume without persisting resolver consent");
        window.Links.Text = mixed[2].Link;
        Check(window.NoWatermark.IsVisible && window.ResolverPanel.IsVisible && window.WeChatOptions.IsVisible &&
            !window.XiaohongshuOptions.IsVisible, "WeChat-only controls");
        window.Links.Text = "https://www.bilibili.com/";
        Click(window.StartButton);
        Check(window.Notice.IsVisible && window.Items.Count == 0, "Homepage must be rejected");
        window.Links.Text = link;
        Check(!window.Placeholder.IsVisible && !window.Notice.IsVisible && window.NoWatermark.IsVisible &&
            !window.ResolverPanel.IsVisible, "Bilibili-only controls");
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
            window.NoWatermark.IsChecked = clean;
            window.Links.Text = link + "\r\nBV1X4411u7bH";
            Click(window.StartButton);
            Check(window.Items.Count == 2 && window.Links.Text == "", "Add from UI");
            Check(window.Items.All(i => i.Request.NoWatermark == clean), "Apply the selected Bilibili version");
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
            Check(window.Items.Count == 2 && window.Items[0].FilePath == item.FilePath &&
                window.Items.All(i => i.Request.NoWatermark == clean), "Restore history");
            Click(window.ClearHistory);
            Check(window.Items.Count == 0 && File.Exists(item.FilePath), "Clear history must leave the file intact");
        }
        window.Close();
    }

    private static void TestOutputChoices(MainWindow window, DownloadRequest[] originals, string settings)
    {
        Check(window.KeepDanmaku.IsVisible && window.Output.Items.Count == 4, "Mixed queue output options");
        window.KeepDanmaku.IsChecked = true;
        window.NoWatermark.IsChecked = true;
        window.Parts.SelectedIndex = 1;
        var folder = originals[^1].Folder;
        var history = new List<HistoryItem>();
        foreach (var mode in Enum.GetValues<OutputMode>())
        {
            window.Output.SelectedIndex = (int)mode;
            var video = mode != OutputMode.AudioOnly;
            Check(window.KeepDanmaku.IsEnabled == video && window.NoWatermark.IsEnabled == video &&
                window.Quality.IsEnabled == video && window.Parts.IsEnabled, "Video-only controls in audio mode");
            var requests = originals.Select(r => window.RequestFor(r.Link)).ToArray();
            Check(requests.All(r => r.Mode == mode && r.NoWatermark == video) &&
                requests.Take(3).All(r => !r.KeepDanmaku && !r.AllParts) && requests[^1].AllParts &&
                requests[^1].KeepDanmaku == video, "Only Bilibili video tasks should request comments");
            var item = new DownloadItem(requests[^1]);
            history.Add(item.Snapshot());
            item.Start();
            string filename = Path.Combine(folder, video ? "test.mp4" : "test.m4a");
            item.Update(new("测试", "已保存", 100, filename, DanmakuSaved: video));
            item.Finish();
            Check(item.Completed && item.CanEdit == video && item.IsAudioOnly == !video &&
                item.SingleFile == (mode != OutputMode.Separate) &&
                item.OpenLabel == (mode == OutputMode.Separate ? "打开目录" : video ? "播放" : "播放音频"),
                "Play and edit controls must match the output");
            item.Reset();
            item.Start();
            item.Update(new("P1", "已保存", 100, filename, DanmakuSaved: video));
            item.Update(new("P2", "已保存", 100, filename, DanmakuSaved: false));
            item.Finish();
            Check(!item.SingleFile && item.OpenLabel == "打开目录" && item.Detail.Contains("弹幕 1/2") == video &&
                item.Detail.Contains("M4A") == (mode is OutputMode.Separate or OutputMode.AudioOnly),
                "Multi-part summary and comments saved count");
        }
        new Preferences(folder, 480, history).Save(settings);
        var restored = Preferences.Read(settings).History.Select(h => new DownloadItem(h)).ToArray();
        Check(restored.Length == history.Count && restored.All(i => i.CanRetry), "Interrupted output history");
        foreach (var item in restored) item.Reset();
        Check(restored.Select(i => i.Request).SequenceEqual(history.Select(h => h.Request)),
            "Retry must preserve the exact mode and comments choice");
        var legacy = new { Link = originals[^1].Link, Folder = folder, Quality = 480, AllParts = false, DouyinNoWatermark = true };
        File.WriteAllText(settings, JsonSerializer.Serialize(new { Folder = folder, Quality = 480,
            History = new[] { new { Request = legacy, Stage = Stage.Stopped, Title = "旧版记录", Detail = "已停止" } } }));
        Check(Preferences.Read(settings).History.Single().Request == (originals[^1] with { NoWatermark = true }),
            "Old settings should restore a merged MP4 with no comments");
        window.Output.SelectedIndex = (int)OutputMode.Merged;
        window.Parts.SelectedIndex = 0;
        window.KeepDanmaku.IsChecked = false;
        window.NoWatermark.IsChecked = false;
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
