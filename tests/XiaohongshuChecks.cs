using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Bdownload;

internal static class XiaohongshuChecks
{
    private const string Id = "650000000000000012345abc";
    private const string Short = "https://xhslink.com/o/Test123";
    private const string Note = "https://www.xiaohongshu.com/explore/" + Id;
    private const string Share = "https://www.xiaohongshu.com/discovery/item/" + Id + "?type=video&xsec_token=SECRET";
    private const string Overseas = "https://www.rednote.com/discovery/item/" + Id + "?type=video&xsec_token=SECRET";
    private const string OverseasMedia = "https://sns-v28.rednotecdn.com/play.mp4?sign=SECRET";
    private const string OverseasBackup = "https://sns-video-default.rednotecdn.com/backup.mp4";
    private const string Primary = "https://sns-video-v4.xhscdn.com/stream/video.mp4?sign=SECRET";
    private const string Backup = "https://sns-bak-v1.xhscdn.com/backup.mp4";
    private const string Original = "https://sns-video-bd.xhscdn.com/raw/mock.mp4";

    internal static async Task RunAsync(string tools, string output)
    {
        tools = Path.GetFullPath(tools);
        var root = Directory.CreateDirectory(Path.Combine(output, "小红书 " + Guid.NewGuid().ToString("N")[..8])).FullName;
        var sample = await WeChatChecks.MakeSampleAsync(tools, root);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;
        var request = new DownloadRequest(Note, Path.Combine(root, "保存"), 0, false, AllowPublicResolver: true);

        async Task Reject(string name, params (string Url, HttpResponseMessage Reply)[] steps)
        {
            using var script = new Script(steps);
            var folder = Path.Combine(root, name);
            try
            {
                var job = request with { Link = steps[0].Url, Folder = folder };
                await new DownloadEngine(tools, script).DownloadAsync(job, script, token);
                throw new Exception(name + " unexpectedly succeeded");
            }
            catch (InvalidDataException e) { Check(!e.Message.Contains("SECRET"), "Shared credentials in failure"); }
            Check(script.Done && script.Saved == null && (!Directory.Exists(folder) ||
                !Directory.EnumerateFiles(folder).Any()), name + " failed at the wrong step or left a file");
        }

        await Reject("foreign-page", (Short, Redirect(Note.Replace(".com/", ".com.example/"))));
        await Reject("different-note", (Note, Redirect(Note.Replace(Id, "660000000000000012345abc"))));
        await Reject("rednote-different", (Note, Redirect(Overseas.Replace(Id, "660000000000000012345abc"))));
        await Reject("rednote-host", (Note, Redirect(Overseas.Replace(".com/", ".com.example/"))));
        await Reject("rednote-downgrade", (Note, Redirect(Overseas.Replace("https:", "http:"))));
        await Reject("rednote-login", (Note, Redirect("https://www.rednote.com/login?xsec_token=SECRET")));
        await Reject("rednote-early", (Short, Redirect(Overseas)));
        await Reject("rednote-private", (Note, Redirect(Overseas)), (Overseas, Page(allowed: false)));
        await Reject("rednote-no-redirect", (Note, Page(url: OverseasMedia)));
        await Reject("rednote-wrong-cdn", (Note, Redirect(Overseas)),
            (Overseas, Page(url: OverseasMedia.Replace("sns-v28", "other"))));
        await Reject("rednote-cdn-lookalike", (Note, Redirect(Overseas)),
            (Overseas, Page(url: OverseasMedia.Replace(".com/", ".com.example/"))));
        await Reject("rednote-cdn-redirect", (Note, Redirect(Overseas)), (Overseas, Page(url: OverseasMedia)),
            (OverseasMedia, Redirect(OverseasBackup.Replace("https:", "http:"))));
        await Reject("login", (Short, Redirect("https://www.xiaohongshu.com/404/login")));
        await Reject("wrong-id", (Note, Page(noteId: "660000000000000012345abc")));
        await Reject("image", (Note, Page(type: "normal")));
        await Reject("download-disabled", (Note, Page(allowed: false)));
        await Reject("protected", (Note, Page(drm: 1)));
        await Reject("wrong-media", (Note, Page(url: Primary.Replace(".com/", ".com.example/"))));
        await Reject("redirect", (Note, Page()), (Primary, Redirect("https://example.com/video.mp4")));
        await Reject("downgrade", (Note, Page()), (Primary, Redirect(Backup.Replace("https:", "http:"))));
        await Reject("not-video", (Note, Page()), (Primary, Video(new byte[18])));
        await Reject("truncated", (Note, Page(duration: 80000)), (Primary, Video(sample)));

        using var first = new Script((Short, Redirect(Share)), (Share, Page(backup: true)),
            (Primary, new(HttpStatusCode.NotFound)), (Backup, Video(sample)));
        await new DownloadEngine(tools, first).DownloadAsync(request with { Link = Short }, first, token);
        Check(first.Done && first.Saved is { Percent: 100 } && first.Saved.Title.Contains("undefined"), "Share stream not saved");
        string path = first.Saved!.File!;
        Check(DownloadEngine.IsOutputFile(request.Folder, path) && sample.SequenceEqual(await File.ReadAllBytesAsync(path, token)),
            "Saved note differs from MP4 stream");
        using var existing = new Script((Note, Page()));
        await new DownloadEngine(tools, existing).DownloadAsync(request, existing, token);
        Check(existing.Done && existing.Saved?.File == path, "The full link must reuse the short link's file");

        using var overseas = new Script((Short, Redirect(Share)), (Share, Redirect(Overseas)),
            (Overseas, Page(url: OverseasMedia)), (OverseasMedia, Redirect(OverseasBackup)), (OverseasBackup, Video(sample)));
        var international = request with { Link = Short, Folder = Path.Combine(root, "海外") };
        await new DownloadEngine(tools, overseas).DownloadAsync(international, overseas, token);
        Check(overseas.Done && overseas.Saved?.File is { } overseasPath &&
            sample.SequenceEqual(await File.ReadAllBytesAsync(overseasPath, token)), "RedNote redirect did not preserve the original note");

        var preferred = request with { NoWatermark = true };
        using var original = new Script((Note, Page(mobile: true)), (Original, Video(sample)));
        await new DownloadEngine(tools, original).DownloadAsync(preferred, original, token);
        Check(original.Done && original.Saved?.File is { } raw && raw != path && raw.Contains("（原片）"),
            "The original version must coexist with the standard one");
        using var play = new Script((Note, Page(origin: "../unsafe")), (Primary, Redirect(Backup)), (Backup, Video(sample)));
        await new DownloadEngine(tools, play).DownloadAsync(preferred, play, token);
        Check(play.Done && play.Saved?.File?.Contains("（播放版）") == true && !play.Saved.Title.Contains("无水印"),
            "A public stream must not be mislabeled as watermark-free");
    }

    private static HttpResponseMessage Page(string noteId = Id, string type = "video", bool allowed = true,
        string url = Primary, bool backup = false, bool mobile = false, string origin = "raw/mock.mp4",
        int drm = 0, int duration = 1000)
    {
        var track = new { masterUrl = url.Replace("https:", "http:"), width = 720, height = 1280, format = "mp4",
            duration, backupUrls = backup ? new[] { Backup } : Array.Empty<string>() };
        var note = new { noteId, type, title = "保留 undefined 字样", allowDownload = allowed,
            video = new { consumer = new { originVideoKey = origin }, media = new {
                video = new { drmType = drm }, stream = new { h264 = new[] { track }, h265 = Array.Empty<object>() } } } };
        object state = mobile ? new { noteData = new { data = new { noteData = note } } }
            : new { note = new { noteDetailMap = new Dictionary<string, object> { [Id] = new { note } } } };
        string literal = "{\"unused\":undefined,\"selected\":new Set([])," + JsonSerializer.Serialize(state)[1..];
        return new(HttpStatusCode.OK) { Content = new StringContent("<script>window.__INITIAL_STATE__ = " + literal + ";</script>") };
    }

    private static HttpResponseMessage Redirect(string url) => new(HttpStatusCode.Found) { Headers = { Location = new Uri(url) } };
    private static HttpResponseMessage Video(byte[] sample) => new(HttpStatusCode.OK)
        { Content = new ByteArrayContent(sample) { Headers = { ContentType = new("video/mp4") } } };

    private sealed class Script(params (string Url, HttpResponseMessage Reply)[] steps) : HttpMessageHandler, IProgress<Transfer>
    {
        private int index;
        public bool Done => index == steps.Length;
        public Transfer? Saved { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Check(index < steps.Length && request.Method == HttpMethod.Get && request.RequestUri?.AbsoluteUri == steps[index].Url,
                $"Unexpected Xiaohongshu request at step {index + 1}");
            Check(request.Headers.Authorization == null && !request.Headers.Contains("Cookie") &&
                request.Headers.Referrer?.Query is null or "", "Unexpected credentials");
            if (request.RequestUri!.Host.EndsWith(".rednotecdn.com", StringComparison.Ordinal))
                Check(request.Headers.Referrer?.AbsoluteUri == "https://www.rednote.com/", "Unexpected RedNote referrer");
            return Task.FromResult(steps[index++].Reply);
        }

        public void Report(Transfer update)
        {
            Check(!update.ToString().Contains("SECRET"), "Share or media token leaked");
            if (update.File != null) Saved = update;
        }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
}
