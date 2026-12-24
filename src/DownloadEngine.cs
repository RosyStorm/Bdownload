using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bdownload;

internal record DownloadRequest(string Link, string Folder, int Quality, bool AllParts,
    [property: System.Text.Json.Serialization.JsonIgnore] bool AllowPublicResolver = false,
    // Keep the v1.3 history key so pending Douyin tasks retain their choice.
    [property: System.Text.Json.Serialization.JsonPropertyName("DouyinNoWatermark")] bool NoWatermark = false);
internal record Transfer(string Title, string Detail, double? Percent = null, string? File = null);
internal record VideoInfo(string Resolution, TimeSpan Duration, bool HasAudio, long Size);

internal sealed partial class DownloadEngine(string tools, HttpMessageHandler? httpHandler = null)
{
    private const string InfoTag = "BD_INFO ";
    private const string ProgressTag = "BD_PROGRESS ";
    private const string DoneTag = "BD_DONE ";
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    internal static async Task<string> ResolveAsync(string input, bool allParts, CancellationToken token)
    {
        var uri = new Uri(input);
        string requestedPage = uri.Query;
        for (int i = 0; i < 5; i++)
        {
            if (uri.Host == "www.bilibili.com")
            {
                if (uri.AbsolutePath.StartsWith("/video/", StringComparison.Ordinal))
                    return uri.GetLeftPart(UriPartial.Path) + (allParts ? "" : requestedPage.Length > 0 ? requestedPage : uri.Query);
                return uri.AbsoluteUri;
            }
            if (uri.Host is not ("b23.tv" or "bili2233.cn")) break;
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36");
            using var response = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is < 300 or > 399 || response.Headers.Location is not { } location) break;
            var target = new Uri(uri, location);
            if (target.Scheme is not ("https" or "http") || !target.IsDefaultPort || target.UserInfo.Length != 0 ||
                target.Host is not ("b23.tv" or "bili2233.cn" or "bilibili.com" or "www.bilibili.com" or "m.bilibili.com")) break;
            // Only ever follow another canonical, supported Bilibili link.
            try { uri = new Uri(BiliLinks.Parse(target.AbsoluteUri).Single()); }
            catch (Exception e) when (e is InvalidOperationException or FormatException) { break; }
        }
        throw new InvalidDataException("短链接没有跳转到支持的视频页，请复制浏览器地址栏中的完整视频链接。");
    }

    internal static IEnumerable<string> Arguments(DownloadRequest request, string url, string tools, string temp)
    {
        string res = request.Quality == 0 ? "res" : $"res:{request.Quality}";
        // Prefer playback formats with no watermark indication, including
        // formats without a note. A baked-in mark can be treated in the editor.
        const string filter = "[format_note!~=?'(?i)(?<!无)水印|(?<!no )watermark']";
        string formats = request.NoWatermark ? $"bv*{filter}+ba/b{filter}/bv*+ba/b" : "bv*+ba/b";
        string suffix = request.NoWatermark ? " [播放版]" : "";
        var args = new List<string> {
            "--ignore-config", "--no-plugin-dirs", "--no-cache-dir", "--encoding", "utf-8",
            "--ffmpeg-location", tools, "--socket-timeout", "20", "--retries", "3",
            "--fragment-retries", "3", "--abort-on-unavailable-fragments",
            "--no-overwrites", "--continue", "--no-mtime", "--windows-filenames",
            "--no-simulate", "--newline", "--progress", "--progress-delta", "0.25", "--color", "never",
            "--print", "before_dl:" + InfoTag + "%(.{title,id,resolution,playlist_index,playlist_count,acodec,duration})j",
            "--print", "after_move:" + DoneTag + "%(filepath)j",
            "--progress-template", "download:" + ProgressTag +
                "%(info.vcodec)s|%(progress.downloaded_bytes)s|%(progress.total_bytes,progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s|%(progress.status)s",
            "--progress-template", "postprocess:BD_PROCESS %(progress.status)s",
            "-f", formats, "-S", res + ",vcodec:h264,acodec:aac",
            "--merge-output-format", "mp4", "--remux-video", "mp4",
            "--paths", "home:" + request.Folder, "--paths", "temp:" + temp,
            "-o", "%(title).60s [%(id)s] [%(resolution)s]" + suffix + ".%(ext)s"
        };
        if (request.AllParts) args.Add("--yes-playlist");
        else args.AddRange(["--no-playlist", "--playlist-items", "1"]);
        args.AddRange(["--", url]);
        return args;
    }

    public async Task DownloadAsync(DownloadRequest request, IProgress<Transfer> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool weChat = BiliLinks.IsWeChat(request.Link), douyin = BiliLinks.IsDouyin(request.Link);
        bool xhs = BiliLinks.IsXiaohongshu(request.Link);
        foreach (var name in weChat || douyin || xhs ? new[] { "ffprobe" } : new[] { "yt-dlp", "ffmpeg", "ffprobe" })
            if (!File.Exists(Path.Combine(tools, name + ".exe")))
                throw new FileNotFoundException($"缺少 tools\\{name}.exe，请将完整的 tools 文件夹放在程序旁。");
        if (xhs)
        {
            await DownloadXiaohongshuAsync(request, progress, token, httpHandler);
            return;
        }
        if (weChat)
        {
            await DownloadWeChatAsync(request, progress, token, httpHandler);
            return;
        }
        if (douyin)
        {
            await DownloadDouyinAsync(request, progress, token, httpHandler);
            return;
        }
        var url = await ResolveAsync(request.Link, request.AllParts, token);
        Directory.CreateDirectory(request.Folder);
        var temp = Path.Combine(request.Folder, ".Bdownload");
        string title = "", resolution = "", sequence = "";
        bool expectAudio = false, downloading = false;
        double duration = 0;
        int count = 0;
        try
        {
            await ExecuteAsync("yt-dlp", Arguments(request, url, tools, temp), async line =>
            {
                if (line.StartsWith(InfoTag, StringComparison.Ordinal))
                {
                    using var doc = JsonDocument.Parse(line[InfoTag.Length..]);
                    var data = doc.RootElement;
                    string Get(string key) => data.TryGetProperty(key, out var value) ? value.ToString() : "";
                    title = Get("title").ReplaceLineEndings(" ");
                    if (request.NoWatermark) title = "【播放版】" + title;
                    resolution = Get("resolution");
                    expectAudio = Get("acodec") is not ("" or "none" or "unknown");
                    duration = Number(Get("duration"));
                    string index = Get("playlist_index"), total = Get("playlist_count");
                    sequence = index == "" ? "" : $"第 {index}{(total == "" ? "" : " / " + total)} 项  ·  ";
                    downloading = false;
                    progress.Report(new(title, sequence + resolution + "  ·  准备下载"));
                }
                else if (line.StartsWith(ProgressTag, StringComparison.Ordinal))
                {
                    downloading = true;
                    var status = ParseProgress(line[ProgressTag.Length..]);
                    progress.Report(new(title, sequence + resolution + "  ·  " + status.Text, status.Percent));
                }
                else if (line == "BD_PROCESS started" && downloading)
                {
                    progress.Report(new(title, sequence + resolution + "  ·  正在处理音视频"));
                }
                else if (line.StartsWith(DoneTag, StringComparison.Ordinal))
                {
                    var path = JsonSerializer.Deserialize<string>(line[DoneTag.Length..]);
                    if (path == null || !IsOutputFile(request.Folder, path))
                        throw new InvalidDataException("没有生成预期的 MP4 文件，请检查保存目录。");
                    progress.Report(new(title, sequence + "正在检查 MP4 文件"));
                    var media = await ProbeAsync(path, token);
                    if (expectAudio && !media.HasAudio)
                        throw new InvalidDataException("生成的视频缺少音轨，请检查已有文件或更换目录后重试。");
                    if (duration > 0 && media.Duration.TotalSeconds < duration * .95 - 2)
                        throw new InvalidDataException("文件时长与原视频不符，请检查已有文件或更换目录后重试。");
                    count++;
                    string detail = (downloading ? "已保存" : "文件已存在") + "  ·  " + media.Resolution +
                        "  ·  " + Bytes(media.Size) + (media.HasAudio ? "" : "  ·  无音轨");
                    progress.Report(new(title, sequence + detail, 100, path));
                }
            }, token);
            if (count == 0) throw new InvalidDataException("未找到可下载的视频，请确认网页能正常播放并检查分 P 编号。");
        }
        finally
        {
            // Never delete any files here. An interrupted transfer may still be resumable.
            try { Directory.Delete(temp, recursive: false); }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
        }
    }

    internal static bool IsOutputFile(string folder, string file) =>
        Path.IsPathFullyQualified(file) && Path.GetExtension(file).Equals(".mp4", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), StringComparison.OrdinalIgnoreCase)
        && File.Exists(file);

    internal async Task<VideoInfo> ProbeAsync(string path, CancellationToken token)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
        timer.CancelAfter(TimeSpan.FromSeconds(30));
        var json = new StringBuilder();
        string[] args = ["-v", "error", "-protocol_whitelist", "file", "-show_entries", "stream=codec_type,width,height:format=duration", "-of", "json", "-i", path];
        await ExecuteAsync("ffprobe", args, line => { json.AppendLine(line); return Task.CompletedTask; }, timer.Token);
        using var doc = JsonDocument.Parse(json.ToString());
        var streams = doc.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        bool HasType(JsonElement stream, string type) => stream.GetProperty("codec_type").GetString() == type;
        var video = streams.FirstOrDefault(s => HasType(s, "video"));
        if (video.ValueKind == JsonValueKind.Undefined ||
            !doc.RootElement.GetProperty("format").TryGetProperty("duration", out var value) || Number(value.ToString()) <= 0)
            throw new InvalidDataException("MP4 文件缺少有效的视频轨道或时长，请换一个目录重试。");
        var res = video.GetProperty("width").GetInt32() + " × " + video.GetProperty("height").GetInt32();
        return new(res, TimeSpan.FromSeconds(Number(value.ToString())), streams.Any(s => HasType(s, "audio")), new FileInfo(path).Length);
    }

    private async Task ExecuteAsync(string name, IEnumerable<string> args, Func<string, Task> output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(Path.Combine(tools, name + ".exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = tools,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) start.ArgumentList.Add(a);
        start.Environment["PYTHONUTF8"] = "1";
        using var process = Process.Start(start) ?? throw new IOException($"无法启动 {name}。");
        process.StandardInput.Close();
        void Kill()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        using var cancel = token.Register(Kill);
        async Task<string> ReadErrors()
        {
            string last = "", error = "";
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                if (line.Length > 0) last = line;
                if (line.StartsWith("ERROR:", StringComparison.Ordinal)) error = line;
            }
            return error.Length == 0 ? last : error;
        }
        var errors = ReadErrors();
        try
        {
            while (await process.StandardOutput.ReadLineAsync(token) is { } line) await output(line);
            await process.WaitForExitAsync(token);
            var reason = await errors;
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new InvalidDataException(DescribeError(name, reason));
        }
        catch
        {
            Kill();
            await process.WaitForExitAsync();
            await errors;
            throw;
        }
    }

    private static double Number(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : 0;

    private static string Bytes(double n) =>
        n >= 1L << 30 ? $"{n / (1L << 30):0.00} GB" : n >= 1 << 20 ? $"{n / (1 << 20):0.0} MB" : $"{n / 1024:0} KB";

    internal static (string Text, double? Percent) ParseProgress(string line)
    {
        var fields = line.Split('|');
        if (fields.Length != 6) return ("下载中", null);
        string text = fields[0] == "none" ? "音频" : "视频";
        double done = Number(fields[1]), total = Number(fields[2]), speed = Number(fields[3]), eta = Number(fields[4]);
        double? percent = total > 0 ? Math.Clamp(100 * done / total, 0, 100) : null;
        if (fields[5] == "finished") return (text + "已下载", 100);
        text += percent.HasValue ? $"  {percent:0.0}%  /  {Bytes(total)}" : $"  {Bytes(done)}";
        if (speed > 0) text += "  ·  " + Bytes(speed) + "/s";
        if (eta is > 0 and < 86400) text += "  ·  剩余 " + TimeSpan.FromSeconds(eta).ToString(eta >= 3600 ? @"h\:mm\:ss" : @"mm\:ss");
        return (text, percent);
    }

    internal static string DescribeError(string name, string details)
    {
        bool Has(params string[] words) => words.Any(s => details.Contains(s, StringComparison.OrdinalIgnoreCase));
        if (Has("No space left", "disk full", "112]")) return "磁盘空间不足，请清理空间或更换保存目录。";
        if (Has("Permission denied", "Access is denied", "Errno 13")) return "没有写入权限，请选择可写的保存目录。";
        if (Has("too long", "WinError 206")) return "文件路径过长，请选择更短的保存目录。";
        if (name == "ffprobe") return "文件校验未通过，请检查已有文件或更换目录重试。";
        if (Has("412", "429", "403", "-352", "risk control")) return "站点暂时拒绝了请求，请稍后重试，并确认网页可以正常播放。";
        if (Has("login", "sign in", "premium", "member", "paywall", "payment", "purchase", "会员", "登录"))
            return "此视频可能需要登录或付费权限，本工具仅下载公开可访问的内容。";
        if (Has("region", "country", "geo-restricted")) return "此视频在当前地区不可用。";
        if (Has("not available", "not found", "404", "deleted", "removed", "no video formats", "no formats"))
            return "视频或所选格式不可用，请检查链接和分 P 编号。";
        if (Has("timed out", "timeout", "connection", "network", "getaddrinfo", "certificate"))
            return "网络连接失败，请检查网络及代理设置后重试。";
        if (Has("ffmpeg", "postprocessing")) return "音视频合并失败，请检查磁盘空间及 tools 目录中的 FFmpeg。";
        var clean = Regex.Replace(details, @"https?://\S+", "[链接]").Replace("ERROR: ", "").Trim();
        return clean.Length == 0 ? "下载失败，请确认链接有效并稍后重试。" : "下载失败 · " + clean[..Math.Min(220, clean.Length)];
    }
}
