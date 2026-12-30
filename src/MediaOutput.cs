using System.IO;
using System.Text;
using System.Text.Json;

namespace Bdownload;

internal sealed partial class DownloadEngine
{
    private sealed record Tracks(string Video, string Audio, string Resolution, double Seconds,
        double VideoSeconds, double AudioSeconds, bool Mp4)
    {
        public bool HasVideo => Video.Length > 0;
        public bool HasAudio => Audio.Length > 0;
    }

    private async Task<Tracks> InspectAsync(string path, CancellationToken token)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
        timer.CancelAfter(TimeSpan.FromSeconds(30));
        var json = new StringBuilder();
        string[] args = ["-v", "error", "-protocol_whitelist", "file", "-show_entries",
            "stream=codec_type,codec_name,width,height,duration:stream_disposition=attached_pic:format=duration,format_name",
            "-of", "json", "-i", path];
        await ExecuteAsync("ffprobe", args, line => { json.AppendLine(line); return Task.CompletedTask; }, timer.Token);
        using var doc = JsonDocument.Parse(json.ToString());
        var streams = doc.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var video = streams.FirstOrDefault(s => Value(s, "codec_type") == "video" &&
            Field(Field(s, "disposition"), "attached_pic").ToString() != "1" &&
            Number(Field(s, "width").ToString()) > 0 && Number(Field(s, "height").ToString()) > 0);
        var audio = streams.FirstOrDefault(s => Value(s, "codec_type") == "audio");
        var format = Field(doc.RootElement, "format");
        double seconds = Number(Value(format, "duration"));
        if (seconds <= 0 || seconds > TimeSpan.MaxValue.TotalSeconds)
            throw new InvalidDataException("文件缺少有效时长，请重新下载。");
        var resolution = video.ValueKind == JsonValueKind.Undefined ? "" :
            $"{Field(video, "width")} × {Field(video, "height")}";
        return new(Value(video, "codec_name"), Value(audio, "codec_name"), resolution, seconds,
            Number(Value(video, "duration")), Number(Value(audio, "duration")),
            Value(format, "format_name").Split(',').Contains("mp4"));
    }

    internal async Task<VideoInfo> ProbeAsync(string path, CancellationToken token)
    {
        var info = await InspectAsync(path, token);
        if (!info.HasVideo) throw new InvalidDataException("MP4 文件缺少有效的视频轨道。");
        return new(info.Resolution, TimeSpan.FromSeconds(info.Seconds), info.HasAudio, new FileInfo(path).Length);
    }

    // Each mode owns different names. A silent export can never satisfy a later full-video request.
    internal static string OutputPath(string path, OutputMode mode) => mode switch
    {
        OutputMode.Merged => path,
        OutputMode.AudioOnly => Path.ChangeExtension(path, ".m4a"),
        OutputMode.VideoOnly => Path.ChangeExtension(path, null) + " [仅画面].mp4",
        OutputMode.Separate => Path.ChangeExtension(path, null) + " [分离].mp4",
        _ => throw new InvalidDataException("请选择有效的输出方式。")
    };

    private static void CheckTracks(Tracks info, OutputMode mode, bool expectAudio, double expectedSeconds)
    {
        if (!info.Mp4 || info.HasVideo != (mode != OutputMode.AudioOnly) ||
            (mode is OutputMode.VideoOnly or OutputMode.Separate && info.HasAudio))
            throw new InvalidDataException("文件的画面或音轨与所选输出方式不符，请检查已有文件。");
        if ((mode == OutputMode.AudioOnly || mode == OutputMode.Merged && expectAudio) && !info.HasAudio)
            throw new InvalidDataException("文件缺少音轨，请检查已有文件或更换保存目录重试。");
        // Container duration alone can hide a truncated audio or video track.
        double minimum = Math.Max(expectedSeconds, info.Seconds) * .95 - 1;
        if (info.Seconds < minimum || info.VideoSeconds > 0 && info.VideoSeconds < minimum ||
            info.AudioSeconds > 0 && info.AudioSeconds < minimum)
            throw new InvalidDataException("文件或其中一条轨道时长明显短于原片，请检查已有文件或重试。");
    }

    // Older versions may have left a silent or truncated MP4 under the normal name.
    // Preserve the original and reuse a valid replacement on later retries.
    private async Task<(string Path, Tracks? Existing)> FindTargetAsync(string path, OutputMode mode,
        double expectedSeconds, bool expectAudio, CancellationToken token)
    {
        string primary = OutputPath(path, mode);
        if (!File.Exists(primary)) return (primary, null);
        try
        {
            var info = await InspectAsync(primary, token);
            CheckTracks(info, mode, expectAudio, expectedSeconds);
            return (primary, info);
        }
        catch (InvalidDataException) when (mode == OutputMode.Merged)
        {
            string repair = Path.ChangeExtension(primary, null) + " [补全].mp4";
            if (!File.Exists(repair)) return (repair, null);
            var info = await InspectAsync(repair, token);
            CheckTracks(info, mode, expectAudio, expectedSeconds);
            return (repair, info);
        }
    }

    private async Task<Transfer?> ExistingMediaAsync(string path, OutputMode mode, string title,
        double expectedSeconds, bool expectAudio, CancellationToken token)
    {
        var (primary, info) = await FindTargetAsync(path, mode, expectedSeconds, expectAudio, token);
        string audio = Path.ChangeExtension(primary, ".m4a");
        if (info == null || mode == OutputMode.Separate && !File.Exists(audio)) return null;
        if (mode == OutputMode.Separate)
            CheckTracks(await InspectAsync(audio, token), OutputMode.AudioOnly, true, Math.Max(expectedSeconds, info.Seconds));
        return MediaResult(primary, mode, title, info, true);
    }

    private static Transfer MediaResult(string primary, OutputMode mode, string title, Tracks info, bool existing)
    {
        long size = new FileInfo(primary).Length;
        if (mode == OutputMode.Separate) size += new FileInfo(Path.ChangeExtension(primary, ".m4a")).Length;
        var label = mode switch
        {
            OutputMode.AudioOnly => "音频 M4A",
            OutputMode.VideoOnly => "仅画面  ·  " + info.Resolution,
            OutputMode.Separate => "MP4 + M4A  ·  " + info.Resolution,
            _ => info.Resolution + (info.HasAudio ? "" : "  ·  无音轨")
        };
        string action = existing ? "文件已存在" : primary.EndsWith(" [补全].mp4", StringComparison.Ordinal)
            ? "已另存补全版，原文件保留" : "已保存";
        return new(title, action + "  ·  " + label + "  ·  " + Bytes(size), 100, primary);
    }

    // Inputs are private, completed downloads. Publish only after every requested output passes ffprobe.
    internal async Task<Transfer> ProduceAsync(string input, string? audioInput, string path, OutputMode mode,
        string title, double expectedSeconds, bool expectAudio, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var source = await InspectAsync(input, token);
        bool extra = audioInput != null && !string.Equals(input, audioInput, StringComparison.OrdinalIgnoreCase);
        var sound = extra ? await InspectAsync(audioInput!, token) : source;
        if (mode != OutputMode.AudioOnly && !source.HasVideo)
            throw new InvalidDataException("未获得有效画面，已停止保存。");
        if (!sound.HasAudio && (mode is OutputMode.AudioOnly or OutputMode.Separate ||
            mode == OutputMode.Merged && (expectAudio || extra)))
            throw new InvalidDataException("未获得有效音轨，无法生成所选文件。请确认原视频有声音后重试。");

        bool separate = mode == OutputMode.Separate;
        bool merged = mode == OutputMode.Merged;
        bool requireAudio = merged && sound.HasAudio;
        double seconds = Math.Max(expectedSeconds, source.Seconds);
        var (primary, existing) = await FindTargetAsync(path, mode, seconds, requireAudio, token);
        string audio = Path.ChangeExtension(primary, ".m4a");
        var folder = Path.GetDirectoryName(path)!;
        string prefix = Path.Combine(folder, ".bd-" + Guid.NewGuid().ToString("N"));
        string temp = prefix + Path.GetExtension(primary) + ".part";
        string tempAudio = prefix + ".m4a.part";
        bool writePrimary = existing == null;
        bool writeAudio = separate && !File.Exists(audio);
        try
        {
            // Keep compatible MP4 sources byte-for-byte. Only work on temporary paths until validation succeeds.
            string candidate = primary;
            if (writePrimary)
            {
                bool ready = source.Mp4 && !extra && source.Video is "h264" or "hevc" or "av1" or "mpeg4" &&
                    (merged ? source.Audio is "" or "aac" : mode != OutputMode.AudioOnly && !source.HasAudio);
                candidate = ready ? input : temp;
                if (!ready)
                    await WriteTracksAsync(input, extra ? audioInput : null, temp, source, sound,
                        mode != OutputMode.AudioOnly, requireAudio || mode == OutputMode.AudioOnly, token);
            }
            var info = existing ?? (candidate == input ? source : await InspectAsync(candidate, token));
            CheckTracks(info, mode, requireAudio, seconds);
            if (separate)
            {
                if (writeAudio)
                    await WriteTracksAsync(audioInput ?? input, null, tempAudio, sound, sound, false, true, token);
                CheckTracks(await InspectAsync(writeAudio ? tempAudio : audio, token), OutputMode.AudioOnly, true, seconds);
            }
            token.ThrowIfCancellationRequested();
            if (writeAudio) File.Move(tempAudio, audio, overwrite: false);
            try
            {
                if (writePrimary) File.Move(candidate, primary, overwrite: false);
            }
            catch
            {
                if (writeAudio) DeleteMediaTemp(audio);
                throw;
            }
            return MediaResult(primary, mode, title, info, !writePrimary && !writeAudio);
        }
        finally
        {
            DeleteMediaTemp(temp);
            if (separate) DeleteMediaTemp(tempAudio);
        }
    }

    private async Task WriteTracksAsync(string input, string? audioInput, string target, Tracks picture,
        Tracks sound, bool video, bool audio, CancellationToken token)
    {
        // Stream-copy the original tracks first. Use portable H.264/AAC for incompatible codecs or mux failures.
        bool copyVideo = picture.Video is "h264" or "hevc" or "av1" or "mpeg4";
        bool copyAudio = sound.Audio == "aac";
        for (int attempt = 0; ; attempt++)
        {
            var args = new List<string> { "-hide_banner", "-nostdin", "-v", "error", "-n",
                "-protocol_whitelist", "file", "-i", input };
            if (audio && audioInput != null) args.AddRange(["-protocol_whitelist", "file", "-i", audioInput]);
            if (video)
            {
                args.AddRange(["-map", "0:V:0", "-c:v"]);
                if (copyVideo) args.Add("copy");
                else args.AddRange(["libx264", "-preset", "veryfast", "-crf", "18", "-pix_fmt", "yuv420p"]);
            }
            if (audio)
            {
                args.AddRange(["-map", audioInput == null ? "0:a:0" : "1:a:0", "-c:a"]);
                if (copyAudio) args.Add("copy");
                else args.AddRange(["aac", "-b:a", "192k"]);
            }
            args.AddRange(["-map_chapters", "-1", "-movflags", "+faststart", "-f", video ? "mp4" : "ipod", target]);
            try
            {
                await ExecuteAsync("ffmpeg", args, _ => Task.CompletedTask, token);
                return;
            }
            catch (InvalidDataException) when (attempt == 0 && (video && copyVideo || audio && copyAudio))
            {
                token.ThrowIfCancellationRequested();
                DeleteMediaTemp(target);
                copyVideo = copyAudio = false;
            }
        }
    }

    private static void DeleteMediaTemp(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
