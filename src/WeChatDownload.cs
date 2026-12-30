using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Bdownload;

internal sealed partial class DownloadEngine
{
    private const string Channels = "https://channels.weixin.qq.com";
    private const string PreviewApi = Channels + "/finder-preview/api/feed/get_feed_info";
    private const string PublicApi = "https://ynvan.com/api/parse?url=";
    private sealed record ChannelPost(string Author, string Caption, string? MediaUrl);

    private async Task DownloadWeChatAsync(DownloadRequest request, IProgress<Transfer> progress,
        CancellationToken token, HttpMessageHandler? handler)
    {
        // No browser profiles or account credentials. Only the short link can leave Tencent,
        // and only for a request explicitly marked for the public resolver.
        using var client = new HttpClient(handler ?? DirectTransport, disposeHandler: false)
        {
            Timeout = TimeSpan.FromSeconds(45),
            MaxResponseContentBufferSize = 2 * 1024 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Bdownload/1.5");
        string id = request.Link.Split('/')[^1];
        string source = "微信视频号";
        try
        {
            progress.Report(new($"微信视频号 · {id}", "正在读取微信公开预览…"));
            var post = await ReadPreviewAsync(client, id, request.NoWatermark, token);
            string title = string.Join(" · ", new[] { post.Author, post.Caption }.Where(s => s.Length > 0));
            if (title.Length == 0) title = "微信视频号 · " + id;
            var shortTitle = title.Split('#', 2)[0].TrimEnd(' ', '·');
            string prefix = request.NoWatermark ? "视频号（播放版） " : "视频号 ";
            if (request.NoWatermark) title = "【播放版】" + title;
            var path = Path.Combine(request.Folder, prefix + SafeTitle(shortTitle) + " - " + id + ".mp4");
            if (await ReportExistingAsync(path, title, progress, token, request.Mode)) return;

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
            using var message = new HttpRequestMessage(HttpMethod.Get, media) { Headers = { Referrer = new Uri(Channels + "/") } };
            using var result = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token);
            await SaveDirectAsync(result, path, title, "微信视频号", progress, token, request.Mode);
        }
        catch (HttpRequestException) { throw new InvalidDataException($"无法连接{source}，请检查网络后重试。"); }
        catch (JsonException) { throw new InvalidDataException($"{source}返回的数据格式异常，请稍后重试。"); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidDataException($"{source}响应超时，请稍后重试。");
        }
    }

    private static async Task<ChannelPost> ReadPreviewAsync(HttpClient client, string id, bool preferClean, CancellationToken token)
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

        // Do not edit expiring media URLs. Prefer a feed's original playback
        // URL and streams explicitly marked clean over watermarked renditions.
        var h264 = Field(feed, "h264VideoInfo");
        var h265 = Field(feed, "h265VideoInfo");
        var sources = preferClean ? new[] { feed, h264, h265 } : new[] { h264, feed, h265 };
        if (preferClean)
            sources = sources.OrderBy(s => Field(s, "hasWatermark").ToString().ToLowerInvariant() switch
            {
                "false" or "0" => 0, "true" or "1" => 2, _ => 1
            }).ToArray();
        string video = sources.Select(s => Value(s, "videoUrl")).FirstOrDefault(s => s.Length > 0) ?? "";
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

}
