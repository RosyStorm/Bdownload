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
        var engine = new DownloadEngine(tools);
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
                if (e.Message.Contains("HTTP 412")) error = "HTTP 412";
                if (e is HttpRequestException http) error = http.StatusCode?.ToString() ?? http.HttpRequestError.ToString();
                Console.WriteLine($"FAIL {labels[i]} at {stage} ({e.GetType().Name}) {error[..Math.Min(90, error.Length)]}");
            }
            finally { root.Delete(true); }
        }
        Console.WriteLine($"{labels.Length - failed}/{labels.Length} online checks passed");
        return failed == 0 ? 0 : 1;
    }
}
