using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bdownload;

// Offline contract between the public WebKit page and the single-item yt-dlp input.
internal static class BiliPageChecks
{
    private const string Id = "BV1gE411a7hi";
    private const string Video = "https://one.bilivideo.com/file.m4s?key=a%2Fb&part=1";
    private const string Audio = "https://two.bilivideo.com/audio.m4s";

    internal static void Run()
    {
        Check(DownloadEngine.DescribeError("yt-dlp", "ERROR: extraction failed", prior412: true)
            == DownloadEngine.DescribeError("yt-dlp", "ERROR: HTTP Error 412"), "Keep earlier HTTP 412");
        Check(!DownloadEngine.DescribeError("yt-dlp", "ERROR: login required", prior412: true)
            .Contains("412"), "Preserve explicit login requirements");
        var fixture = JsonSerializer.SerializeToNode(new
        {
            play = new
            {
                code = 0,
                data = new
                {
                    // A shorter playback response must not lower the expected full length.
                    timelength = 3000,
                    dash = new
                    {
                        video = new[] { new { baseUrl = Video, width = 1280, height = 720, codecs = "avc1.64001F" } },
                        audio = new[] { new { baseUrl = Audio, codecs = "mp4a.40.2" } }
                    }
                }
            },
            state = new
            {
                bvid = Id, aid = 123, cid = 987, p = 1, title = "ok", duration = 10, videos = 1,
                pages = new[] { new { cid = 987, page = 1, part = "abc", duration = 10 } },
                rights = new { }
            }
        })!;

        var parsed = DownloadEngine.ParseBiliPage(fixture.ToJsonString(), Id, 1);
        var request = new DownloadRequest("https://www.bilibili.com/video/" + Id, "out", 0, false);
        foreach (var (height, preference) in new[] { (0, "best"), (2160, "best"), (1440, "best"),
            (1080, "hd"), (720, "hd"), (480, "basic"), (360, "basic") })
        {
            var selection = request with { Quality = height };
            Check(DownloadEngine.PageQuality(selection) == preference, $"WebKit preference for {height}");
            Check(DownloadEngine.PageQuality(selection with { Mode = OutputMode.AudioOnly }) == "basic",
                "Audio-only mode has no need for a second video source");
        }
        var args = DownloadEngine.BiliPageArguments(request, "tools", "tmp", "ready").ToArray();
        Check(!args.Contains(request.Link) && args.TakeLast(5).SequenceEqual(
            ["--http-chunk-size", "1M", "--no-clean-info-json", "--load-info-json", "-"]),
            "The player handoff must use bounded HTTP ranges and avoid re-extracting the watch page");
        using var json = JsonDocument.Parse(parsed.InfoJson);
        var item = json.RootElement;
        Check(parsed.PageCount == 1 && !item.TryGetProperty("entries", out _) &&
            !item.TryGetProperty("webpage_url", out _) &&
            item.GetProperty("duration").GetDouble() == 10, "Expected one Bilibili item");
        var formats = item.GetProperty("formats").EnumerateArray().ToArray();
        Check(formats.Length == 2, "Expected one video and one audio format");
        var picture = formats.Single(t => t.GetProperty("url").GetString() == Video);
        var sound = formats.Single(t => t.GetProperty("url").GetString() == Audio);
        Check(picture.GetProperty("height").GetInt32() == 720 &&
            picture.GetProperty("acodec").GetString() == "none" &&
            sound.GetProperty("vcodec").GetString() == "none" &&
            picture.GetProperty("format_id").ToString() != sound.GetProperty("format_id").ToString(),
            "Stream roles or source URLs changed");
        Check(DownloadEngine.ParseBiliPage(fixture.ToJsonString(), "av123", 1).PageCount == 1,
            "Matching AV alias rejected");

        var multi = fixture.DeepClone();
        var state = multi["state"]!;
        state["videos"] = 2;
        state["p"] = 2;
        state["cid"] = 988;
        state["duration"] = 23;
        state["pages"]!.AsArray().Add(new { cid = 988, page = 2, part = "second", duration = 13 });
        var second = DownloadEngine.ParseBiliPage(multi.ToJsonString(), Id, 2);
        using var part = JsonDocument.Parse(second.InfoJson);
        Check(second.PageCount == 2 && part.RootElement.GetProperty("duration").GetDouble() == 13,
            "Use this part's duration, not the entire playlist's");
        Check(part.RootElement.GetProperty("subtitles").GetProperty("danmaku")[0].GetProperty("url").GetString()
            == "https://comment.bilibili.com/988.xml", "Danmaku must match the selected part's CID");
        Reject("different current part", multi, Id, 1);
        Reject("wrong BV", fixture, "BV1gE411a7hj", 1);
        Reject("wrong AV", fixture, "av124", 1);
        Reject("missing page", fixture, Id, 2);
        Reject("zero page", fixture, Id, 0);
        RejectChange("different cid", x => x["state"]!["pages"]![0]!["cid"] = 995);
        RejectChange("page count mismatch", x => x["state"]!["videos"] = 2);
        RejectChange("login response", x => x["play"]!["code"] = -101);
        RejectChange("payment required", x => x["state"]!["rights"]!["pay"] = 1);
        foreach (var marker in new[] { "need_login", "need_pay", "drm_type", "is_preview" })
            RejectChange(marker, x => x["play"]!["data"]![marker] = 1);
        RejectChange("DASH DRM", x => x["play"]!["data"]!["dash"]!["video"]![0]!["is_drm"] = true);

        foreach (var unsafeUrl in new[]
        {
            "http://one.bilivideo.com/file", "https://one.bilivideo.com.invalid/file",
            "https://notbilivideo.com/file", "https://user@one.bilivideo.com/file",
            "https://one.bilivideo.com:8443/file", "file:///local.m4s"
        })
            RejectChange("untrusted media", x => x["play"]!["data"]!["dash"]!["video"]![0]!["baseUrl"] = unsafeUrl);
        RejectChange("untrusted audio", x => x["play"]!["data"]!["dash"]!["audio"]![0]!["baseUrl"] = "https://example.invalid/audio");

        var backup = fixture.DeepClone();
        var track = backup["play"]!["data"]!["dash"]!["video"]![0]!;
        track["baseUrl"] = "https://example.invalid/file";
        track["backup_url"] = new JsonArray("file:///not-allowed", Video);
        using var fallback = JsonDocument.Parse(DownloadEngine.ParseBiliPage(backup.ToJsonString(), Id, 1).InfoJson);
        Check(fallback.RootElement.GetProperty("formats").EnumerateArray().Single(t =>
            t.GetProperty("acodec").GetString() == "none").GetProperty("url").GetString() == Video,
            "Select only a trusted published backup URL");

        var direct = fixture.DeepClone();
        var data = direct["play"]!["data"]!;
        data.AsObject().Remove("dash");
        data["format"] = "mp4";
        data["durl"] = new JsonArray(new JsonObject { ["url"] = "https://two.bilivideo.cn/merged.mp4" });
        using var merged = JsonDocument.Parse(DownloadEngine.ParseBiliPage(direct.ToJsonString(), Id, 1).InfoJson);
        Check(merged.RootElement.GetProperty("formats").GetArrayLength() == 1, "Combined MP4 stream");
        data["durl"]![0]!["drm_type"] = 1;
        Reject("MP4 DRM", direct, Id, 1);
        data["durl"]![0]!["drm_type"] = 0;
        data["durl"]!.AsArray().Add(new JsonObject { ["url"] = "https://two.bilivideo.cn/part2.mp4" });
        Reject("multiple durl segments would truncate a video", direct, Id, 1);
        Console.WriteLine("Bilibili page identity, part selection, public access and media URLs passed.");

        void RejectChange(string reason, Action<JsonNode> change)
        {
            var modified = fixture.DeepClone();
            change(modified);
            Reject(reason, modified, Id, 1);
        }
    }

    private static void Reject(string reason, JsonNode data, string id, int page)
    {
        try { DownloadEngine.ParseBiliPage(data.ToJsonString(), id, page); }
        catch (InvalidDataException) { return; }
        throw new InvalidDataException($"Accepted invalid playback metadata ({reason})");
    }

    private static void Check(bool valid, string reason)
    {
        if (!valid) throw new InvalidDataException(reason);
    }
}
