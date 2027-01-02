using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bdownload;

internal enum OutputMode { Merged, AudioOnly, VideoOnly, Separate }

internal record DownloadRequest(string Link, string Folder, int Quality, bool AllParts,
    [property: System.Text.Json.Serialization.JsonIgnore] bool AllowPublicResolver = false,
    // Keep the v1.3 history key so pending Douyin tasks retain their choice.
    [property: System.Text.Json.Serialization.JsonPropertyName("DouyinNoWatermark")] bool NoWatermark = false,
    OutputMode Mode = OutputMode.Merged, bool KeepDanmaku = false);
internal record Transfer(string Title, string Detail, double? Percent = null, string? File = null, bool? DanmakuSaved = null);
internal record VideoInfo(string Resolution, TimeSpan Duration, bool HasAudio, long Size);

internal sealed partial class DownloadEngine(string tools, HttpMessageHandler? httpHandler = null)
{
    internal static string ToolPath(string directory, string name) =>
        Path.Combine(directory, OperatingSystem.IsWindows() ? name + ".exe" : name);

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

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

    internal static IEnumerable<string> Arguments(DownloadRequest request, string url, string tools, string temp,
        string? ready = null)
    {
        string res = request.Quality == 0 ? "res" : $"res:{request.Quality}";
        const string filter = "[format_note!~=?'(?i)(?<!无)水印|(?<!no )watermark']";
        // A comma asks yt-dlp for independent inputs. If there is no audio-only format,
        // a lower-resolution combined stream can still supply audio for the best picture.
        string picture = request.NoWatermark ? $"bv*{filter}/bv*" : "bv*";
        const string sound = "ba/b[acodec!=none]";
        string formats = request.Mode switch
        {
            OutputMode.AudioOnly => sound,
            OutputMode.VideoOnly => picture,
            _ => picture + "," + sound
        };
        string suffix = request.NoWatermark ? " [播放版]" : "";
        string name = "%(title).60s [%(id)s]" +
            (request.Mode == OutputMode.AudioOnly ? "" : " [%(resolution)s]") + suffix;
        var args = new List<string> {
            "--ignore-config", "--no-plugin-dirs", "--no-cache-dir", "--encoding", "utf-8",
            "--ffmpeg-location", tools, "--socket-timeout", "20", "--retries", "3",
            "--fragment-retries", "3", "--abort-on-unavailable-fragments", "--abort-on-error",
            "--no-overwrites", "--continue", "--no-mtime", "--windows-filenames", "--fixup", "never",
            "--no-simulate", "--newline", "--progress", "--progress-delta", "0.25", "--color", "never",
            "--print", "before_dl:" + InfoTag +
                "%(.{title,id,resolution,filename,playlist_index,playlist_count,acodec,vcodec,duration,formats.:.acodec,subtitles.danmaku.0.url})j",
            "--print", "after_move:" + DoneTag + "%(filepath)j",
            "--print", "after_video:" + EndTag + "%(id)j",
            "--progress-template", "download:" + ProgressTag +
                "%(info.vcodec)s|%(progress.downloaded_bytes)s|%(progress.total_bytes,progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s|%(progress.status)s",
            "-f", formats, "-S", res + ",vcodec:h264,acodec:aac",
            "--paths", "home:" + (ready ?? temp), "--paths", "temp:" + temp,
            "-o", name + ".f%(format_id)s.%(ext)s"
        };
        if (request.KeepDanmaku && request.Mode != OutputMode.AudioOnly) args.Add("--list-subs");
        if (request.AllParts) args.Add("--yes-playlist");
        else args.AddRange(["--no-playlist", "--playlist-items", "1"]);
        args.AddRange(["--", url]);
        return args;
    }

    public async Task DownloadAsync(DownloadRequest request, IProgress<Transfer> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(request.Mode)) throw new InvalidDataException("请选择有效的输出方式。");
        bool weChat = BiliLinks.IsWeChat(request.Link), douyin = BiliLinks.IsDouyin(request.Link);
        bool xhs = BiliLinks.IsXiaohongshu(request.Link);
        foreach (var name in weChat || douyin || xhs ? new[] { "ffmpeg", "ffprobe" } : new[] { "yt-dlp", "ffmpeg", "ffprobe" })
            if (!File.Exists(ToolPath(tools, name)))
                throw new FileNotFoundException(OperatingSystem.IsMacOS()
                    ? $"应用内缺少 {name}，请从安装包重新复制完整的 Bdownload.app。"
                    : $"缺少 tools\\{name}.exe，请将完整的 tools 文件夹放在程序旁。");
        if (xhs) await DownloadXiaohongshuAsync(request, progress, token, httpHandler);
        else if (weChat) await DownloadWeChatAsync(request, progress, token, httpHandler);
        else if (douyin) await DownloadDouyinAsync(request, progress, token, httpHandler);
        else
        {
            string url = await ResolveAsync(request.Link, request.AllParts, token);
            await DownloadBiliPartsAsync(request with { Link = url }, progress, token,
                (partials, ready) => Arguments(request, url, tools, partials, ready));
        }
    }

    internal static bool IsOutputFile(string folder, string file) => IsOutputFile(folder, file, OutputMode.Merged);

    internal static bool IsOutputFile(string folder, string file, OutputMode mode) =>
        Path.IsPathFullyQualified(file) && Path.GetExtension(file).Equals(mode == OutputMode.AudioOnly ? ".m4a" : ".mp4", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), PathComparison)
        && File.Exists(file);

    private async Task ExecuteAsync(string name, IEnumerable<string> args, Func<string, Task> output, CancellationToken token,
        string? input = null)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(ToolPath(tools, name))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = tools,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        if (input != null) start.StandardInputEncoding = new UTF8Encoding(false);
        foreach (var a in args) start.ArgumentList.Add(a);
        start.Environment["PYTHONUTF8"] = "1";
        using var process = Process.Start(start) ?? throw new IOException($"无法启动 {name}。");
        void Kill()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        using var cancel = token.Register(Kill);
        async Task<string> ReadErrors()
        {
            string last = "", error = "";
            bool rejected = false;
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                if (line.Length > 0) last = line;
                if (line.StartsWith("ERROR:", StringComparison.Ordinal))
                {
                    error = line;
                    if (name == "yt-dlp" && DescribeError(name, line) == Bili412) rejected = true;
                }
            }
            return DescribeError(name, error.Length == 0 ? last : error, rejected);
        }
        var errors = ReadErrors();
        try
        {
            if (input != null) await process.StandardInput.WriteAsync(input.AsMemory(), token);
            process.StandardInput.Close();
            while (await process.StandardOutput.ReadLineAsync(token) is { } line) await output(line);
            await process.WaitForExitAsync(token);
            var reason = await errors;
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new InvalidDataException(reason);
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

    internal static string DescribeError(string name, string details, bool prior412 = false)
    {
        bool Has(params string[] words) => words.Any(s => details.Contains(s, StringComparison.OrdinalIgnoreCase));
        if (Has("No space left", "disk full", "112]")) return "磁盘空间不足，请清理空间或更换保存目录。";
        if (Has("Permission denied", "Access is denied", "Errno 13")) return "没有写入权限，请选择可写的保存目录。";
        if (Has("too long", "WinError 206")) return "文件路径过长，请选择更短的保存目录。";
        if (name == "ffprobe") return "文件校验未通过，请检查已有文件或更换目录重试。";
        if (name == "bili-page" && Has("(4) denied", "(4) restricted")) return "此视频未提供可下载的公开播放版本。";
        if (name == "bili-page") return "B 站返回 HTTP 412，系统 WebKit 也未取得公开播放信息。请在同一网络检查网页能否播放，稍后再试。";
        if (name == "yt-dlp" && Has("HTTP Error 412", "HTTP 412", "412 Precondition Failed", "blocked by server (412)"))
            return Bili412;
        if (Has("412", "429", "403", "-352", "risk control")) return "站点暂时拒绝了请求，请稍后重试，并确认网页可以正常播放。";
        if (Has("login", "sign in", "premium", "member", "paywall", "payment", "purchase", "会员", "登录"))
            return "此视频可能需要登录或付费权限，本工具仅下载公开可访问的内容。";
        if (Has("region", "country", "geo-restricted")) return "此视频在当前地区不可用。";
        if (Has("requested format is not available")) return "找不到所需的音视频轨道，请确认原片有音轨或调整输出方式后重试。";
        if (Has("not available", "not found", "404", "deleted", "removed", "no video formats", "no formats"))
            return "视频或所选格式不可用，请检查链接和分 P 编号。";
        if (Has("timed out", "timeout", "connection", "network", "getaddrinfo", "certificate"))
            return "网络连接失败，请检查网络及代理设置后重试。";
        if (Has("ffmpeg", "postprocessing")) return "音视频合并失败，请检查磁盘空间及 tools 目录中的 FFmpeg。";
        if (name == "yt-dlp" && prior412) return Bili412;
        var clean = Regex.Replace(details, @"https?://\S+", "[链接]").Replace("ERROR: ", "").Trim();
        return clean.Length == 0 ? "下载失败，请确认链接有效并稍后重试。" : "下载失败 · " + clean[..Math.Min(220, clean.Length)];
    }
}
