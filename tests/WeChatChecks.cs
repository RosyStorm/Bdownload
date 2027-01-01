using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Bdownload;

internal static class WeChatChecks
{
    private const string ShareId = "MockShare1";
    private const string Share = "https://weixin.qq.com/sph/" + ShareId;
    private const string Feed = "https://channels.weixin.qq.com/finder-preview/api/feed/get_feed_info";
    private const string Resolver = "https://ynvan.com/api/parse?url=";
    private const string Media = "https://finder.video.qq.com/251/20302/stodownload?token=SECRET";

    public static async Task RunAsync(string tools, string output)
    {
        tools = Path.GetFullPath(tools);
        var root = Directory.CreateDirectory(Path.Combine(output, "视频号 " + Guid.NewGuid().ToString("N")[..8])).FullName;
        var sample = await MakeSampleAsync(tools, root);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;

        async Task RejectAsync(string test, Replies replies, bool consent = true)
        {
            using var handler = replies;
            var engine = new DownloadEngine(tools, handler);
            var request = new DownloadRequest(Share, Path.Combine(root, test), 0, false);
            if (consent) request = request with { AllowPublicResolver = true };
            var progress = new Recorder();
            try
            {
                await engine.DownloadAsync(request, progress, token);
                throw new Exception(test + " unexpectedly succeeded");
            }
            catch (InvalidDataException e)
            {
                Check(!e.Message.Contains("SECRET"), test + " exposed a temporary media URL");
            }
            Check(handler.Complete, test + " did not stop at the expected request");
            Check(progress.Saved == null && (!Directory.Exists(request.Folder) ||
                !Directory.EnumerateFiles(request.Folder, "*", SearchOption.AllDirectories).Any()),
                test + " left an invalid or partial file");
        }

        await RejectAsync("default", new Replies(Preview), consent: false);
        await RejectAsync("preview-error", new Replies(() => new(HttpStatusCode.Forbidden)));
        await RejectAsync("preview-images", new Replies(() => FeedInfo(new { picInfo = new[] { new { id = 1 } } })));
        await RejectAsync("preview-redirect", new Replies(Redirect));
        await RejectAsync("resolver-error", new Replies(Preview, () => Parsed(code: 500)));
        await RejectAsync("resolver-redirect", new Replies(Preview, Redirect));
        await RejectAsync("wrong-page", new Replies(Preview, () => Parsed(page: Share + "x")));
        await RejectAsync("wrong-title", new Replies(Preview, () => Parsed(title: "另一个视频")));
        await RejectAsync("wrong-author", new Replies(Preview, () => Parsed(author: "其他作者")));
        await RejectAsync("untrusted-host", new Replies(Preview, () => Parsed(url: Media.Replace("qq.com", "qq.com.example"))));
        await RejectAsync("insecure-url", new Replies(Preview, () => Parsed(url: Media.Replace("https:", "http:"))));
        await RejectAsync("nonstandard-port", new Replies(Preview, () => Parsed(url: Media.Replace("qq.com", "qq.com:8080"))));
        await RejectAsync("media-redirect", new Replies(Preview, () => Parsed(), Redirect));
        await RejectAsync("invalid-media", new Replies(Preview, () => Parsed(), () => Video(new byte[sample.Length])));
        await RejectAsync("header-only", new Replies(Preview, () => Parsed(), () => Video(sample[..32])));

        var direct = new DownloadRequest(Share, Path.Combine(root, "直连"), 0, false);
        using var tencent = new Replies(() => FeedInfo(new { description = "标题", h264VideoInfo = new { videoUrl = Media } }),
            media: () => Video(sample));
        var local = new Recorder();
        await new DownloadEngine(tools, tencent).DownloadAsync(direct, local, token);
        Check(tencent.Complete && local.Saved?.File is { } saved && DownloadEngine.IsOutputFile(direct.Folder, saved),
            "Direct media should work without a public resolver");

        using var preferred = new Replies(() => FeedInfo(new {
            description = "标题", h264VideoInfo = new { videoUrl = Media + "&wm=1", hasWatermark = true },
            h265VideoInfo = new { videoUrl = Media, hasWatermark = false }
        }), media: () => Video(sample));
        var playback = new Recorder();
        await new DownloadEngine(tools, preferred).DownloadAsync(direct with { NoWatermark = true }, playback, token);
        Check(preferred.Complete && playback.Saved?.File is { } secondFile && secondFile != local.Saved!.File &&
            File.Exists(local.Saved.File) && File.Exists(secondFile), "Prefer clean stream and keep previous version");

        var download = new DownloadRequest(Share, Path.Combine(root, "保存"), 0, false, AllowPublicResolver: true);
        var restored = JsonSerializer.Deserialize<DownloadRequest>(JsonSerializer.Serialize(download));
        Check(restored is { AllowPublicResolver: false }, "Resolver consent must not persist across sessions");
        using var server = new Replies(Preview, () => Parsed(), () => Video(sample));
        var downloader = new DownloadEngine(tools, server);
        var first = new Recorder();
        await downloader.DownloadAsync(download, first, token);
        Check(server.Complete && first.Saved is { Percent: 100 } && first.Saved.Title.Contains("标题"), "Missing completed transfer");
        var path = first.Saved!.File!;
        Check(DownloadEngine.IsOutputFile(download.Folder, path), "Unexpected output path");
        var info = await downloader.ProbeAsync(path, token);
        Check(info.HasAudio && info.Duration.TotalSeconds is > 0.9 and < 1.2, "Missing audio or incorrect MP4 duration");

        var bytes = await File.ReadAllBytesAsync(path, token);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-1));
        var written = File.GetLastWriteTimeUtc(path);
        using var retry = new Replies(Preview);
        var second = new Recorder();
        await new DownloadEngine(tools, retry).DownloadAsync(download, second, token);
        Check(retry.Complete && second.Saved?.File == path && Directory.EnumerateFiles(download.Folder, "*.mp4").Single() == path,
            "Duplicate download created a second file");
        Check(written == File.GetLastWriteTimeUtc(path) && bytes.SequenceEqual(await File.ReadAllBytesAsync(path, token)),
            "Duplicate download modified the original");
    }

    private static HttpResponseMessage Preview() => FeedInfo(new { description = "标题" });

    private static HttpResponseMessage FeedInfo(object feedInfo) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new { errCode = 0, data = new {
            feedInfo, authorInfo = new { nickname = "作者" }, errMsg = new { type = 0 }
        } })
    };

    private static HttpResponseMessage Parsed(string url = Media, string page = Share, string title = "标题",
        string author = "作者", int code = 200) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new { code, data = new {
            source = "wechat-channels", author = new { name = author }, title, page_url = page, video_url = url
        } })
    };

    private static HttpResponseMessage Redirect() => new(HttpStatusCode.Found)
    {
        Headers = { Location = new Uri("https://other.example/redirect?token=SECRET") }
    };

    private static HttpResponseMessage Video(byte[] bytes) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(bytes) { Headers = { ContentType = new("video/mp4") } }
    };

    // Every scenario specifies the complete permitted chain. There is no network fallback.
    private sealed class Replies(Func<HttpResponseMessage> preview, Func<HttpResponseMessage>? resolver = null,
        Func<HttpResponseMessage>? media = null) : HttpMessageHandler
    {
        private int count;
        public bool Complete => count == 1 + (resolver == null ? 0 : 1) + (media == null ? 0 : 1);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var url = request.RequestUri!.AbsoluteUri;
            var index = count++;
            var response = index switch
            {
                0 when request.Method == HttpMethod.Post && url == Feed => preview(),
                1 when resolver != null && request.Method == HttpMethod.Get && Uri.UnescapeDataString(url) == Resolver + Share => resolver(),
                _ when index == (resolver == null ? 1 : 2) && media != null && request.Method == HttpMethod.Get && url == Media => media(),
                _ => throw new Exception($"Unexpected request #{index + 1} to {request.RequestUri.Host}")
            };
            if (index == 0)
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(token));
                Check(body.RootElement.GetProperty("shortUri").GetString() == ShareId, "Incorrect preview ID");
            }
            response.RequestMessage = request;
            return response;
        }
    }

    private sealed class Recorder : IProgress<Transfer>
    {
        public Transfer? Saved { get; private set; }
        public void Report(Transfer value)
        {
            Check(!value.ToString().Contains("SECRET"), "Progress exposed a temporary media URL");
            if (value.File != null) Saved = value;
        }
    }

    internal static async Task<byte[]> MakeSampleAsync(string tools, string root)
    {
        var path = Path.Combine(root, "sample.mp4");
        var start = new ProcessStartInfo(DownloadEngine.ToolPath(tools, "ffmpeg"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            ArgumentList = {
                "-nostdin", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=25",
                "-f", "lavfi", "-i", "sine=frequency=440", "-t", "1", "-c:v", "libx264",
                "-preset", "ultrafast", "-c:a", "aac", "-movflags", "+faststart", "-n", path
            }
        };
        using var process = Process.Start(start) ?? throw new IOException("Could not launch FFmpeg");
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Check(process.ExitCode == 0, "FFmpeg could not create the test clip: " + await errors);
        return await File.ReadAllBytesAsync(path);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
