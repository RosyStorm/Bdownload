using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Bdownload;

internal sealed partial class DownloadEngine
{
    private const string MobileAgent = "Mozilla/5.0 (Linux; Android 14; Mobile) AppleWebKit/537.36 " +
        "(KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36";
    private const string NoCleanStream = "这条作品暂时无法下载无水印版。可取消勾选后重新添加链接，保存分享版。";
    private sealed record DouyinPost(string Title, Uri Media, double Seconds);

    private async Task DownloadDouyinAsync(DownloadRequest request, IProgress<Transfer> progress,
        CancellationToken token, HttpMessageHandler? handler)
    {
        using var client = new HttpClient(handler ?? DirectTransport, disposeHandler: false)
        {
            MaxResponseContentBufferSize = 4 * 1024 * 1024,
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(MobileAgent);
        try
        {
            progress.Report(new("", "抖音  ·  正在读取公开分享页…"));
            string id = await DouyinIdAsync(client, request.Link, token);
            var page = new Uri($"https://www.iesdouyin.com/share/video/{id}/");
            using var response = await client.GetAsync(page, token);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new InvalidDataException("抖音分享页暂时不可用，请确认作品可公开播放。");

            bool clean = request.DouyinNoWatermark;
            var post = ParseDouyinPost(await response.Content.ReadAsStringAsync(token), id, clean);
            var title = clean ? "【无水印】" + post.Title : post.Title;
            progress.Report(new(title, "抖音  ·  正在连接视频服务器…"));
            string shortTitle = post.Title.Split('#', 2)[0].TrimEnd(' ', '·');
            var prefix = clean ? "抖音（无水印）" : "抖音";
            var path = Path.Combine(request.Folder, $"{prefix} {SafeTitle(shortTitle)} - {id}.mp4");
            if (await ReportExistingAsync(path, title, progress, token, post.Seconds)) return;

            var uri = post.Media;
            for (int hop = 0; hop < 5; hop++)
            {
                if (!ValidDouyinMedia(uri, redirected: hop > 0))
                    throw new InvalidDataException($"暂不支持此抖音视频服务器（{uri.Host}），请稍后重试。");
                if (clean && (uri.AbsolutePath.Split('/').Contains("playwm", StringComparer.OrdinalIgnoreCase) ||
                    uri.Query.TrimStart('?').Split('&').Any(s => s.StartsWith("logo_name=", StringComparison.OrdinalIgnoreCase))))
                    throw new InvalidDataException(NoCleanStream);
                using var message = new HttpRequestMessage(HttpMethod.Get, uri) { Headers = { Referrer = page } };
                using var video = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token);
                if (RedirectTarget(video, uri) is { } redirect)
                {
                    uri = redirect;
                    continue;
                }
                if (clean && !IsVideoResponse(video))
                    throw new InvalidDataException(NoCleanStream);
                await SaveDirectAsync(video, path, title, "抖音", progress, token, post.Seconds);
                return;
            }
            throw new InvalidDataException("抖音视频地址跳转次数过多，请稍后重试。");
        }
        catch (HttpRequestException) { throw new InvalidDataException("无法连接抖音，请检查网络或稍后重试。"); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidDataException("抖音响应超时，请稍后重试。");
        }
        catch (JsonException) { throw new InvalidDataException("抖音分享页数据异常，未能读取视频。"); }
    }

    private static bool PlainHttps(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    // The official player sometimes routes a share via a dynamic bdcgslb node.
    // Accept that domain only after a trusted playback URL issued a redirect.
    private static bool ValidDouyinMedia(Uri uri, bool redirected = false) => PlainHttps(uri) &&
        (uri.Host is "aweme.snssdk.com" or "www.iesdouyin.com" or "www.douyin.com" ||
            uri.Host.EndsWith(".douyinvod.com", StringComparison.OrdinalIgnoreCase) ||
            (redirected && uri.Host.EndsWith(".bdcgslb.com", StringComparison.OrdinalIgnoreCase)));

    private static Uri? RedirectTarget(HttpResponseMessage response, Uri source)
    {
        if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return null;
        if (response.Headers.Location is { } location && Uri.TryCreate(source, location, out var target)
            && PlainHttps(target)) return target;
        throw new InvalidDataException("抖音链接跳转地址无效，请使用完整的视频链接。");
    }

    private static async Task<string> DouyinIdAsync(HttpClient client, string url, CancellationToken token)
    {
        for (int i = 0; i < 4; i++)
        {
            var uri = new Uri(url);
            if (uri.Host == "www.douyin.com") return uri.Segments[^1];
            if (uri.Host != "v.douyin.com") break;
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
            var target = RedirectTarget(response, uri);
            if (target == null || target.Host is not ("www.douyin.com" or "douyin.com" or "v.douyin.com"
                or "www.iesdouyin.com" or "m.douyin.com" or "iesdouyin.com")) break;
            try
            {
                var links = BiliLinks.Parse(target.AbsoluteUri);
                if (links.Count != 1 || !BiliLinks.IsDouyin(links[0])) break;
                url = links[0];
            }
            catch (FormatException) { break; }
        }
        throw new InvalidDataException("短链未跳转到公开抖音视频，请复制网页中的完整视频链接。");
    }

    // Use only the video's public player parameters. Never rewrite signed CDN
    // URLs, forward unknown parameters or guess a video ID from the post ID.
    private static Uri? PublicDouyinPlayer(Uri share)
    {
        if (share.Host != "aweme.snssdk.com" || share.Fragment.Length != 0 ||
            share.AbsolutePath is not ("/aweme/v1/playwm/" or "/aweme/v1/play/")) return null;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var player = new List<string>();
        foreach (var field in share.Query.TrimStart('?').Split('&'))
        {
            var pair = field.Split('=', 2);
            if (pair.Length != 2 || pair[0] is not ("video_id" or "ratio" or "line" or "logo_name") ||
                !seen.Add(pair[0]) || pair[1].Length is 0 or > 256 ||
                !pair[1].All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) return null;
            if (pair[0] != "logo_name") player.Add(field);
        }
        return seen.Contains("video_id")
            ? new Uri("https://aweme.snssdk.com/aweme/v1/play/?" + string.Join('&', player))
            : null;
    }

    private static DouyinPost ParseDouyinPost(string html, string id, bool clean)
    {
        const string marker = "window._ROUTER_DATA";
        const string missing = "抖音未提供可下载的视频，请确认链接有效、作品公开且无需登录。";
        int start = html.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) throw new InvalidDataException(missing);
        int end = html.IndexOf("</script", start, StringComparison.OrdinalIgnoreCase);
        if (end < 0) throw new InvalidDataException(missing);
        var assignment = html[(start + marker.Length)..end].Trim();
        if (!assignment.StartsWith('=')) throw new InvalidDataException(missing);
        using var document = JsonDocument.Parse(assignment[1..].Trim().TrimEnd(';'));
        var loader = Field(document.RootElement, "loaderData");
        if (loader.ValueKind != JsonValueKind.Object) throw new InvalidDataException(missing);
        foreach (var page in loader.EnumerateObject())
        {
            var info = Field(page.Value, "videoInfoRes");
            var items = Field(info, "item_list");
            if (Field(info, "status_code").ToString() is not ("" or "0") || items.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var item in items.EnumerateArray())
            {
                if (Field(item, "aweme_id").ToString() != id) continue;
                if (Field(item, "images") is { ValueKind: JsonValueKind.Array } images && images.GetArrayLength() > 0)
                    throw new InvalidDataException("此抖音作品为图集，暂不支持保存为 MP4。");
                if (Disabled(Field(item, "allow_download")) ||
                    Disabled(Field(Field(item, "aweme_control"), "can_download")) ||
                    Disabled(Field(Field(item, "video_control"), "allow_download")) ||
                    Field(Field(item, "status"), "is_private").ValueKind == JsonValueKind.True)
                    throw new InvalidDataException("该作品未开放下载。");
                var video = Field(item, "video");
                var urls = Field(Field(video, "play_addr"), "url_list");
                if (urls.ValueKind != JsonValueKind.Array) throw new InvalidDataException(missing);
                var author = Value(Field(item, "author"), "nickname");
                var caption = Value(item, "desc");
                var title = CleanText(string.Join(" · ", new[] { author, caption }.Where(s => s.Length > 0)));
                if (title.Length == 0) title = "抖音 · " + id;
                foreach (var link in urls.EnumerateArray())
                {
                    if (link.ValueKind != JsonValueKind.String ||
                        !Uri.TryCreate(link.GetString(), UriKind.Absolute, out var media) || !ValidDouyinMedia(media))
                        continue;
                    var source = clean ? PublicDouyinPlayer(media) : media;
                    if (source != null) return new(title, source, Number(Field(video, "duration").ToString()) / 1000);
                }
                throw new InvalidDataException(clean ? NoCleanStream : missing);
            }
        }
        throw new InvalidDataException(missing);

        static bool Disabled(JsonElement value) => value.ValueKind == JsonValueKind.False ||
            value.ToString() is "0" or "false";
    }
}
