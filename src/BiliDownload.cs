using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Bdownload;

internal sealed partial class DownloadEngine
{
    private const string EndTag = "BD_END ";

    // before_dl and after_move are per stream. Only after_video completes a playlist item.
    private sealed class BiliPart
    {
        internal string Id = "", Title = "", Sequence = "", Resolution = "", Target = "", Comments = "";
        internal double Seconds;
        internal bool HasAudio;
        internal string? Pending;
        internal List<string> Files { get; } = [];
    }

    private sealed class ExistingPart(Transfer result) : Exception
    {
        internal Transfer Result => result;
    }

    internal async Task DownloadBiliPartsAsync(DownloadRequest request, IProgress<Transfer> progress,
        CancellationToken token, Func<string, string, IEnumerable<string>> arguments, string? playInfo = null)
    {
        var cache = Path.Combine(request.Folder, ".Bdownload");
        // Only incomplete transfers need stable paths for resuming. Never reuse a failed mux as a final file.
        string key = $"{request.Link}|{request.AllParts}|{request.Quality}|{request.Mode}|{request.NoWatermark}";
        var partials = Path.Combine(cache, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16]);
        var ready = Path.Combine(partials, Guid.NewGuid().ToString("N")[..12]);
        foreach (string dir in new[] { cache, partials, ready })
        {
            if ((Directory.CreateDirectory(dir).Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("临时目录不能是链接，请更换保存目录。");
        }
        int count = 0;
        var part = new BiliPart();
        bool withComments = request.KeepDanmaku && request.Mode != OutputMode.AudioOnly;

        async Task PublishAsync(Transfer result)
        {
            if (withComments)
            {
                progress.Report(new(part.Title, part.Sequence + "正在保存弹幕…"));
                var (saved, detail) = await Danmaku.SaveAsync(part.Comments, result.File!, token, httpHandler);
                result = result with { DanmakuSaved = saved, Detail = result.Detail + "  ·  " + detail };
            }
            progress.Report(result with { Detail = part.Sequence + result.Detail });
            count++;
        }

        async Task ReadLineAsync(string line)
        {
            if (line.StartsWith(InfoTag, StringComparison.Ordinal))
            {
                using var doc = JsonDocument.Parse(line[InfoTag.Length..]);
                var data = doc.RootElement;
                string Get(string key) => Field(data, key).ToString();
                var id = Get("id");
                string filename = Get("filename");
                if (id.Length == 0 || part.Pending != null || !IsStagedPath(ready, filename) ||
                    (part.Id.Length > 0 && part.Id != id))
                    throw new InvalidDataException("分 P 或轨道信息不一致，已停止保存。");
                part.Pending = filename;
                if (part.Id.Length == 0)
                {
                    part.Id = id;
                    part.Title = (request.NoWatermark ? "【播放版】" : "") + Get("title").ReplaceLineEndings(" ");
                    part.Resolution = request.Mode == OutputMode.AudioOnly ? "音频" : Get("resolution");
                    part.Seconds = Number(Get("duration"));
                    part.Comments = Get("subtitles.danmaku.0.url");
                    string index = Get("playlist_index"), total = Get("playlist_count");
                    part.Sequence = index == "" ? "" : $"第 {index}{(total == "" ? "" : " / " + total)} 项  ·  ";
                    string name = Path.GetFileNameWithoutExtension(filename);
                    int format = name.LastIndexOf(".f", StringComparison.Ordinal);
                    if (format <= 0) throw new InvalidDataException("未能确定保存文件名。");
                    part.Target = Path.Combine(request.Folder, name[..format] + ".mp4");
                    var codecs = Field(data, "formats.:.acodec");
                    part.HasAudio = (playInfo != null && request.Mode == OutputMode.Merged) ||
                        Get("acodec") is not ("" or "none" or "unknown") ||
                        (codecs.ValueKind == JsonValueKind.Array &&
                         codecs.EnumerateArray().Any(c => c.ToString() is not ("" or "none" or "unknown")));
                    // Stop before transferring a large single item a second time. ExecuteAsync closes the child.
                    if (!request.AllParts && await ExistingMediaAsync(part.Target, request.Mode, part.Title,
                            part.Seconds, part.HasAudio, token) is { } existing)
                        throw new ExistingPart(existing);
                }
                progress.Report(new(part.Title, part.Sequence + part.Resolution + "  ·  准备下载"));
            }
            else if (line.StartsWith(ProgressTag, StringComparison.Ordinal))
            {
                var status = ParseProgress(line[ProgressTag.Length..]);
                progress.Report(new(part.Title, part.Sequence + part.Resolution + "  ·  " + status.Text, status.Percent));
            }
            else if (line.StartsWith(DoneTag, StringComparison.Ordinal))
            {
                var path = JsonSerializer.Deserialize<string>(line[DoneTag.Length..]);
                if (path == null || !string.Equals(path, part.Pending, PathComparison) ||
                    !File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("未找到预期的音视频轨道。");
                if (!part.Files.Contains(path, StringComparer.OrdinalIgnoreCase)) part.Files.Add(path);
                part.Pending = null;
            }
            else if (line.StartsWith(EndTag, StringComparison.Ordinal))
            {
                var id = JsonSerializer.Deserialize<string>(line[EndTag.Length..]);
                if (part.Id != id || part.Pending != null || part.Files.Count is < 1 or > 2)
                    throw new InvalidDataException("此分 P 下载不完整，已停止合并。");
                progress.Report(new(part.Title, part.Sequence + (request.Mode == OutputMode.Merged
                    ? "正在合并并检查音视频…" : "正在导出并检查文件…")));
                var result = await ProduceAsync(part.Files[0], part.Files.ElementAtOrDefault(1), part.Target,
                    request.Mode, part.Title, part.Seconds, part.HasAudio, token);
                foreach (var file in part.Files) DeleteMediaTemp(file);
                await PublishAsync(result);
                part = new BiliPart();
            }
        }

        try
        {
            await ExecuteAsync("yt-dlp", arguments(partials, ready), ReadLineAsync, token, playInfo);
            if (count == 0 || part.Id.Length > 0)
                throw new InvalidDataException("未完整下载视频，请确认网页能正常播放并检查分 P 编号。");
        }
        catch (ExistingPart existing) { await PublishAsync(existing.Result); }
        catch (InvalidDataException e) when (e.Message == Bili412 && OperatingSystem.IsMacOS() &&
            playInfo == null && count == 0 && part.Id.Length == 0 &&
            request.Link.StartsWith("https://www.bilibili.com/video/", StringComparison.Ordinal) &&
            File.Exists(ToolPath(tools, "bili-page")))
        {
            await DownloadBiliPageAsync(request, progress, tools, token);
        }
        finally
        {
            // ready is unique to this job. Keep .part data in the parent for a subsequent retry.
            try
            {
                if (Directory.Exists(ready) && (File.GetAttributes(ready) & FileAttributes.ReparsePoint) == 0)
                {
                    foreach (var file in Directory.EnumerateFiles(ready)) DeleteMediaTemp(file);
                    Directory.Delete(ready, false);
                }
                Directory.Delete(partials, false);
                Directory.Delete(cache, false);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
        }
    }

    private static bool IsStagedPath(string dir, string file) =>
        Path.IsPathFullyQualified(file) && Path.GetFileName(file).IndexOf(':') == -1 &&
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)), dir, PathComparison);
}
