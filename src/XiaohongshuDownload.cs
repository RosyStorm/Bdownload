using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bdownload;

internal sealed partial class DownloadEngine
{
    private const string XhsUnavailable = "小红书未提供公开的视频笔记。请在浏览器中确认可直接播放，再复制完整分享链接。";
    private sealed record XhsSource(Uri Url, double Seconds, bool Original = false);
    private sealed record XhsNote(string Title, List<XhsSource> Sources);

    private async Task DownloadXiaohongshuAsync(DownloadRequest request, IProgress<Transfer> progress,
        CancellationToken token, HttpMessageHandler? handler)
    {
        using var client = new HttpClient(handler ?? DirectTransport, disposeHandler: false)
        {
            Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = 8 * 1024 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) " +
            "AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        try
        {
            progress.Report(new("", "小红书  ·  正在读取公开视频笔记…"));
            var (id, html, redNote) = await XhsPageAsync(client, request.Link, token);
            var note = ReadXhsNote(html, id, request.NoWatermark, redNote);
            var name = SafeTitle(note.Title.Split('#', 2)[0].TrimEnd(' ', '·'));
            foreach (var source in note.Sources)
            {
                var variant = !request.NoWatermark ? "" : source.Original ? "原片" : "播放版";
                var title = variant.Length == 0 ? note.Title : $"【{variant}】{note.Title}";
                var prefix = variant.Length == 0 ? "小红书" : $"小红书（{variant}）";
                var path = Path.Combine(request.Folder, $"{prefix} {name} - {id}.mp4");
                if (await ReportExistingAsync(path, title, progress, token, request.Mode, source.Seconds)) return;

                progress.Report(new(title, "小红书  ·  正在连接视频服务器…"));
                using var media = await XhsVideoAsync(client, source.Url, redNote, token);
                if (media == null) continue;
                await SaveDirectAsync(media, path, title, "小红书", progress, token, request.Mode, source.Seconds);
                return;
            }
            throw new InvalidDataException("小红书视频地址已失效或暂不可用，请重新复制分享链接。");
        }
        catch (HttpRequestException) { throw new InvalidDataException("无法连接小红书，请检查网络后重试。"); }
        catch (JsonException) { throw new InvalidDataException(XhsUnavailable); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidDataException("小红书响应超时，请稍后重试。");
        }
    }

    private static async Task<(string Id, string Html, bool RedNote)> XhsPageAsync(HttpClient client, string link, CancellationToken token)
    {
        var uri = new Uri(link);
        string? id = null;
        for (int hop = 0; hop < 5; hop++)
        {
            // Retain the official redirect URL, including the original public share parameters.
            // Validate its normalized note ID before each request. Never follow login or error pages.
            if (!PlainHttps(uri)) throw new InvalidDataException(XhsUnavailable);
            // Some regions redirect an already identified note to RedNote.
            // Reuse the original path/token validator, but request the unmodified
            // official redirect and never accept a different note or a login page.
            var identity = id != null && uri.Host == "www.rednote.com"
                ? new UriBuilder(uri) { Host = "www.xiaohongshu.com" }.Uri : uri;
            if (BiliLinks.ParseXiaohongshu(identity.AbsoluteUri) is not { } canonical)
                throw new InvalidDataException(XhsUnavailable);
            if (uri.Host != "xhslink.com")
            {
                var next = new Uri(canonical).Segments[^1];
                if (id != null && id != next) throw new InvalidDataException(XhsUnavailable);
                id = next;
            }
            else if (id != null) throw new InvalidDataException(XhsUnavailable);

            using var response = await client.GetAsync(uri, token);
            if (response.StatusCode == HttpStatusCode.OK && id != null)
                return (id, await response.Content.ReadAsStringAsync(token), uri.Host == "www.rednote.com");
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                response.Headers.Location is not { } location || !Uri.TryCreate(uri, location, out var redirect))
                throw new InvalidDataException(XhsUnavailable);
            uri = redirect;
        }
        throw new InvalidDataException("小红书链接跳转次数过多，请复制完整笔记链接。");
    }

    // RedNote's public MP4 streams use numbered SNS hosts and a fallback.
    // Permit those only after a validated same-note redirect to its page.
    private static bool XhsCdn(Uri uri, bool redNote) => PlainHttps(uri) &&
        (uri.Host.EndsWith(".xhscdn.com", StringComparison.OrdinalIgnoreCase) ||
         (redNote && Regex.IsMatch(uri.Host, @"\Asns-(?:v[0-9]{1,3}|video-default)\.rednotecdn\.com\z")));

    private static async Task<HttpResponseMessage?> XhsVideoAsync(HttpClient client, Uri uri, bool redNote, CancellationToken token)
    {
        for (int hop = 0; hop < 4; hop++)
        {
            if (!XhsCdn(uri, redNote)) throw new InvalidDataException("小红书视频跳转到了未支持的服务器，已停止下载。");
            // A CDN request must never include the note's share token in its referrer.
            using var request = new HttpRequestMessage(HttpMethod.Get, uri)
                { Headers = { Referrer = new Uri(redNote ? "https://www.rednote.com/" : "https://www.xiaohongshu.com/") } };
            HttpResponseMessage response;
            try { response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token); }
            catch (HttpRequestException) when (!token.IsCancellationRequested) { return null; }
            if (IsVideoResponse(response)) return response;
            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                    response.Headers.Location is not { } location || !Uri.TryCreate(uri, location, out var next))
                    return null;
                uri = next;
            }
        }
        return null;
    }

    private static XhsNote ReadXhsNote(string html, string id, bool preferClean, bool redNote)
    {
        using var state = XhsState(html);
        var map = Field(Field(state.RootElement, "note"), "noteDetailMap");
        var note = Field(Field(map, id), "note");
        if (note.ValueKind != JsonValueKind.Object)
            note = Field(Field(Field(state.RootElement, "noteData"), "data"), "noteData");
        var noteId = Value(note, "noteId");
        if (noteId.Length == 0) noteId = Value(note, "id");
        if (!id.Equals(noteId, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(XhsUnavailable);
        if (Value(note, "type") == "normal")
            throw new InvalidDataException("这篇小红书笔记为图文，暂不支持保存为 MP4。");
        var video = Field(note, "video");
        var media = Field(video, "media");
        var consumer = Field(video, "consumer");
        if (Value(note, "type") != "video" || video.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(XhsUnavailable);
        if (Field(note, "isPrivate").ToString() is "True" or "true" or "1" ||
            new[] { note, video, consumer }.Any(e => Field(e, "allowDownload").ToString() is "False" or "false" or "0") ||
            Field(Field(media, "video"), "drmType").ToString() is not ("" or "0"))
            throw new InvalidDataException("这篇小红书笔记未开放下载。");

        var caption = Value(note, "title");
        if (caption.Length == 0) caption = Value(note, "desc");
        var title = CleanText(string.Join(" · ", new[] { Value(Field(note, "user"), "nickname"), caption }
            .Where(s => s.Length > 0)));
        if (title.Length == 0) title = "视频笔记";

        var candidates = new List<XhsSource>();
        var streams = Field(media, "stream");
        double seconds = Number(Field(Field(media, "video"), "duration").ToString());
        var origin = Value(consumer, "originVideoKey");
        // Only use a published original key, never derive one by altering a signed media URL.
        if (preferClean && origin.Length is > 0 and <= 512 &&
            origin.Split('/').All(s => s is not ("" or "." or "..") &&
                s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')))
            candidates.Add(new(new Uri("https://sns-video-bd.xhscdn.com/" + origin), seconds, true));

        if (streams.ValueKind == JsonValueKind.Object)
        {
            var tracks = streams.EnumerateObject().Where(g => g.Value.ValueKind == JsonValueKind.Array)
                .SelectMany(g => g.Value.EnumerateArray())
                .Where(t => Value(t, "format") is "" or "mp4" &&
                    (!preferClean || Field(t, "hasWatermark").ToString() is not ("True" or "true" or "1")))
                .OrderByDescending(t => preferClean && Field(t, "hasWatermark").ToString() is "False" or "false" or "0")
                .ThenByDescending(t => Number(Field(t, "height").ToString()) * Number(Field(t, "width").ToString()))
                .ThenByDescending(t => Value(t, "videoCodec") == "h264")
                .ThenByDescending(t => Number(Field(t, "avgBitrate").ToString()));
            foreach (var track in tracks)
            {
                var duration = Number(Field(track, "duration").ToString()) / 1000;
                Add(Value(track, "masterUrl"));
                if (Field(track, "backupUrls") is { ValueKind: JsonValueKind.Array } backups)
                    foreach (var backup in backups.EnumerateArray())
                        if (backup.ValueKind == JsonValueKind.String) Add(backup.GetString()!);

                void Add(string url)
                {
                    // Some public pages still advertise HTTP. Use TLS without rewriting the signed path/query.
                    if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url[7..];
                    if (candidates.Count < 8 && Uri.TryCreate(url, UriKind.Absolute, out var uri) && XhsCdn(uri, redNote) &&
                        candidates.All(s => s.Url != uri))
                        candidates.Add(new(uri, duration > 0 ? duration : seconds));
                }
                if (candidates.Count >= 8) break;
            }
        }
        if (candidates.Count == 0) throw new InvalidDataException(XhsUnavailable);
        return new(title, candidates);
    }

    private static JsonDocument XhsState(string html)
    {
        const string marker = "window.__INITIAL_STATE__";
        int start = html.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) throw new InvalidDataException(XhsUnavailable);
        int end = html.IndexOf("</script", start, StringComparison.OrdinalIgnoreCase);
        if (end < 0) throw new InvalidDataException(XhsUnavailable);
        var assignment = html.AsSpan(start + marker.Length, end - start - marker.Length).Trim();
        if (assignment.IsEmpty || assignment[0] != '=') throw new InvalidDataException(XhsUnavailable);
        // Normalize the two non-JSON literals used by the page without
        // executing script or changing user text (including quoted literals).
        var buffer = assignment[1..].Trim().TrimEnd(';').ToArray();
        bool quoted = false;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (quoted && buffer[i] == '\\') { i++; continue; }
            if (buffer[i] == '"') quoted = !quoted;
            if (!quoted && buffer[i] == 'u' && buffer.AsSpan(i).StartsWith("undefined"))
                "null     ".AsSpan().CopyTo(buffer.AsSpan(i));
            if (!quoted && buffer[i] == 'n' && buffer.AsSpan(i).StartsWith("new Set([])"))
                "[]         ".AsSpan().CopyTo(buffer.AsSpan(i));
        }
        return JsonDocument.Parse(buffer.AsMemory());
    }
}
