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
    private sealed class RefreshDouyinRoute : Exception { }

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
            string id = await DouyinIdAsync(client, request.Link, progress, token);
            var page = new Uri($"https://www.iesdouyin.com/share/video/{id}/");
            using var response = await DouyinGetAsync(client, page, "分享页", progress, token,
                completion: HttpCompletionOption.ResponseContentRead);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new InvalidDataException("抖音分享页暂时不可用，请确认作品可公开播放。");

            bool clean = request.NoWatermark;
            var post = ParseDouyinPost(await response.Content.ReadAsStringAsync(token), id, clean);
            var title = clean ? "【无水印】" + post.Title : post.Title;
            progress.Report(new(title, "抖音  ·  正在连接视频服务器…"));
            string shortTitle = post.Title.Split('#', 2)[0].TrimEnd(' ', '·');
            var prefix = clean ? "抖音（无水印）" : "抖音";
            var path = Path.Combine(request.Folder, $"{prefix} {SafeTitle(shortTitle)} - {id}.mp4");
            if (await ReportExistingAsync(path, title, progress, token, request.Mode, post.Seconds)) return;

            // A player can assign a dead CDN node. Ask that same public player for
            // a new route once, without modifying the signed CDN address.
            try
            {
                await DownloadMediaAsync(canRefresh: PublicDouyinPlayer(post.Media) != null);
            }
            catch (RefreshDouyinRoute)
            {
                progress.Report(new("", "抖音视频服务器连接异常，正在重新获取播放地址…"));
                await DownloadMediaAsync(canRefresh: false);
            }

            async Task DownloadMediaAsync(bool canRefresh)
            {
                var uri = post.Media;
                for (int hop = 0; hop < 5; hop++)
                {
                    if (!ValidDouyinMedia(uri, redirected: hop > 0))
                        throw new InvalidDataException($"暂不支持此抖音视频服务器（{uri.Host}），请稍后重试。");
                    if (clean && (uri.AbsolutePath.Split('/').Contains("playwm", StringComparer.OrdinalIgnoreCase) ||
                        uri.Query.TrimStart('?').Split('&').Any(s => s.StartsWith("logo_name=", StringComparison.OrdinalIgnoreCase))))
                        throw new InvalidDataException(NoCleanStream);
                    using var video = await DouyinGetAsync(client, uri, "视频服务器", progress, token, page,
                        canRefresh: canRefresh && hop > 0);
                    if (RedirectTarget(video, uri) is { } redirect)
                    {
                        uri = redirect;
                        continue;
                    }
                    if (clean && !IsVideoResponse(video))
                        throw new InvalidDataException(NoCleanStream);
                    await SaveDirectAsync(video, path, title, "抖音", progress, token, request.Mode, post.Seconds);
                    return;
                }
                throw new InvalidDataException("抖音视频地址跳转次数过多，请稍后重试。");
            }
        }
        catch (Exception e) when (e is HttpRequestException or HttpIOException)
        {
            throw new InvalidDataException("抖音视频传输中断，请点击重试。");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidDataException("抖音响应超时，请稍后重试。");
        }
        catch (JsonException) { throw new InvalidDataException("抖音分享页数据异常，未能读取视频。"); }
    }

    // Retry only the failed GET. The share page is buffered within its size limit;
    // once a video starts streaming, never restart or append to it implicitly.
    private static async Task<HttpResponseMessage> DouyinGetAsync(HttpClient client, Uri uri, string stage,
        IProgress<Transfer> progress, CancellationToken token, Uri? referer = null,
        HttpCompletionOption completion = HttpCompletionOption.ResponseHeadersRead, bool canRefresh = false)
    {
        int retries = canRefresh ? 1 : 2;
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            string reason;
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Referrer = referer;
            try
            {
                var response = await client.SendAsync(request, completion, token);
                if (response.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout or HttpStatusCode.TooManyRequests))
                    return response;

                reason = $"暂时不可用（HTTP {(int)response.StatusCode}）";
                bool wait = response.StatusCode == HttpStatusCode.TooManyRequests || response.Headers.Contains("Retry-After");
                response.Dispose();
                if (wait) throw new InvalidDataException($"抖音{stage}{reason}，请稍后重试。");
            }
            catch (HttpRequestException e)
            {
                token.ThrowIfCancellationRequested();
                // A dropped TLS handshake can be transient. Certificate failures must fail closed.
                reason = e.HttpRequestError switch
                {
                    HttpRequestError.SecureConnectionError when e.InnerException is IOException &&
                        e.GetBaseException() is not System.Security.Authentication.AuthenticationException => "安全连接中断",
                    HttpRequestError.SecureConnectionError =>
                        throw new InvalidDataException($"抖音{stage}安全连接失败，请检查系统时间和证书。"),
                    HttpRequestError.NameResolutionError => "域名解析失败",
                    HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded => "连接中断",
                    HttpRequestError.ConfigurationLimitExceeded =>
                        throw new InvalidDataException($"抖音{stage}返回的数据过大，已停止读取。"),
                    _ => throw new InvalidDataException($"抖音{stage}请求失败，请稍后重试。")
                };
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                reason = "响应超时";
            }

            if (canRefresh && attempt == retries) throw new RefreshDouyinRoute();
            if (attempt == retries)
                throw new InvalidDataException($"抖音{stage}{reason}，已重试 {retries} 次，请稍后再试。");
            progress.Report(new("", $"抖音{stage}{reason}，正在重试（{attempt + 1}/{retries}）…"));
            await Task.Delay(attempt == 0 ? 500 : 1500, token);
        }
    }

    private static bool PlainHttps(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    // The official player may use a dynamic bdcgslb node or the overseas
    // routing endpoint. Neither is accepted as a starting URL from a page.
    private static bool ValidDouyinMedia(Uri uri, bool redirected = false) => PlainHttps(uri) &&
        (uri.Host is "aweme.snssdk.com" or "www.iesdouyin.com" or "www.douyin.com" ||
            uri.Host.EndsWith(".douyinvod.com", StringComparison.OrdinalIgnoreCase) ||
            (redirected && (uri.Host.EndsWith(".bdcgslb.com", StringComparison.OrdinalIgnoreCase) ||
                uri.Host == "v5-dy-ov-experiment.zjcdn.com")));

    private static Uri? RedirectTarget(HttpResponseMessage response, Uri source)
    {
        if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return null;
        if (response.Headers.Location is { } location && Uri.TryCreate(source, location, out var target)
            && PlainHttps(target)) return target;
        throw new InvalidDataException("抖音链接跳转地址无效，请使用完整的视频链接。");
    }

    private static async Task<string> DouyinIdAsync(HttpClient client, string url, IProgress<Transfer> progress,
        CancellationToken token)
    {
        for (int i = 0; i < 4; i++)
        {
            var uri = new Uri(url);
            if (uri.Host == "www.douyin.com") return uri.Segments[^1];
            if (uri.Host != "v.douyin.com") break;
            using var response = await DouyinGetAsync(client, uri, "短链", progress, token);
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
