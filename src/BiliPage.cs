using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bdownload;

internal sealed partial class DownloadEngine
{
    private const string Bili412 = "B 站暂时拒绝了当前网络的请求（HTTP 412）。请在同一网络用浏览器确认可以播放，稍后再试。";
    private const string NoPublicMedia = "B 站没有提供与当前分 P 匹配的公开音视频，请在浏览器中检查播放情况。";
    internal sealed record BiliPage(string InfoJson, int PageCount);

    // Only ordinary BV/av watch pages are eligible. This path never handles series,
    // subscription links or an already-started transfer.
    private async Task DownloadBiliPageAsync(DownloadRequest request, IProgress<Transfer> progress,
        string helperDirectory, CancellationToken token)
    {
        var url = new Uri(request.Link);
        var id = url.Segments[^1].Trim('/');
        int first = 1;
        if (!request.AllParts && url.Query.Length > 0 &&
            (!url.Query.StartsWith("?p=", StringComparison.Ordinal) ||
             !int.TryParse(url.Query.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out first) || first < 1))
            throw new InvalidDataException(NoPublicMedia);
        int last = first;
        for (int page = first; page <= last; page++)
        {
            token.ThrowIfCancellationRequested();
            progress.Report(new("", $"B 站 · 正在用系统 WebKit 读取公开播放页（P{page}）…"));
            string? json = null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(40));
            try
            {
                await ExecuteAsync("bili-page", [id, page.ToString(CultureInfo.InvariantCulture), PageQuality(request)], line =>
                {
                    if (json != null || line.Length > 2_097_152) throw new InvalidDataException(NoPublicMedia);
                    json = line;
                    return Task.CompletedTask;
                }, timeout.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new InvalidDataException("B 站公开播放页加载超时，请稍后重试。");
            }
            if (json == null) throw new InvalidDataException(NoPublicMedia);
            var source = ParseBiliPage(json, id, page);
            if (request.AllParts)
            {
                if (page == first) last = source.PageCount;
                if (last != source.PageCount) throw new InvalidDataException(NoPublicMedia);
            }

            // The signed playback URLs travel through stdin, never command arguments,
            // preferences, log output or a persistent metadata file.
            string partUrl = url.GetLeftPart(UriPartial.Path) + "?p=" + page.ToString(CultureInfo.InvariantCulture);
            var part = request with { Link = partUrl, AllParts = false };
            await DownloadBiliPartsAsync(part, progress, token, (partials, ready) =>
                BiliPageArguments(part, helperDirectory, partials, ready), source.InfoJson);
        }
    }

    internal static string PageQuality(DownloadRequest request) =>
        request.Mode == OutputMode.AudioOnly || request.Quality is > 0 and <= 480 ? "basic" :
        request.Quality is > 480 and <= 1080 ? "hd" : "best";

    // Some embedded-player CDNs reject whole-file requests (HTTP 567).
    // Use the same bounded byte-range transport for video and audio.
    internal static IEnumerable<string> BiliPageArguments(DownloadRequest part, string tools, string partials, string ready) =>
        Arguments(part, part.Link, tools, partials, ready).SkipLast(2)
            .Concat(["--http-chunk-size", "1M", "--no-clean-info-json", "--load-info-json", "-"]);

    internal static BiliPage ParseBiliPage(string json, string requestedId, int page)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var state = Field(doc.RootElement, "state");
            var play = Field(doc.RootElement, "play");
            var data = Field(play, "data");
            var pages = Field(state, "pages");
            var rights = Field(state, "rights");
            string id = Value(state, "bvid");
            static int Positive(JsonElement obj, string key) =>
                int.TryParse(Field(obj, key).ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > 0 ? n : 0;
            static bool Blocked(JsonElement obj, params string[] fields) =>
                fields.Any(k => Field(obj, k).ToString() is not ("" or "0" or "False" or "false"));
            if (Field(play, "code").ToString() != "0" || rights.ValueKind != JsonValueKind.Object ||
                Blocked(state, "state", "is_private", "is_upower_exclusive", "is_upower_preview") ||
                Blocked(rights, "pay", "ugc_pay", "only_vip_download", "is_stein_gate") ||
                Blocked(data, "need_login", "needLogin", "need_pay", "is_preview", "drm_type", "is_drm"))
                throw new InvalidDataException(NoPublicMedia);

            string aid = Field(state, "aid").ToString();
            string cid = Field(state, "cid").ToString();
            if (!Regex.IsMatch(id, @"\ABV[a-zA-Z0-9]{10}\z") || !Regex.IsMatch(aid, @"\A[1-9]\d{0,17}\z") ||
                (requestedId != id && requestedId != "av" + aid) || !Regex.IsMatch(cid, @"\A[1-9][0-9]{0,19}\z") ||
                pages.ValueKind != JsonValueKind.Array || pages.GetArrayLength() is < 1 or > 1000 ||
                page < 1 || page > pages.GetArrayLength() || Positive(state, "p") != page ||
                Positive(state, "videos") != pages.GetArrayLength())
                throw new InvalidDataException(NoPublicMedia);
            var selected = pages[page - 1];
            if (Positive(selected, "page") != page || Field(selected, "cid").ToString() != cid)
                throw new InvalidDataException(NoPublicMedia);

            var dash = Field(data, "dash");
            var formats = new List<object>();
            var headers = new Dictionary<string, string> { ["Referer"] = "https://www.bilibili.com/" };
            void AddTracks(string kind, bool audio)
            {
                var tracks = Field(dash, kind);
                if (tracks.ValueKind != JsonValueKind.Array || tracks.GetArrayLength() == 0) return;
                int before = formats.Count;
                foreach (var track in tracks.EnumerateArray().Take(64))
                {
                    if (Blocked(track, "drm_type", "is_drm")) continue;
                    string? url = PublicStream(track);
                    if (url == null) continue;
                    string codec = Value(track, "codecs");
                    if (!Regex.IsMatch(codec, @"\A[A-Za-z0-9._-]{1,64}\z")) continue;
                    formats.Add(new
                    {
                        format_id = (audio ? "a" : "v") + formats.Count, url, protocol = "https",
                        ext = audio ? "m4a" : "mp4", vcodec = audio ? "none" : codec,
                        acodec = audio ? codec : "none", http_headers = headers,
                        width = Positive(track, "width"), height = Positive(track, "height"),
                        tbr = Positive(track, "bandwidth") / 1000.0
                    });
                }
                if (before == formats.Count) throw new InvalidDataException(NoPublicMedia);
            }
            AddTracks("video", false);
            if (formats.Count == 0)
            {
                var durl = Field(data, "durl");
                if (durl.ValueKind != JsonValueKind.Array || durl.GetArrayLength() != 1 ||
                    Blocked(durl[0], "drm_type", "is_drm") || PublicStream(durl[0]) is not { } url ||
                    !Value(data, "format").Contains("mp4", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(NoPublicMedia);
                formats.Add(new { format_id = "av", url, protocol = "https", ext = "mp4", http_headers = headers });
            }
            else AddTracks("audio", true);

            var duration = Math.Max(Number(Field(data, "timelength").ToString()) / 1000, Positive(selected, "duration"));
            var caption = CleanText(Value(state, "title"));
            if (caption.Length == 0 || duration <= 0) throw new InvalidDataException(NoPublicMedia);
            bool multi = pages.GetArrayLength() > 1;
            // Do not supply webpage_url. After a media error yt-dlp otherwise
            // re-extracts the original 412 page and hides the transfer failure.
            var info = new
            {
                id = multi ? $"{id}_p{page}" : id,
                title = multi ? $"{caption} P{page} {CleanText(Value(selected, "part"))}" : caption,
                duration, formats, extractor = "bilibili", extractor_key = "BiliBili",
                subtitles = new { danmaku = new[] { new { url = $"https://comment.bilibili.com/{cid}.xml", ext = "xml" } } }
            };
            return new(JsonSerializer.Serialize(info), pages.GetArrayLength());
        }
        catch (JsonException ex) { throw new InvalidDataException(NoPublicMedia, ex); }
    }

    private static string? PublicStream(JsonElement track)
    {
        static bool Trusted(string raw) => raw.Length is > 0 and <= 16384 &&
            !raw.Contains('\\') && !raw.Any(char.IsControl) &&
            Uri.TryCreate(raw, UriKind.Absolute, out var url) && PlainHttps(url) &&
            (url.Host.EndsWith(".bilivideo.com", StringComparison.OrdinalIgnoreCase) ||
             url.Host.EndsWith(".bilivideo.cn", StringComparison.OrdinalIgnoreCase) ||
             url.Host == "upos-hz-mirrorakam.akamaized.net");
        foreach (var key in new[] { "baseUrl", "base_url", "url" })
            if (Value(track, key) is { Length: > 0 } raw && Trusted(raw)) return raw;
        foreach (var key in new[] { "backupUrl", "backup_url" })
        {
            var backups = Field(track, key);
            if (backups.ValueKind == JsonValueKind.Array)
                foreach (var entry in backups.EnumerateArray().Take(8))
                    if (entry.ValueKind == JsonValueKind.String && Trusted(entry.GetString()!)) return entry.GetString();
        }
        return null;
    }
}
