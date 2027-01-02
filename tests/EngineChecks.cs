using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Bdownload;

internal static class EngineChecks
{
    // “Fall” by Souzi-B. The uploader identifies the 13-second sample as CC0.
    private const string Sample = "https://www.bilibili.com/video/BV1gE411a7hi";

    public static async Task RunAsync(string tools, string output, bool online)
    {
        var folder = Path.Combine(Path.GetFullPath(output), "视频 测试 " + Guid.NewGuid().ToString("N")[..8]);
        var request = new DownloadRequest(Sample, folder, 480, false);
        var page = Sample + "?p=2";
        Check(await DownloadEngine.ResolveAsync(page, false, default) == page, "Keep explicit part");
        Check(await DownloadEngine.ResolveAsync(page, true, default) == Sample, "Remove part for all parts");

        var temp = Path.Combine(folder, ".Bdownload");
        var single = DownloadEngine.Arguments(request, page, tools, temp).ToList();
        var clean = DownloadEngine.Arguments(request with { NoWatermark = true }, page, tools, temp).ToList();
        Check(clean[clean.IndexOf("-f") + 1].Contains("watermark") &&
            clean[clean.IndexOf("-o") + 1] != single[single.IndexOf("-o") + 1], "Prefer unmarked Bilibili formats separately");
        var all = DownloadEngine.Arguments(request with { Quality = 0, AllParts = true }, Sample, tools, temp).ToList();
        Check(single.Contains("--no-playlist") && !single.Contains("--yes-playlist"), "Single part");
        Check(all.Contains("--yes-playlist") && !all.Contains("--playlist-items"), "All parts");
        Check(single[^2] == "--" && single[^1] == page, "Pass URL as one positional argument");
        Check(single.Contains("home:" + temp) && single.Contains("temp:" + temp) && !single.Contains("home:" + folder),
            "Never let the downloader publish individual tracks directly");
        Check(single.Contains("--no-overwrites") && single.Contains("--continue"), "Protect existing files");
        Check(single.Contains("--ignore-config") && single.Contains("--no-plugin-dirs"), "Ignore external configuration");
        Check(Option(single, "-S").StartsWith("res:480,") && Option(all, "-S").StartsWith("res,"), "Quality cap");
        Check(single.Contains("--abort-on-error") && Option(single, "-f") == "bv*,ba/b[acodec!=none]" &&
            single.Any(x => x.StartsWith("after_video:BD_END ")) && !single.Contains("--list-subs"),
            "Process all required streams together after each successful part");
        var sound = DownloadEngine.Arguments(request with { Mode = OutputMode.AudioOnly }, page, tools, temp).ToList();
        var picture = DownloadEngine.Arguments(request with { Mode = OutputMode.VideoOnly, KeepDanmaku = true },
            page, tools, temp).ToList();
        Check(Option(sound, "-f") == "ba/b[acodec!=none]" && !sound.Contains("--remux-video"), "Audio preference");
        Check(Option(picture, "-f") == "bv*" && picture.Contains("--list-subs"), "Picture with comment metadata");

        var video = DownloadEngine.ParseProgress("avc1|524288|2097152|1024|65|downloading");
        Check(video.Percent == 25 && video.Text.Contains("视频") && video.Text.Contains("KB/s")
            && video.Text.Contains("01:05"), "Video progress with speed and ETA");
        var audio = DownloadEngine.ParseProgress("none|256|NA|NA|NA|downloading");
        Check(audio.Percent == null && audio.Text.Contains("音频") && !audio.Text.Contains("剩余"), "Unknown audio size");
        Check(DownloadEngine.ParseProgress("none|1024|NA|0|0|finished").Percent == 100, "Finished audio");
        Check(DownloadEngine.ParseProgress("av01|101|100|0|0|downloading").Percent == 100, "Clamped progress");
        Check(DownloadEngine.ParseProgress("unexpected").Percent == null, "Unrecognized progress");

        foreach (var (error, hint) in new[] {
            ("[Errno 28] No space left on device", "空间"), ("[WinError 5] Access is denied", "权限"),
            ("HTTP Error 412", "HTTP 412"), ("Login required", "登录"), ("Connection timed out", "网络"),
            ("Video not found", "不可用"), ("Postprocessing failed", "合并") })
            Check(DownloadEngine.DescribeError("yt-dlp", error).Contains(hint), "Translation of " + error);
        Check(!DownloadEngine.DescribeError("yt-dlp", "ERROR: Bad response https://cdn.example/?token=secret")
            .Contains("secret"), "Mask temporary media URLs");

        if (online)
        {
            var shortLink = await DownloadEngine.ResolveAsync("https://b23.tv/BV1gE411a7hi", false, default);
            Check(shortLink == Sample, "Short URL expansion");
            await DownloadSampleAsync(new DownloadEngine(Path.GetFullPath(tools)), request);
        }
    }

    private static async Task DownloadSampleAsync(DownloadEngine engine, DownloadRequest request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var cancelOnTransfer = new InlineProgress(update =>
        {
            if (update.Percent.HasValue && update.File == null) stop.Cancel();
        });
        try
        {
            await engine.DownloadAsync(request, cancelOnTransfer, stop.Token);
            throw new Exception("Expected cancellation during transfer");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !token.IsCancellationRequested) { }
        Check(!Directory.EnumerateFiles(request.Folder, "*.mp4").Any(), "Cancellation must not publish a partial MP4");

        var updates = new List<Transfer>();
        var progress = new InlineProgress(updates.Add);
        await engine.DownloadAsync(request, progress, token);
        var completed = updates.Single(t => t.File != null);
        var path = completed.File!;
        Check(completed.Percent == 100 && completed.Title.Length > 0, "Finished event with title");
        Check(DownloadEngine.IsOutputFile(request.Folder, path) && !DownloadEngine.IsOutputFile(request.Folder + "-other", path),
            "Only accept files in selected folder");
        var video = await engine.ProbeAsync(path, token);
        Check(video.Resolution.EndsWith("480") && video.Duration.TotalSeconds is > 12 and < 15 && video.HasAudio
            && video.Size > 0, $"Unexpected media metadata: {video}");

        var before = File.GetLastWriteTimeUtc(path);
        var hash = SHA256.HashData(await File.ReadAllBytesAsync(path, token));
        updates.Clear();
        await engine.DownloadAsync(request, progress, token);
        var repeated = updates.Single(t => t.File != null);
        Check(repeated.Detail.Contains("已存在"), "Report that the file already exists");
        Check(repeated.File == path && Directory.EnumerateFiles(request.Folder, "*.mp4").Single() == path,
            "Repeated download should reuse the same file");
        Check(before == File.GetLastWriteTimeUtc(path) && hash.SequenceEqual(SHA256.HashData(await File.ReadAllBytesAsync(path, token))),
            "Repeated download modified the existing file");
    }

    private static string Option(List<string> args, string flag)
    {
        int i = args.IndexOf(flag);
        Check(i >= 0 && i + 1 < args.Count, "Missing option " + flag);
        return args[i + 1];
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    // Progress<T> posts asynchronously and could cancel only after the transfer completes.
    private sealed class InlineProgress(Action<Transfer> callback) : IProgress<Transfer>
    {
        public void Report(Transfer value) => callback(value);
    }
}
