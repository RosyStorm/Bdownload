using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Bdownload;

// Coordinates are fractions of the displayed frame, after automatic rotation.
internal sealed record WatermarkRegion(double X, double Y, double Width, double Height);

internal sealed partial class DownloadEngine
{
    private sealed record EditSource(int Width, int Height, double Seconds, bool Audio);

    private static string LocalMp4(string source)
    {
        if (!Path.IsPathFullyQualified(source) || !Path.GetExtension(source).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择本机上的 MP4 视频。");
        var path = Path.GetFullPath(source);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network
            || !File.Exists(path))
            throw new InvalidDataException("找不到本地 MP4 文件，请重新选择。");
        return path;
    }

    internal async Task<double> LocalVideoSecondsAsync(string source, CancellationToken token) =>
        (await InspectSourceAsync(LocalMp4(source), token)).Seconds;

    private async Task<EditSource> InspectSourceAsync(string source, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var json = new StringBuilder();
        await ExecuteAsync("ffprobe", ["-v", "error", "-protocol_whitelist", "file", "-f", "mov", "-show_entries",
            "stream=codec_type,width,height:stream_disposition=attached_pic:stream_side_data=rotation:format=duration",
            "-of", "json", "-i", source], line => { json.AppendLine(line); return Task.CompletedTask; }, timeout.Token);
        using var doc = JsonDocument.Parse(json.ToString());
        var streams = doc.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var video = streams.FirstOrDefault(s => Value(s, "codec_type") == "video" &&
            Field(Field(s, "disposition"), "attached_pic").ToString() != "1");
        double seconds = Number(Field(Field(doc.RootElement, "format"), "duration").ToString());
        if (seconds <= 0 || video.ValueKind != JsonValueKind.Object ||
            !Field(video, "width").TryGetInt32(out int width) || !Field(video, "height").TryGetInt32(out int height) ||
            width < 4 || height < 4)
            throw new InvalidDataException("未找到有效画面，请选择可播放的 MP4 文件。");

        if (Field(video, "side_data_list") is { ValueKind: JsonValueKind.Array } sideData)
            foreach (var entry in sideData.EnumerateArray())
                if (Field(entry, "rotation") is { ValueKind: JsonValueKind.Number } rotation)
                {
                    if (rotation.GetDouble() % 90 != 0)
                        throw new InvalidDataException("暂不支持非直角旋转的视频。");
                    if (rotation.GetDouble() % 180 != 0) (width, height) = (height, width);
                    break;
                }
        return new(width, height, seconds, streams.Any(s => Value(s, "codec_type") == "audio"));
    }

    private static string RemovalFilter(EditSource video, WatermarkRegion[] regions)
    {
        if (regions.Length is < 1 or > 16) throw new InvalidDataException("请框选 1 到 16 个固定水印区域。");
        // delogo samples a border outside each rectangle. Add a two-pixel margin
        // for edge selections, then undo it while keeping even H.264 dimensions.
        var filters = new List<string> { "format=yuv420p", "pad=ceil(iw/2)*2+4:ceil(ih/2)*2+4:2:2" };
        foreach (var r in regions)
        {
            if (!(r.X >= 0 && r.Y >= 0 && r.X < 1 && r.Y < 1 && r.Width > 0 && r.Height > 0 &&
                  r.X + r.Width <= 1 + 1e-9 && r.Y + r.Height <= 1 + 1e-9))
                throw new InvalidDataException("水印区域超出视频画面，请重新框选。");
            int x = (int)Math.Floor(r.X * video.Width), y = (int)Math.Floor(r.Y * video.Height);
            int right = Math.Clamp((int)Math.Ceiling((r.X + r.Width) * video.Width), x + 1, video.Width);
            int bottom = Math.Clamp((int)Math.Ceiling((r.Y + r.Height) * video.Height), y + 1, video.Height);
            filters.Add($"delogo=x={x + 2}:y={y + 2}:w={right - x}:h={bottom - y}");
        }
        filters.Add("crop=iw-4:ih-4:2:2");
        return string.Join(',', filters);
    }

    internal Task<byte[]> PreviewFrameAsync(string source, double seconds, CancellationToken token) =>
        PreviewFrameAsync(source, seconds, [], token);

    internal async Task<byte[]> PreviewFrameAsync(string source, double seconds, IReadOnlyList<WatermarkRegion> regions,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        source = LocalMp4(source);
        if (!double.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var selected = regions.ToArray();
        var filters = selected.Length == 0 ? "" : RemovalFilter(await InspectSourceAsync(source, timeout.Token), selected) + ",";
        filters += "scale='min(iw,1280)':'min(ih,1280)':force_original_aspect_ratio=decrease:reset_sar=1";
        var png = Path.Combine(Path.GetTempPath(), $".bd-{Guid.NewGuid():N}.png");
        try
        {
            await ExecuteAsync("ffmpeg", ["-nostdin", "-v", "error", "-n", "-protocol_whitelist", "file",
                "-ss", seconds.ToString("0.######", CultureInfo.InvariantCulture), "-f", "mov", "-i", source,
                "-map", "0:V:0", "-frames:v", "1", "-vf", filters, "-c:v", "png", "-compression_level", "2",
                "-f", "image2", "-update", "1", png], _ => Task.CompletedTask, timeout.Token);
            if (!File.Exists(png) || new FileInfo(png).Length is <= 0 or > 12 * 1024 * 1024)
                throw new InvalidDataException("无法读取这一帧，请换一个时间点。");
            return await File.ReadAllBytesAsync(png, timeout.Token);
        }
        finally { DeleteEditTemp(png); }
    }

    internal async Task<string> RemoveWatermarkAsync(string source, IReadOnlyList<WatermarkRegion> regions,
        IProgress<double> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        source = LocalMp4(source);
        var selected = regions.ToArray();
        var input = await InspectSourceAsync(source, token);
        var filter = RemovalFilter(input, selected);
        var folder = Path.GetDirectoryName(source)!;
        var temp = Path.Combine(folder, $".bd-{Guid.NewGuid():N}.part");
        double percent = 0;
        progress.Report(percent);
        try
        {
            await ExecuteAsync("ffmpeg", ["-nostdin", "-v", "error", "-xerror", "-n", "-nostats", "-progress", "pipe:1",
                "-protocol_whitelist", "file", "-f", "mov", "-i", source, "-map", "0:V:0", "-map", "0:a?",
                "-vf", filter, "-c:v", "libx264", "-preset", "fast", "-crf", "18", "-pix_fmt", "yuv420p",
                "-c:a", "copy", "-movflags", "+faststart", "-f", "mp4", temp], line =>
            {
                const string marker = "out_time_us=";
                if (line.StartsWith(marker, StringComparison.Ordinal))
                {
                    double next = Math.Min(99, Number(line[marker.Length..]) / 10_000 / input.Seconds);
                    if (next > percent) progress.Report(percent = next);
                }
                return Task.CompletedTask;
            }, token);

            var output = await ProbeAsync(temp, token);
            if (input.Audio != output.HasAudio || output.Duration.TotalSeconds < input.Seconds * .99 - .1)
                throw new InvalidDataException("处理后的视频不完整，已保留原文件。");
            var stem = Path.GetFileNameWithoutExtension(source);
            if (stem.Length > 220) stem = string.Concat(stem.EnumerateRunes().Take(110));
            for (int index = 1; ; index++)
            {
                token.ThrowIfCancellationRequested();
                string number = index == 1 ? "" : $" ({index})";
                string result = Path.Combine(folder, $"{stem} - 去水印{number}.mp4");
                try { File.Move(temp, result, overwrite: false); }
                catch (IOException) when (File.Exists(result)) { continue; }
                progress.Report(100);
                return result;
            }
        }
        finally { DeleteEditTemp(temp); }
    }

    private static void DeleteEditTemp(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
