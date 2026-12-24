using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bdownload;

internal sealed partial class DownloadEngine
{
    private static readonly HttpMessageHandler DirectTransport = new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(15), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    };

    private async Task<bool> ReportExistingAsync(string path, string title, IProgress<Transfer> progress,
        CancellationToken token, double expectedSeconds = 0)
    {
        if (!File.Exists(path)) return false;
        var info = await ProbeAsync(path, token);
        CheckDuration(info, expectedSeconds);
        progress.Report(new(title, DirectResult(info, true), 100, path));
        return true;
    }

    private static void CheckDuration(VideoInfo info, double expectedSeconds)
    {
        if (expectedSeconds > 0 && info.Duration.TotalSeconds < expectedSeconds * .95 - 1)
            throw new InvalidDataException("视频时长明显短于原片，请检查已有文件或重试。");
    }

    private static bool IsVideoResponse(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.OK &&
        response.Content.Headers.ContentType?.MediaType is "video/mp4" or "application/octet-stream" or null;

    private async Task SaveDirectAsync(HttpResponseMessage response, string path, string title, string platform,
        IProgress<Transfer> progress, CancellationToken token, double expectedSeconds = 0)
    {
        if (!IsVideoResponse(response))
            throw new InvalidDataException($"{platform}视频地址已失效或暂不可用，请点击重试。");

        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, $".bd-{Guid.NewGuid():N}.part");
        bool created = false;
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
            {
                created = true;
                await CopyVideoAsync(response, title, platform, file, progress, token);
            }
            progress.Report(new(title, platform + "  ·  正在检查 MP4 文件"));
            var info = await ProbeAsync(temp, token);
            CheckDuration(info, expectedSeconds);
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: false);
            created = false;
            progress.Report(new(title, DirectResult(info, false), 100, path));
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static string DirectResult(VideoInfo info, bool existed) =>
        (existed ? "文件已存在" : "已保存") + "  ·  " + info.Resolution + "  ·  " + Bytes(info.Size) +
        (info.HasAudio ? "" : "  ·  无音轨");

    private static string SafeTitle(string text)
    {
        var name = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (name.Length >= 68) break;
            if (rune.IsAscii && (char.IsControl((char)rune.Value) || "<>:\"/\\|?*".Contains((char)rune.Value)))
                name.Append('_');
            else if (Rune.GetUnicodeCategory(rune) != System.Globalization.UnicodeCategory.Format)
                name.Append(rune);
        }
        return name.ToString().Trim(' ', '.');
    }

    private static JsonElement Field(JsonElement data, string key) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(key, out var value) ? value : default;

    private static string Value(JsonElement data, string key)
    {
        var field = Field(data, key);
        return field.ValueKind == JsonValueKind.String ? field.GetString()!.Trim() : "";
    }

    private static string CleanText(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    private static async Task CopyVideoAsync(HttpResponseMessage response, string title, string platform, Stream file,
        IProgress<Transfer> progress, CancellationToken token)
    {
        long? size = response.Content.Headers.ContentLength;
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        var buffer = new byte[131072];
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var received = await stream.ReadAtLeastAsync(buffer.AsMemory(), 12, false, timeout.Token);
        if (received < 12 || !buffer.AsSpan(4, 4).SequenceEqual("ftyp"u8))
            throw new InvalidDataException("视频服务器未返回有效的 MP4，已停止保存。");

        var watch = Stopwatch.StartNew();
        long downloaded = 0, reported = -500;
        while (received > 0)
        {
            await file.WriteAsync(buffer.AsMemory(0, received), token);
            downloaded += received;
            if (watch.ElapsedMilliseconds - reported >= 250 || downloaded == size)
            {
                double? percent = size > 0 ? Math.Min(100, downloaded * 100d / size.Value) : null;
                var detail = percent.HasValue ? $"{percent:0.0}%  /  {Bytes(size!.Value)}" : Bytes(downloaded);
                if (watch.Elapsed.TotalSeconds >= .5) detail += "  ·  " + Bytes(downloaded / watch.Elapsed.TotalSeconds) + "/s";
                progress.Report(new(title, platform + "  ·  " + detail, percent));
                reported = watch.ElapsedMilliseconds;
            }
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            received = await stream.ReadAsync(buffer.AsMemory(), timeout.Token);
        }
        if (size.HasValue && downloaded != size) throw new InvalidDataException("视频传输不完整，请重试。");
    }
}
