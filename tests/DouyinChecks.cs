using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Bdownload;

internal static class DouyinChecks
{
    private const string Id = "1234567890123456789";
    private const string Short = "https://v.douyin.com/MockShort/";
    private const string Full = "https://www.douyin.com/video/" + Id;
    private const string Share = "https://www.iesdouyin.com/share/video/" + Id + "/";
    private const string Play = "https://aweme.snssdk.com/aweme/v1/playwm/?video_id=mock&token=SECRET";
    private const string SharePlay = "https://aweme.snssdk.com/aweme/v1/playwm/?line=0&logo_name=mock&ratio=720p&video_id=mock";
    private const string CleanPlay = "https://aweme.snssdk.com/aweme/v1/play/?line=0&ratio=720p&video_id=mock";
    private const string Media = "https://v1.douyinvod.com/foo.mp4";
    private const string Node = "https://mock-route.bdcgslb.com/foo.mp4?token=SECRET";
    private const string Overseas = "https://v5-dy-ov-experiment.zjcdn.com/mock.mp4?token=SECRET";

    public static async Task RunAsync(string tools, string output)
    {
        tools = Path.GetFullPath(tools);
        var root = Directory.CreateDirectory(Path.Combine(output, "抖音 " + Guid.NewGuid().ToString("N")[..8])).FullName;
        var sample = await WeChatChecks.MakeSampleAsync(tools, root);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;

        Task<string> RejectAsync(string test, params (string Url, HttpResponseMessage Reply)[] steps) =>
            RejectRequestAsync(test, false, steps);

        async Task<string> RejectRequestAsync(string test, bool clean, params (string Url, HttpResponseMessage Reply)[] steps)
        {
            using var mock = new Script(steps);
            var request = new DownloadRequest(steps[0].Url == Short ? Short : Full, Path.Combine(root, test), 0, false,
                NoWatermark: clean);
            string reason;
            try
            {
                await new DownloadEngine(tools, mock).DownloadAsync(request, mock, token);
                throw new Exception(test + " unexpectedly succeeded");
            }
            catch (InvalidDataException e)
            {
                reason = e.Message;
                Check(!reason.Contains("SECRET") && !reason.Contains("://"), test + " leaked a media URL");
            }
            Check(mock.Complete && mock.Saved == null && Empty(request.Folder), test + " failed at the wrong step or left a file");
            return reason;
        }

        await RejectAsync("short-redirect", (Short, Redirect(Share.Replace("douyin.com", "douyin.com.example"))));
        await RejectAsync("not-a-video", (Share, Html("<html>Unavailable</html>")));
        await RejectAsync("wrong-id", (Share, Page(id: "1234567890123456788")));
        await RejectAsync("download-disabled", (Share, Page(disabled: true)));
        await RejectRequestAsync("logo-redirect", true, (Share, Page(url: SharePlay)),
            (CleanPlay, Redirect(Media + "?logo_name=share")));
        await RejectAsync("untrusted-player", (Share, Page(url: Play.Replace("snssdk.com", "snssdk.com.example"))));
        await RejectAsync("untrusted-cdn", (Share, Page()), (Play, Redirect(Media.Replace("douyinvod.com", "douyinvod.com.example"))));
        await RejectAsync("direct-node", (Share, Page(url: Node)));
        await RejectAsync("direct-overseas", (Share, Page(url: Overseas)));
        await RejectAsync("different-overseas-host", (Share, Page()), (Play, Redirect(Overseas.Replace("v5-dy-ov-experiment", "other"))));
        await RejectAsync("fake-overseas", (Share, Page()), (Play, Redirect(Overseas.Replace(".com/", ".com.example/"))));
        await RejectAsync("overseas-downgrade", (Share, Page()), (Play, Redirect(Overseas.Replace("https:", "http:"))));
        await RejectAsync("overseas-redirect", (Share, Page()), (Play, Redirect(Overseas)), (Overseas, Redirect("https://example.com/")));
        await RejectAsync("fake-node", (Share, Page()), (Play, Redirect(Node.Replace(".com/", ".com.example/"))));
        await RejectAsync("wrong-node-port", (Share, Page()), (Play, Redirect(Node.Replace(".com/", ".com:8080/"))));
        await RejectAsync("node-downgrade", (Share, Page()), (Play, Redirect(Node.Replace("https:", "http:"))));
        await RejectAsync("node-redirect", (Share, Page()), (Play, Redirect(Node)), (Node, Redirect("https://example.com/")));
        await RejectAsync("downgrade", (Share, Page()), (Play, Redirect(Media.Replace("https:", "http:"))));
        await RejectAsync("html-media", (Share, Page()), (Play, Redirect(Media)), (Media, Html("<html>Unavailable</html>")));
        await RejectAsync("bad-video", (Share, Page()), (Play, Redirect(Media)), (Media, Video(sample[..32])));
        await RejectAsync("too-short", (Share, Page(duration: 30000)), (Play, Redirect(Media)), (Media, Video(sample)));

        // Never guess a playback URL from signed or ambiguous parameters, or silently fall back.
        await RejectRequestAsync("clean-disabled", true, (Share, Page(url: SharePlay, disabled: true)));
        await RejectRequestAsync("clean-token", true, (Share, Page(url: SharePlay + "&token=SECRET")));
        await RejectRequestAsync("clean-duplicate", true, (Share, Page(url: SharePlay + "&video_id=other")));
        await RejectRequestAsync("clean-bad-id", true, (Share, Page(url: SharePlay.Replace("video_id=mock", "video_id=a%26b"))));
        await RejectRequestAsync("clean-fallback", true, (Share, Page(url: SharePlay)), (CleanPlay, Redirect(SharePlay)));
        await RejectRequestAsync("clean-cdn", true, (Share, Page(url: SharePlay)), (CleanPlay, Redirect("https://example.com/")));
        await RejectRequestAsync("clean-unavailable", true, (Share, Page(url: SharePlay)), (CleanPlay, new(HttpStatusCode.NotFound)));

        // A certificate failure and Retry-After must not provoke another GET.
        var cert = await RejectAsync("certificate", (Short, Fault(HttpRequestError.SecureConnectionError,
            new AuthenticationException("SECRET"))));
        Check(cert.Contains("短链"), "Certificate failure omitted the short-link stage");
        var limited = await RejectAsync("retry-after", (Share, new(HttpStatusCode.ServiceUnavailable)
            { Headers = { RetryAfter = new(TimeSpan.FromSeconds(10)) } }));
        Check(limited.Contains("分享页"), "HTTP failure omitted the share-page stage");
        var exhausted = await RejectAsync("bounded", (Share, Page()), (Play, Redirect(Node)),
            (Node, Fault(HttpRequestError.ResponseEnded)), (Node, Fault(HttpRequestError.ResponseEnded)),
            (Node, Fault(HttpRequestError.ResponseEnded)));
        Check(exhausted.Contains("视频服务器"), "CDN failure omitted the server stage");
        await RejectAsync("refresh-rate-limit", (Share, Page(url: SharePlay)), (SharePlay, Redirect(Node)),
            (Node, new(HttpStatusCode.TooManyRequests)));
        await RejectAsync("refresh-certificate", (Share, Page(url: SharePlay)), (SharePlay, Redirect(Node)),
            (Node, Fault(HttpRequestError.SecureConnectionError, new AuthenticationException("SECRET"))));
        await RejectAsync("refresh-bounded", (Share, Page(url: SharePlay)), (SharePlay, Redirect(Node)),
            (Node, Fault(HttpRequestError.ResponseEnded)), (Node, Fault(HttpRequestError.ConnectionError)),
            (SharePlay, Redirect(Media)), (Media, Fault(HttpRequestError.ResponseEnded)),
            (Media, Fault(HttpRequestError.ResponseEnded)), (Media, Fault(HttpRequestError.ResponseEnded)));

        foreach (var status in new[] { HttpStatusCode.RequestTimeout, HttpStatusCode.BadGateway, HttpStatusCode.GatewayTimeout })
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var waiting = new Script((Share, new(status))) { StopOnRetry = cancel };
            var canceled = new DownloadRequest(Full, Path.Combine(root, "取消重试"), 0, false);
            try
            {
                await new DownloadEngine(tools, waiting).DownloadAsync(canceled, waiting, cancel.Token);
                throw new Exception("Cancellation during backoff did not stop the retry");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested && !token.IsCancellationRequested) { }
            Check(waiting.Complete && waiting.Retries == 1 && Empty(canceled.Folder), "Unexpected work after cancellation");
        }

        // Cancel after data reaches the temporary file, before the final chunk.
        var partial = new byte[512 * 1024];
        sample.CopyTo(partial, 0);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var interrupted = new Script((Share, Page()), (Play, Redirect(Media)), (Media, Video(partial))) { Stop = stop };
        var request = new DownloadRequest(Full, Path.Combine(root, "保存"), 0, false);
        try
        {
            await new DownloadEngine(tools, interrupted).DownloadAsync(request, interrupted, stop.Token);
            throw new Exception("Douyin cancellation did not stop the transfer");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !token.IsCancellationRequested) { }
        Check(interrupted.Complete && interrupted.Saved == null && Empty(request.Folder), "Cancellation left a partial file");

        // The very same share must keep the original URL unless the option is checked.
        using var routed = new Script((Share, Page(url: SharePlay)), (SharePlay, Redirect(Node)), (Node, Video(sample)));
        await new DownloadEngine(tools, routed).DownloadAsync(request with { Folder = Path.Combine(root, "分发节点") }, routed, token);
        Check(routed.Complete && routed.Saved?.File is { } routedFile &&
            sample.SequenceEqual(await File.ReadAllBytesAsync(routedFile, token)), "Missing MP4 from the redirected node");

        using var overseas = new Script((Share, Page()), (Play, Redirect(Overseas)), (Overseas, Video(sample)));
        await new DownloadEngine(tools, overseas).DownloadAsync(request with { Folder = Path.Combine(root, "海外分发") }, overseas, token);
        Check(overseas.Complete && overseas.Saved?.File is { } remoteFile &&
            sample.SequenceEqual(await File.ReadAllBytesAsync(remoteFile, token)), "Overseas CDN did not return the expected file");

        // Simulate a dead redirected CDN. Replay only the original public player,
        // preserving the selected version and rechecking every new redirect.
        foreach (bool clean in new[] { false, true })
        {
            var player = clean ? CleanPlay : SharePlay;
            using var stale = new Script((Share, Page(url: SharePlay)), (player, Redirect(Media)), (Media, Redirect(Node)),
                (Node, new Failure(new TaskCanceledException("SECRET"))), (Node, new Failure(new TaskCanceledException("SECRET"))),
                (player, Redirect(Media)), (Media, Video(sample)));
            var refreshed = request with { Folder = Path.Combine(root, "重新获取" + clean), NoWatermark = clean };
            await new DownloadEngine(tools, stale).DownloadAsync(refreshed, stale, token);
            Check(stale.Complete && stale.Saved?.File is { } filePath && sample.SequenceEqual(await File.ReadAllBytesAsync(filePath, token)),
                "Refreshing a dead Douyin route did not recover the expected stream");
        }
        await RejectRequestAsync("refresh-clean-redirect", true, (Share, Page(url: SharePlay)), (CleanPlay, Redirect(Node)),
            (Node, Fault(HttpRequestError.ConnectionError)), (Node, Fault(HttpRequestError.ConnectionError)), (CleanPlay, Redirect(SharePlay)));

        // A transient error repeats only the failed GET, retaining the exact signed URL.
        using var first = new Script((Short, Fault(HttpRequestError.NameResolutionError)), (Short, Redirect(Share + "?from=share")),
            (Share, Fault(HttpRequestError.SecureConnectionError, new IOException("SECRET"))), (Share, Page()),
            (Play, Fault(HttpRequestError.ConnectionError)), (Play, Redirect(Node)),
            (Node, new(HttpStatusCode.ServiceUnavailable)), (Node, Redirect(Media)),
            (Media, new Failure(new TaskCanceledException("SECRET"))), (Media, Video(sample)));
        await new DownloadEngine(tools, first).DownloadAsync(request with { Link = Short }, first, token);
        Check(first.Retries >= 5, "Missing retry progress");
        Check(first.Complete && first.Saved is { Percent: 100 } && first.Saved.Title.Contains("海边"), "Missing Douyin completion");
        var path = first.Saved!.File!;
        Check(DownloadEngine.IsOutputFile(request.Folder, path) && sample.SequenceEqual(await File.ReadAllBytesAsync(path, token)),
            "The saved MP4 must match the public share stream");

        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-1));
        var written = File.GetLastWriteTimeUtc(path);
        using var retry = new Script((Share, Page()));
        await new DownloadEngine(tools, retry).DownloadAsync(request, retry, token);
        Check(retry.Complete && retry.Saved?.File == path && File.GetLastWriteTimeUtc(path) == written &&
            Directory.EnumerateFiles(request.Folder, "*", SearchOption.AllDirectories).Single() == path,
            "The full link should reuse the short link's file without fetching the media again");

        var cleanRequest = request with { NoWatermark = true };
        using var cleanRun = new Script((Share, Page(url: SharePlay)), (CleanPlay, Redirect(Node)), (Node, Video(sample)));
        await new DownloadEngine(tools, cleanRun).DownloadAsync(cleanRequest, cleanRun, token);
        var cleanPath = cleanRun.Saved?.File;
        Check(cleanRun.Complete && cleanPath != null && cleanPath != path && Path.GetFileName(cleanPath).Contains("无水印") &&
            cleanPath.EndsWith($" - {Id}.mp4", StringComparison.Ordinal) &&
            sample.SequenceEqual(await File.ReadAllBytesAsync(cleanPath, token)) && File.GetLastWriteTimeUtc(path) == written,
            "The clean version must coexist with the original share file");
        using var cleanRetry = new Script((Share, Page(url: SharePlay)));
        await new DownloadEngine(tools, cleanRetry).DownloadAsync(cleanRequest, cleanRetry, token);
        Check(cleanRetry.Complete && cleanRetry.Saved?.File == cleanPath &&
            Directory.EnumerateFiles(request.Folder).Count() == 2, "A retry must reuse the clean file only");

        // Direct platforms deliver one MP4. Export locally and reuse only the requested variant.
        foreach (var mode in new[] { OutputMode.AudioOnly, OutputMode.VideoOnly, OutputMode.Separate })
        {
            var export = request with { Mode = mode, Folder = Path.Combine(root, mode.ToString()) };
            using var download = new Script((Share, Page()), (Play, Video(sample)));
            await new DownloadEngine(tools, download).DownloadAsync(export, download, token);
            string file = download.Saved!.File!;
            Check(download.Complete && DownloadEngine.IsOutputFile(export.Folder, file, mode) &&
                Directory.EnumerateFiles(export.Folder).Count() == (mode == OutputMode.Separate ? 2 : 1),
                "Direct export left extra files or used the wrong extension");
            if (mode != OutputMode.AudioOnly)
                Check(!(await new DownloadEngine(tools).ProbeAsync(file, token)).HasAudio, "Expected silent video");
            if (mode == OutputMode.Separate) Check(File.Exists(Path.ChangeExtension(file, ".m4a")), "Missing audio");
            using var repeat = new Script((Share, Page()));
            await new DownloadEngine(tools, repeat).DownloadAsync(export, repeat, token);
            Check(repeat.Complete && repeat.Saved?.File == file, "Direct export retry fetched media again");
        }
    }

    private static bool Empty(string folder) => !Directory.Exists(folder) ||
        !Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any();

    private static HttpResponseMessage Page(string id = Id, string url = Play, bool disabled = false, int duration = 1000)
    {
        var item = new Dictionary<string, object> {
            ["aweme_id"] = id, ["aweme_type"] = 0, ["desc"] = "海边", ["author"] = new { nickname = "作者" },
            ["video"] = new { duration, play_addr = new { url_list = new[] { url } } }
        };
        if (disabled) item["allow_download"] = false;
        var loaderData = new Dictionary<string, object?> {
            ["video_layout"] = null,
            ["video_(id)/page"] = new { videoInfoRes = new { status_code = 0, item_list = new[] { item } } }
        };
        return Html("<script>window._ROUTER_DATA = " + JsonSerializer.Serialize(new { loaderData }) + ";</script>");
    }

    private static HttpResponseMessage Html(string text) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(text, Encoding.UTF8, "text/html")
    };

    private static HttpResponseMessage Redirect(string url) => new(HttpStatusCode.Found)
    {
        Headers = { Location = new Uri(url) }
    };

    private static HttpResponseMessage Video(byte[] bytes) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(bytes) { Headers = { ContentType = new("video/mp4") } }
    };

    private static Failure Fault(HttpRequestError kind, Exception? inner = null) =>
        new(new HttpRequestException(kind, Node, inner));

    private sealed class Failure(Exception error) : HttpResponseMessage
    {
        public Exception Error { get; } = error;
    }

    private sealed class Script(params (string Url, HttpResponseMessage Reply)[] steps) : HttpMessageHandler, IProgress<Transfer>
    {
        private int index;
        public bool Complete => index == steps.Length;
        public CancellationTokenSource? Stop { get; init; }
        public CancellationTokenSource? StopOnRetry { get; init; }
        public int Retries { get; private set; }
        public Transfer? Saved { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Check(request.Method == HttpMethod.Get && index < steps.Length && request.RequestUri!.AbsoluteUri == steps[index].Url,
                $"Unexpected Douyin request at step {index + 1}");
            Check(!request.Headers.Contains("Cookie") && request.Headers.Authorization == null, "Unexpected credentials");
            var response = steps[index++].Reply;
            if (response is Failure failure) return Task.FromException<HttpResponseMessage>(failure.Error);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }

        public void Report(Transfer update)
        {
            Check(!update.ToString().Contains("SECRET") && !update.Detail.Contains("://"), "Douyin progress exposed a temporary media URL");
            if (update.Detail.Contains("重试"))
            {
                Retries++;
                StopOnRetry?.Cancel();
            }
            if (update.File != null) Saved = update;
            else if (update.Percent is > 0 and < 100) Stop?.Cancel();
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
