using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace Bdownload;

internal static class MediaChecks
{
    public static async Task RunAsync(string tools, string root, bool online)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "输出 " + Guid.NewGuid().ToString("N")[..8])).FullName;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var token = timeout.Token;
        var engine = new DownloadEngine(tools);
        var sample = await WeChatChecks.MakeSampleAsync(tools, folder);
        var input = Path.Combine(folder, "sample.mp4");
        var path = Path.Combine(folder, "导出.mp4");
        Task<Transfer> Export(OutputMode mode) => engine.ProduceAsync(input, null, path, mode, "样例", 1, false, token);
        var separate = (await Export(OutputMode.Separate)).File!;
        var sound = Path.ChangeExtension(separate, ".m4a");
        await AssertTracksAsync(separate, true, false);
        await AssertTracksAsync(sound, false, true);
        Check(File.Exists(input), "Separation consumed its source");
        var before = File.GetLastWriteTimeUtc(separate);
        File.Delete(sound);
        await Export(OutputMode.Separate);
        Check(File.Exists(sound) && before == File.GetLastWriteTimeUtc(separate), "Repair only the missing track");
        Check((await Export(OutputMode.Separate)).Detail.Contains("已存在"), "Separate output must be reusable");

        var merged = await engine.ProduceAsync(separate, sound, path, OutputMode.Merged, "样例", 1, true, token);
        Check(merged.File == path, "Expected a single MP4");
        await AssertTracksAsync(path, true, true);
        var audio = (await Export(OutputMode.AudioOnly)).File!;
        var picture = (await Export(OutputMode.VideoOnly)).File!;
        await AssertTracksAsync(picture, true, false);
        await AssertTracksAsync(audio, false, true);
        Check(Path.GetExtension(audio) == ".m4a" && DownloadEngine.IsOutputFile(folder, audio, OutputMode.AudioOnly) &&
            !DownloadEngine.IsOutputFile(folder, audio), "Unexpected audio filename or playback eligibility");
        Check(new[] { path, picture, audio, separate, sound }.Distinct().Count() == 5, "Output collision");
        Check(sample.SequenceEqual(await File.ReadAllBytesAsync(input, token)), "Source changed");
        string previous = Path.Combine(folder, "旧版.mp4");
        File.Copy(picture, previous);
        var repaired = await engine.ProduceAsync(separate, sound, previous, OutputMode.Merged, "样例", 1, true, token);
        Check(repaired.File != previous && repaired.File!.EndsWith(" [补全].mp4") &&
            File.ReadAllBytes(previous).SequenceEqual(File.ReadAllBytes(picture)), "Overwrote an incomplete existing file");
        await AssertTracksAsync(repaired.File!, true, true);
        var again = await engine.ProduceAsync(separate, sound, previous, OutputMode.Merged, "样例", 1, true, token);
        Check(again.File == repaired.File && again.Detail.Contains("已存在"), "Duplicate repair");
        string invalid = Path.Combine(folder, "缺音轨.mp4");
        foreach (var mode in new[] { OutputMode.Merged, OutputMode.Separate, OutputMode.AudioOnly })
        {
            try
            {
                await engine.ProduceAsync(separate, null, invalid, mode, "缺音轨", 1, true, token);
                throw new Exception("Missing audio accepted");
            }
            catch (InvalidDataException e) when (e.Message.Contains("音轨")) { }
        }
        Check(!Directory.EnumerateFiles(folder, "缺音轨*").Any(), "Missing audio left a partial result");
        string legacy = Path.Combine(folder, "旧编码.wav");
        await ToolAsync("ffmpeg", "-v", "error", "-i", sound, "-c:a", "pcm_s16le", legacy);
        var converted = await engine.ProduceAsync(separate, legacy, Path.Combine(folder, "兼容.mp4"),
            OutputMode.Merged, "兼容", 1, true, token);
        await AssertTracksAsync(converted.File!, true, true);
        try
        {
            await engine.ProduceAsync(separate, sound, invalid, OutputMode.Merged, "截断", 60, true, token);
            throw new Exception("Truncated output accepted");
        }
        catch (InvalidDataException e) when (e.Message.Contains("时长")) { }
        Check(!File.Exists(invalid) && !Directory.EnumerateFiles(folder, ".bd-*").Any(), "Temporary files leaked");
        await CheckPlaylistAsync(engine, tools, folder, input, separate, sound, token);
        await CheckQualityAsync();

        if (online)
        {
            string output = Path.Combine(folder, "B站");
            const string url = "https://www.bilibili.com/video/BV1gE411a7hi";
            foreach (var mode in Enum.GetValues<OutputMode>())
            {
                bool comments = mode == OutputMode.Merged;
                var report = new Capture();
                await engine.DownloadAsync(new DownloadRequest(url, output, 480, false, Mode: mode,
                    KeepDanmaku: comments), report, token);
                var result = report.Results.Single();
                string file = result.File!;
                Console.WriteLine($"{mode} | {result.Detail}");
                await AssertTracksAsync(file, mode != OutputMode.AudioOnly, mode is OutputMode.Merged or OutputMode.AudioOnly);
                if (mode == OutputMode.Separate) await AssertTracksAsync(Path.ChangeExtension(file, ".m4a"), false, true);
                if (comments)
                {
                    Check(result.DanmakuSaved == true &&
                        File.ReadAllText(Path.ChangeExtension(file, ".ass")).Contains("Dialogue:"), "Missing sample comments");
                    Check(Directory.EnumerateFiles(output).Count() == 2, "Unexpected tracks left beside the merged MP4");
                }
            }
            Check(Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Count() == 6,
                "Expected three MP4 files, two M4A files and one ASS file");
        }

        async Task CheckQualityAsync()
        {
            // One real H.264 frame per size keeps the test cheap. Scramble the
            // input order so selecting the first or last format cannot pass.
            var formats = new List<object>();
            foreach (var (height, color) in new[] { (1440, "red"), (2160, "blue"), (1080, "green") })
            {
                int width = height * 16 / 9;
                string file = Path.Combine(folder, $"track-{height}.mp4");
                await ToolAsync("ffmpeg", "-nostdin", "-v", "error", "-f", "lavfi", "-i",
                    $"color=c={color}:s={width}x{height}:r=1:d=1", "-c:v", "libx264", "-threads", "1",
                    "-preset", "ultrafast", "-n", file);
                formats.Add(new { url = new Uri(file).AbsoluteUri, format_id = $"v{height}", width, height,
                    vcodec = "avc1", acodec = "none" });
            }
            formats.Add(new { url = new Uri(sound).AbsoluteUri, format_id = "a1", vcodec = "none", acodec = "mp4a" });
            var metadata = JsonSerializer.Serialize(new { id = "quality", title = "选轨", extractor = "bilibili",
                extractor_key = "BiliBili", duration = 1, formats });
            foreach (var quality in new[] { 0, 1440, 1080 })
            {
                var request = new DownloadRequest("https://www.bilibili.com/video/BV1gE411a7hi?p=1",
                    Path.Combine(folder, $"选轨-{quality}"), quality, false);
                var report = new Capture();
                await engine.DownloadBiliPartsAsync(request, report, token, (partials, ready) =>
                    DownloadEngine.BiliPageArguments(request, tools, partials, ready).Prepend("--enable-file-urls"), metadata);
                var result = await engine.ProbeAsync(report.Results.Single().File!, token);
                int expected = quality == 0 ? 2160 : quality;
                Check(result.HasAudio && result.Resolution == $"{expected * 16 / 9} × {expected}",
                    $"Expected {expected}p with audio for quality {quality}, got {result.Resolution}, audio={result.HasAudio}");
            }
            Console.WriteLine("Bilibili local track selection passed for best (2160p), 1440p and 1080p with audio.");
        }

        async Task AssertTracksAsync(string file, bool video, bool audio)
        {
            using var doc = JsonDocument.Parse(await ToolAsync("ffprobe", "-v", "error", "-show_entries",
                "stream=codec_name,codec_type:format=duration", "-of", "json", file));
            var streams = doc.RootElement.GetProperty("streams").EnumerateArray().ToArray();
            Check(streams.Length == (video ? 1 : 0) + (audio ? 1 : 0) &&
                streams.Any(x => x.GetProperty("codec_type").GetString() == "video") == video &&
                streams.Any(x => x.GetProperty("codec_name").GetString() == "aac") == audio,
                "Unexpected tracks in " + Path.GetFileName(file));
        }

        async Task<string> ToolAsync(string name, params string[] args)
        {
            var start = new ProcessStartInfo(DownloadEngine.ToolPath(tools, name))
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true
            };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var child = Process.Start(start)!;
            string text = await child.StandardOutput.ReadToEndAsync(token);
            await child.WaitForExitAsync(token);
            Check(child.ExitCode == 0, name + " failed");
            return text;
        }
    }

    private static async Task CheckPlaylistAsync(DownloadEngine engine, string tools, string folder,
        string both, string picture, string sound, CancellationToken token)
    {
        // Feed the bundled downloader synthetic local streams. Production accepts only website links.
        var video = new { url = new Uri(picture).AbsoluteUri, format_id = "v1", width = 160, height = 90,
            vcodec = "avc1", acodec = "none" };
        var combined = new { url = new Uri(both).AbsoluteUri, format_id = "av", width = 160, height = 90,
            vcodec = "avc1", acodec = "mp4a" };
        object Audio(string file) => new { url = new Uri(file).AbsoluteUri, format_id = "a1", vcodec = "none", acodec = "mp4a" };
        object Part(string id, params object[] formats) => new
        {
            id, title = "同名视频", extractor = "bilibili", extractor_key = "BiliBili", duration = 1, formats
        };
        // Exercise the WebKit hand-off via stdin using only the two generated local streams.
        var piped = new DownloadRequest("https://www.bilibili.com/video/BV1gE411a7hi?p=1",
            Path.Combine(folder, "播放页管道"), 0, false);
        var received = new Capture();
        await engine.DownloadBiliPartsAsync(piped, received, token, (partials, ready) =>
            DownloadEngine.BiliPageArguments(piped, tools, partials, ready).Prepend("--enable-file-urls"),
            JsonSerializer.Serialize(Part("P1", video, Audio(sound))));
        var outputFile = received.Results.Single().File!;
        Check(DownloadEngine.IsOutputFile(piped.Folder, outputFile) &&
            Directory.EnumerateFiles(piped.Folder, "*", SearchOption.AllDirectories).Count() == 1 &&
            (await engine.ProbeAsync(outputFile, token)).HasAudio,
            "Piped playback metadata must produce one merged MP4 without intermediate files");
        Console.WriteLine("Bilibili metadata via stdin produced a single merged MP4.");
        var incomplete = piped with { Folder = Path.Combine(folder, "播放页缺音轨") };
        try
        {
            await engine.DownloadBiliPartsAsync(incomplete, new Capture(), token, (partials, ready) =>
                DownloadEngine.BiliPageArguments(incomplete, tools, partials, ready).Prepend("--enable-file-urls"),
                JsonSerializer.Serialize(Part("P2", video)));
            throw new Exception("WebKit merged mode must not silently publish a video-only input");
        }
        catch (InvalidDataException) { }
        Check(!Directory.EnumerateFiles(incomplete.Folder, "*.mp4").Any(), "A missing soundtrack left a silent output");

        foreach (bool fail in new[] { false, true })
        {
            var target = Path.Combine(folder, fail ? "缺失分轨" : "多分 P");
            var fixture = Path.Combine(folder, "playlist.json");
            var data = new
            {
                _type = "playlist", id = "test", title = "多分 P", extractor = "bilibili", extractor_key = "BiliBili",
                entries = new[] { Part("P1", video, Audio(sound)), fail ? Part("P2", video, Audio(sound + ".missing.m4a"))
                    : Part("P2", combined), Part("P3", video) }
            };
            await File.WriteAllTextAsync(fixture, JsonSerializer.Serialize(data), token);
            var request = new DownloadRequest("https://www.bilibili.com/video/BV1gE411a7hi", target, 0, true, NoWatermark: true);
            var progress = new Capture();
            try
            {
                await engine.DownloadBiliPartsAsync(request, progress, token, (partials, ready) =>
                    DownloadEngine.Arguments(request, request.Link, tools, partials, ready).SkipLast(2)
                        .Concat(["--no-clean-info-json", "--enable-file-urls", "--load-info-json", fixture, "--retries", "0"]));
                Check(!fail, "A missing audio URL was accepted");
            }
            catch (InvalidDataException) when (fail) { }
            int expected = fail ? 1 : 3;
            Check(progress.Results.Count == expected && Directory.EnumerateFiles(target).Count() == expected,
                "A failed item or a separate stream was published");
            for (int i = 0; i < expected; i++)
            {
                string file = progress.Results[i].File!;
                var output = await engine.ProbeAsync(file, token);
                Check(file.Contains($"[P{i + 1}]") && output.HasAudio == (i != 2), "Mismatched playlist tracks");
            }
        }
    }

    private sealed class Capture : IProgress<Transfer>
    {
        internal List<Transfer> Results { get; } = [];
        public void Report(Transfer value)
        {
            if (value.File != null) Results.Add(value);
        }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
}
