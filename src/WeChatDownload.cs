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
    private const string Channels = "https://channels.weixin.qq.com";
    private const string PreviewApi = Channels + "/finder-preview/api/feed/get_feed_info";
    private const string PublicApi = "https://ynvan.com/api/parse?url=";
    private sealed record ChannelPost(string Author, string Caption, string? MediaUrl);

    private static readonly HttpMessageHandler WeChatTransport = new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(15), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    };

    private async Task DownloadWeChatAsync(DownloadRequest request, IProgress<Transfer> progress,
        CancellationToken token, HttpMessageHandler? handler)
    {
        // No browser profiles or account credentials. Only the short link can leave Tencent,
        // and only for a request explicitly marked for the public resolver.
        using var client = new HttpClient(handler ?? WeChatTransport, disposeHandler: false)
        {
            Timeout = TimeSpan.FromSeconds(45),
            MaxResponseContentBufferSize = 2 * 1024 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Bdownload/1.1");
        string id = request.Link.Split('/')[^1];
        string source = "微信视频号";
        try
        {
            progress.Report(new($"微信视频号 · {id}", "正在读取微信公开预览…"));
            var post = await ReadPreviewAsync(client, id, token);
            string title = string.Join(" · ", new[] { post.Author, post.Caption }.Where(s => s.Length > 0));
            if (title.Length == 0) title = "微信视频号 · " + id;
            var shortTitle = title.Split('#', 2)[0].TrimEnd(' ', '·');
            var path = Path.Combine(request.Folder, "视频号 " + SafeTitle(shortTitle) + " - " + id + ".mp4");
            if (File.Exists(path))
            {
                var existing = await ProbeAsync(path, token);
                progress.Report(new(title, WeChatResult(existing, true), 100, path));
                return;
            }

            var url = post.MediaUrl;
            if (string.IsNullOrEmpty(url))
            {
                progress.Report(new(title, "微信公开预览未提供视频地址"));
                if (!request.AllowPublicResolver)
                    throw new InvalidDataException("微信只提供了预览。若同意分享短链，请勾选“允许视频号第三方解析”后重试。");
                source = "第三方解析服务 ynvan.com";
                progress.Report(new(title, "正在通过 ynvan.com 获取公开视频地址…"));
                url = await PublicMediaAsync(client, request.Link, post, token);
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var media) || media.Scheme != Uri.UriSchemeHttps ||
                !media.IsDefaultPort || media.UserInfo.Length != 0 || media.Host != "finder.video.qq.com")
                throw new InvalidDataException("未获得可信的腾讯视频地址，已停止下载。");

            source = "腾讯视频服务器";
            Directory.CreateDirectory(request.Folder);
            var temp = Path.Combine(request.Folder, $".wx-{Guid.NewGuid():N}.part");
            bool created = false;
            try
            {
                await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
                {
                    created = true;
                    await CopyVideoAsync(client, media, title, file, progress, token);
                }
                progress.Report(new(title, "微信视频号  ·  正在检查 MP4 文件"));
                var info = await ProbeAsync(temp, token);
                token.ThrowIfCancellationRequested();
                File.Move(temp, path, overwrite: false);
                created = false;
                progress.Report(new(title, WeChatResult(info, false), 100, path));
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
        catch (HttpRequestException) { throw new InvalidDataException($"无法连接{source}，请检查网络后重试。"); }
        catch (JsonException) { throw new InvalidDataException($"{source}返回的数据格式异常，请稍后重试。"); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidDataException($"{source}响应超时，请稍后重试。");
        }
    }

    private static string WeChatResult(VideoInfo info, bool existed) =>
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

    private static async Task<ChannelPost> ReadPreviewAsync(HttpClient client, string id, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, PreviewApi)
        {
            Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(
                new { baseReq = new { generalToken = "" }, shortUri = id }))
            {
                Headers = { ContentType = new("application/json") }
            }
        };
        request.Headers.Referrer = new Uri(Channels + "/finder-preview/pages/sph?id=" + id);
        request.Headers.Add("Origin", Channels);
        using var response = await client.SendAsync(request, token);
        if (!response.IsSuccessStatusCode)
            throw new InvalidDataException($"微信视频号预览暂时不可用（HTTP {(int)response.StatusCode}），请稍后重试。");

        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        var data = Field(doc.RootElement, "data");
        var feed = Field(data, "feedInfo");
        var error = Field(data, "errMsg");
        if (Field(doc.RootElement, "errCode").ToString() != "0" ||
            Field(error, "type").ToString() is not ("" or "0") || feed.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("微信未提供可访问的作品，请确认分享链接有效，且作品已公开。");

        string video = Value(Field(feed, "h264VideoInfo"), "videoUrl");
        if (video.Length == 0) video = Value(feed, "videoUrl");
        if (video.Length == 0) video = Value(Field(feed, "h265VideoInfo"), "videoUrl");
        if (video.Length == 0 && Field(feed, "picInfo") is { ValueKind: JsonValueKind.Array } pictures &&
            pictures.GetArrayLength() > 0)
            throw new InvalidDataException("这是图文作品，暂不支持下载为 MP4。");
        return new(CleanText(Value(Field(data, "authorInfo"), "nickname")),
            CleanText(Value(feed, "description")), video);
    }

    private static async Task<string> PublicMediaAsync(HttpClient client, string share, ChannelPost post, CancellationToken token)
    {
        using var response = await client.GetAsync(PublicApi + Uri.EscapeDataString(share), token);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new InvalidDataException("第三方解析请求过于频繁，请稍后重试。");
        if (!response.IsSuccessStatusCode)
            throw new InvalidDataException($"第三方解析服务暂时不可用（HTTP {(int)response.StatusCode}），请稍后重试。");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        var data = Field(doc.RootElement, "data");
        string url = Value(data, "video_url");
        if (Field(doc.RootElement, "code").ToString() != "200" || url.Length == 0)
            throw new InvalidDataException("未获取到可下载的视频，作品可能仅提供封面、受限或解析服务暂不可用。");
        if (Value(data, "source") != "wechat-channels" || Value(data, "page_url") != share ||
            (Value(data, "share_url") is { Length: > 0 } supplied && supplied != share) ||
            (post.Author.Length == 0 && post.Caption.Length == 0) ||
            (post.Author.Length > 0 && CleanText(Value(Field(data, "author"), "name")) != post.Author) ||
            (post.Caption.Length > 0 && CleanText(Value(data, "title")) != post.Caption))
            throw new InvalidDataException("解析结果与微信预览不一致，已停止下载。");
        return url;
    }

    private static async Task CopyVideoAsync(HttpClient client, Uri media, string title, Stream file,
        IProgress<Transfer> progress, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, media);
        request.Headers.Referrer = new Uri(Channels + "/");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.ContentType?.MediaType is not ("video/mp4" or "application/octet-stream" or null))
            throw new InvalidDataException("腾讯视频地址已失效或暂不可用，请点击重试。");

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
                progress.Report(new(title, "微信视频号  ·  " + detail, percent));
                reported = watch.ElapsedMilliseconds;
            }
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            received = await stream.ReadAsync(buffer.AsMemory(), timeout.Token);
        }
        if (size.HasValue && downloaded != size) throw new InvalidDataException("视频传输不完整，请重试。");
    }
}
