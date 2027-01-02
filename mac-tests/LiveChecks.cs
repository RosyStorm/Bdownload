using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bdownload;

// Explicit opt-in only. Nothing downloaded here is published or kept after the test.
internal sealed class LiveChecks : IProgress<Transfer>
{
    private string? output;
    private int count;
    public void Report(Transfer transfer)
    {
        if (transfer.File == null) return;
        count++;
        output = transfer.File;
    }

    internal static async Task<int> RunAsync(string tools)
    {
        var json = Environment.GetEnvironmentVariable("BDOWNLOAD_LIVE");
        Environment.SetEnvironmentVariable("BDOWNLOAD_LIVE", null);
        string[] labels = ["Bilibili", "Douyin A", "Douyin B", "Xiaohongshu", "WeChat"];
        if (json is null || JsonSerializer.Deserialize<string[]>(json) is not { Length: 5 } input)
            throw new ArgumentException("Missing live test inputs");
        bool allowResolver = Environment.GetEnvironmentVariable("BDOWNLOAD_TEST_WECHAT_RESOLVER") == "1";
        using var route = new ReportHttp();
        var engine = new DownloadEngine(tools, route);
        var failed = 0;
        for (int i = 0; i < labels.Length; ++i)
        {
            var root = Directory.CreateTempSubdirectory("Bdownload Live ");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var token = timeout.Token;
            var stage = "parse";
            try
            {
                var link = BiliLinks.Parse(input[i]).Single();
                bool valid = i switch
                {
                    0 => new Uri(link).Host == "www.bilibili.com",
                    1 or 2 => BiliLinks.IsDouyin(link),
                    3 => BiliLinks.IsXiaohongshu(link),
                    _ => BiliLinks.IsWeChat(link)
                };
                if (!valid) throw new InvalidDataException("平台不符");
                stage = "download";
                var capture = new LiveChecks();
                var request = new DownloadRequest(link, root.FullName, 0, false, i == 4 && allowResolver);
                await engine.DownloadAsync(request, capture, token);
                stage = "tracks";
                if (capture.count != 1 || capture.output == null ||
                    !DownloadEngine.IsOutputFile(root.FullName, capture.output) ||
                    Directory.GetFiles(root.FullName, "*", SearchOption.AllDirectories).Length != 1)
                    throw new InvalidDataException("成品数量不符");
                var info = await engine.ProbeAsync(capture.output, token);
                if (!info.HasAudio || info.Duration.TotalSeconds < 1 || info.Size == 0)
                    throw new InvalidDataException("音轨或时长异常");
                stage = "decode";
                var start = new ProcessStartInfo(DownloadEngine.ToolPath(tools, "ffmpeg"))
                {
                    UseShellExecute = false, RedirectStandardError = true,
                    ArgumentList = { "-nostdin", "-v", "error", "-xerror", "-i", capture.output,
                                     "-map", "0:v:0", "-map", "0:a:0", "-f", "null", "-" }
                };
                using var decoder = Process.Start(start)!;
                using var cancel = token.Register(() => { try { decoder.Kill(true); } catch (InvalidOperationException) { } });
                await decoder.StandardError.ReadToEndAsync(token);
                await decoder.WaitForExitAsync(token);
                if (decoder.ExitCode != 0) throw new InvalidDataException("解码失败");
                Console.WriteLine($"PASS {labels[i]} {info.Resolution} {info.Duration.TotalSeconds:F2}s {info.Size} bytes, decoded video + audio");
            }
            catch (Exception e)
            {
                failed++;
                // Prevent dynamic media URLs, user IDs, titles and filesystem paths entering Actions logs.
                var error = e is InvalidDataException && !e.Message.Contains('·')
                    ? Regex.Replace(e.Message, @"[^\u4e00-\u9fff0-9。，、 ]", "").Trim() : "";
                if (e.Message.StartsWith("暂不支持此抖音视频服务器", StringComparison.Ordinal))
                    error = Regex.Match(e.Message, @"（([A-Za-z0-9.-]+)）").Groups[1].Value;
                if (e is HttpRequestException http) error = http.StatusCode?.ToString() ?? http.HttpRequestError.ToString();
                Console.WriteLine($"FAIL {labels[i]} at {stage} ({e.GetType().Name}) {error[..Math.Min(90, error.Length)]}");
                if (i == 0 && !token.IsCancellationRequested) await BiliStatusAsync(input[i], token);
            }
            finally { root.Delete(true); }
        }
        Console.WriteLine($"{labels.Length - failed}/{labels.Length} online checks passed");
        return failed == 0 ? 0 : 1;
    }

    private static async Task BiliStatusAsync(string url, CancellationToken token)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36");
        var id = new Uri(BiliLinks.Parse(url).Single()).Segments[^1].Trim('/');
        foreach (var path in new[] { $"https://www.bilibili.com/video/{id}/", $"https://api.bilibili.com/x/web-interface/view?bvid={id}" })
        {
            try
            {
                using var response = await client.GetAsync(path, token);
                var text = await response.Content.ReadAsStringAsync(token);
                var code = Regex.Match(text, "^\\s*\\{\\s*\\\"code\\\"\\s*:\\s*(-?\\d+)").Groups[1].Value;
                Console.WriteLine($"Bilibili {new Uri(path).Host} HTTP {(int)response.StatusCode}, code {code}, public media {text.Contains("__playinfo__")}");
            }
            catch (Exception e) { Console.WriteLine($"Bilibili diagnostic {e.GetType().Name}"); }
        }
    }

    private sealed class ReportHttp : DelegatingHandler
    {
        public ReportHttp() : base(new SocketsHttpHandler
        {
            UseCookies = false, AllowAutoRedirect = false, AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15)
        }) { }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = await base.SendAsync(request, token);
            var host = request.RequestUri!.Host;
            if (host is "xhslink.com" or "www.xiaohongshu.com" or "xiaohongshu.com" or "www.rednote.com")
            {
                var next = response.Headers.Location is { } loc ? new Uri(request.RequestUri, loc) : null;
                var path = next?.AbsolutePath ?? "";
                string page = path.Contains("login") ? "login" : path.Contains("404") ? "not found" :
                    path.Contains("explore") ? "explore" : path.Contains("discovery") ? "discovery" :
                    path.Contains("captcha") ? "captcha" : path.Contains("error") ? "error" : "other";
                Console.WriteLine($"Note page HTTP {(int)response.StatusCode}, redirect {next?.Scheme} {next?.Host} {page}, same note {request.RequestUri.Segments[^1] == next?.Segments[^1]}");
                if (response.IsSuccessStatusCode)
                {
                    await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024);
                    var html = await response.Content.ReadAsStringAsync(token);
                    var flags = new[] { "window.__INITIAL_STATE__", "__NEXT_DATA__", "noteData", "noteDetailMap", "noteId",
                        "video", "originVideoKey", "masterUrl", "hasWatermark", "allowDownload", "drmType", "og:video", "backupUrls",
                        "errorCode", "captcha", "login", "noteDetail", "initialState", "xhslink", "mp4", "xhscdn", "rednotecdn" };
                    Console.WriteLine($"Note HTML size {html.Length} hasID {html.Contains(request.RequestUri.Segments[^1])} flags {string.Join(" ", flags.Where(f => html.Contains(f)))}");
                    var hosts = Regex.Matches(html.Replace("\\u002F", "/").Replace("\\/", "/"), @"https?://([a-z0-9.-]{2,80})/")
                        .Select(m => m.Groups[1].Value).Where(s => s.Contains("video") || s.Contains("cdn") || s.Contains("sns-")).Distinct().Take(15);
                    Console.WriteLine("Note media hosts " + string.Join(", ", hosts));
                    try
                    {
                        var parse = typeof(DownloadEngine).GetMethod("XhsState", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
                        using var data = (JsonDocument)parse.Invoke(null, [html])!;
                        static string Keys(JsonElement obj) => obj.ValueKind == JsonValueKind.Object
                            ? string.Join(",", obj.EnumerateObject().Select(p => p.Name).Where(k => Regex.IsMatch(k, "^[A-Za-z]{1,30}$")).Take(40))
                            : obj.ValueKind.ToString();
                        Console.WriteLine("Note state keys " + Keys(data.RootElement));
                        foreach (var field in new[] { "noteData", "note", "noteDetail" })
                            if (data.RootElement.TryGetProperty(field, out var note))
                                Console.WriteLine($"Note state {field} keys {Keys(note)}");
                    }
                    catch (Exception ex) { Console.WriteLine($"Note parse failed {ex.GetBaseException().GetType().Name}"); }
                }
            }
            return response;
        }
    }
}
