using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Bdownload;

// Use the same parser, output mode and engine as the app. Never print the
// requested IDs, media paths, transfer details or external process messages.
internal sealed class BiliLiveChecks(string label) : IProgress<Transfer>
{
    private string stage = "metadata";
    private string? file;
    private int outputs;

    public void Report(Transfer transfer)
    {
        if (transfer.File != null)
        {
            outputs++;
            file = transfer.File;
        }
        else if (transfer.Detail.Contains("WebKit")) Step("HTTP 412 · public WebKit player");
        else if (transfer.Detail.Contains("正在合并")) Step("merge");
        else if (stage != "merge" && transfer.Percent.HasValue) Step("transfer");
    }

    private void Step(string name)
    {
        if (name == stage) return;
        stage = name;
        Console.WriteLine($"{label} {stage}");
    }

    internal static async Task<int> RunAsync(string tools)
    {
        const string variable = "BDOWNLOAD_BILI_LIVE";
        const string minimumVariable = "BDOWNLOAD_BILI_MIN_HEIGHT";
        var input = Environment.GetEnvironmentVariable(variable) ?? "";
        var threshold = Environment.GetEnvironmentVariable(minimumVariable);
        Environment.SetEnvironmentVariable(variable, null);
        Environment.SetEnvironmentVariable(minimumVariable, null);
        int minimum = 0;
        if (!string.IsNullOrEmpty(threshold) &&
            (!int.TryParse(threshold, NumberStyles.None, CultureInfo.InvariantCulture, out minimum) || minimum < 1))
        {
            Console.Error.WriteLine($"Set {minimumVariable} to a positive pixel count or leave it unset.");
            return 2;
        }
        var ids = input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
        if (ids.Length == 0 || ids.Any(id => !Regex.IsMatch(id, @"\ABV[A-Za-z0-9]{10}\z")))
        {
            Console.Error.WriteLine($"Set {variable} to one or more whitespace-separated public BV IDs.");
            return 2;
        }

        var engine = new DownloadEngine(tools);
        int[] qualities = minimum > 0 ? [0, 1080] : [0];
        int total = ids.Length * qualities.Length;
        int passed = 0;
        for (int i = 0; i < ids.Length; i++)
        {
            foreach (var quality in qualities)
            {
                var mode = quality == 0 ? "best" : $"{quality}p";
                var check = new BiliLiveChecks($"Bilibili #{i + 1} ({RuntimeInformation.ProcessArchitecture}, {mode})");
                if (await check.CheckAsync(engine, tools, ids[i], quality, minimum)) passed++;
            }
        }
        Console.WriteLine($"{passed}/{total} Bilibili live downloads passed");
        return passed == total ? 0 : 1;
    }

    private async Task<bool> CheckAsync(DownloadEngine engine, string tools, string id, int quality, int minimum)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var token = timeout.Token;
            var link = BiliLinks.Parse(id).Single();
            var dir = Directory.CreateTempSubdirectory("Bdownload Bili ");
            VideoInfo info;
            try
            {
                Console.WriteLine($"{label} {stage}");
                await engine.DownloadAsync(new DownloadRequest(link, dir.FullName, quality, false), this, token);
                Step("output");
                if (outputs != 1 || file == null || !DownloadEngine.IsOutputFile(dir.FullName, file) ||
                    Directory.EnumerateFiles(dir.FullName, "*", SearchOption.AllDirectories).Count() != 1)
                    throw new InvalidDataException();

                Step("ffprobe");
                info = await engine.ProbeAsync(file, token);
                var dimensions = Regex.Match(info.Resolution, @"\A([1-9][0-9]*) × ([1-9][0-9]*)\z");
                if (!info.HasAudio || info.Duration <= TimeSpan.Zero || info.Size <= 0 ||
                    !dimensions.Success || !int.TryParse(dimensions.Groups[1].Value, out int width) ||
                    !int.TryParse(dimensions.Groups[2].Value, out int height))
                    throw new InvalidDataException();
                Step("decode");
                await DecodeAsync(tools, file, token);
                // The shorter edge identifies the resolution tier for both landscape and portrait.
                if (Math.Min(width, height) < minimum)
                {
                    Console.WriteLine($"FAIL {label} decoded {info.Resolution}, expected short edge >= {minimum}px");
                    return false;
                }
            }
            finally { dir.Delete(true); }

            Console.WriteLine($"PASS {label} {info.Resolution} {info.Duration.TotalSeconds:F2}s {info.Size} bytes, decoded video + audio");
            return true;
        }
        catch (Exception e)
        {
            string reason = e switch
            {
                OperationCanceledException => "timeout",
                HttpRequestException { StatusCode: { } code } => $"HTTP {(int)code}",
                _ when e.Message.Contains("系统 WebKit") => "WebKit unavailable",
                _ when e.Message.Contains("公开播放版本") => "unavailable player",
                _ when e.Message.Contains("公开音视频") => "invalid metadata",
                _ when e.Message.Contains("拒绝了请求") => "transfer denied",
                _ when e.Message.Contains("所需的音视频轨道") => "format unavailable",
                _ when e.Message.Contains("HTTP 412") => "HTTP 412",
                _ => e.GetType().Name
            };
            Console.WriteLine($"FAIL {label} at {stage} ({reason})");
            return false;
        }
    }

    private static async Task DecodeAsync(string tools, string path, CancellationToken token)
    {
        var start = new ProcessStartInfo(DownloadEngine.ToolPath(tools, "ffmpeg"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            ArgumentList = { "-nostdin", "-v", "error", "-xerror", "-abort_on", "empty_output+empty_output_stream",
                "-i", path, "-map", "0:v:0", "-map", "0:a:0", "-f", "null", "-" }
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException();
        using var cancel = token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        });
        await process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        await process.WaitForExitAsync();
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidDataException();
    }
}
