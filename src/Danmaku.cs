using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Bdownload;

internal static class Danmaku
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private static readonly HttpMessageHandler Transport = new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    };

    internal static async Task<(bool Saved, string Detail)> SaveAsync(string? url, string mediaPath,
        CancellationToken token, HttpMessageHandler? handler = null)
    {
        token.ThrowIfCancellationRequested();
        string path = Path.ChangeExtension(mediaPath, ".ass");
        if (File.Exists(path)) return (true, "弹幕文件已存在");

        // Accept only the public comment track for the current part. Never follow redirects.
        var match = Regex.Match(url ?? "", @"\Ahttps://comment\.bilibili\.com/([1-9][0-9]{0,19})\.xml\z");
        if (!match.Success) return (false, "未提供弹幕地址");
        using var client = new HttpClient(handler ?? Transport, disposeHandler: false)
        {
            MaxResponseContentBufferSize = MaxBytes, Timeout = TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.Referrer = new Uri("https://www.bilibili.com/");
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36");
        try
        {
            using var response = await client.GetAsync(url, token);
            if (response.StatusCode != HttpStatusCode.OK) return (false, "弹幕暂不可用");
            await using var xml = await response.Content.ReadAsStreamAsync(token);
            var comments = ReadComments(xml, match.Groups[1].Value, token);
            if (comments.Count == 0) return (false, "暂无可显示的弹幕");
            await WriteAsync(path, comments, token);
            return (true, $"弹幕 {comments.Count} 条");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return (false, "弹幕获取超时"); }
        catch (HttpRequestException) { return (false, "弹幕获取失败"); }
        catch (XmlException) { return (false, "弹幕数据异常"); }
        catch (IOException) when (File.Exists(path)) { return (true, "弹幕文件已存在"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return (false, "弹幕未能保存");
        }
    }

    // ASS uses centiseconds. Modes 1–3 scroll left, 4/5 are fixed and 6 scrolls right.
    // Advanced and scripted modes are not interpreted.
    private sealed record Comment(int Start, int Mode, int Size, int Color, string Text)
    {
        public bool Fixed => Mode is 4 or 5;
        public int Duration => Fixed ? 400 : 700;
        public int Width => Size * Text.Length + 8;
    }

    private static List<Comment> ReadComments(Stream stream, string cid, CancellationToken token)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxBytes
        });
        if (!reader.IsStartElement("i")) throw new XmlException();
        var result = new List<Comment>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (reader.Depth != 1 || reader.NodeType != XmlNodeType.Element) continue;
            if (reader.Name == "chatid" && reader.ReadString().Trim() != cid) throw new XmlException();
            if (reader.Name != "d" || reader.GetAttribute("p") is not { } p) continue;
            var values = p.Split(',', 5);
            if (values.Length < 4 ||
                !double.TryParse(values[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
                !double.IsFinite(seconds) || seconds is < 0 or > 35992 ||
                !int.TryParse(values[1], out var mode) || mode is < 1 or > 6 ||
                !int.TryParse(values[2], out var size) ||
                !int.TryParse(values[3], out var color) || color is < 0 or > 0xffffff) continue;

            // Keep each comment on one event line and neutralize all ASS overrides and escapes.
            var raw = reader.ReadString().Trim();
            if (raw.Length is 0 or > 1024) continue;
            var text = raw.Replace('\\', '＼').Replace('{', '｛').Replace('}', '｝');
            text = Regex.Replace(text, @"[\p{Cc}\p{Zl}\p{Zp}]+", " ");
            result.Add(new((int)Math.Round(seconds * 100), mode <= 3 ? 1 : mode,
                Math.Clamp(size, 16, 30) * 4 / 3, color, text));
        }
        return result;
    }

    private const string Header = """
        [Script Info]
        ScriptType: v4.00+
        PlayResX: 1280
        PlayResY: 720
        WrapStyle: 2
        ScaledBorderAndShadow: yes

        [V4+ Styles]
        Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
        Style: Default,Microsoft YaHei,33,&H00FFFFFF,&H00FFFFFF,&H00101010,&H60000000,0,0,0,0,100,100,0,0,1,1.6,0,7,0,0,0,1

        [Events]
        Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
        """;

    private static async Task WriteAsync(string path, List<Comment> comments, CancellationToken token)
    {
        string temp = Path.Combine(Path.GetDirectoryName(path)!, $".bd-{Guid.NewGuid():N}.part");
        bool created = false;
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                created = true;
                await using var writer = new StreamWriter(stream, new UTF8Encoding(true));
                await writer.WriteLineAsync(Header.AsMemory(), token);
                var lanes = new Comment?[15];
                foreach (var item in comments.OrderBy(c => c.Start))
                {
                    token.ThrowIfCancellationRequested();
                    int y = ChooseLane(lanes, item) * 48 + 4;
                    int bgr = (item.Color & 255) << 16 | (item.Color & 0xff00) | (item.Color >> 16);
                    string color = $@"\c&H{bgr:X6}&";
                    if ((item.Color & 0x808080) == 0) color += @"\3c&HFFFFFF&";
                    string position = item.Mode switch
                    {
                        4 or 5 => $@"\an8\pos(640,{y})\fscx{Math.Min(100, 125000 / item.Width)}",
                        6 => $@"\move({-item.Width},{y},1280,{y})",
                        _ => $@"\move(1280,{y},{-item.Width},{y})"
                    };
                    var line = $"Dialogue: 0,{Time(item.Start)},{Time(item.Start + item.Duration)},Default,,0,0,0,," +
                        $@"{{{position}\fs{item.Size}{color}}}{item.Text}";
                    await writer.WriteLineAsync(line.AsMemory(), token);
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: false);
            created = false;
        }
        finally
        {
            if (created)
                try { File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        static string Time(int cs) => TimeSpan.FromMilliseconds(cs * 10).ToString(@"h\:mm\:ss\.ff", CultureInfo.InvariantCulture);
    }

    private static int ChooseLane(Comment?[] lanes, Comment item)
    {
        int best = 0, earliest = int.MaxValue;
        for (int i = 0; i < lanes.Length; i++)
        {
            int lane = item.Mode == 4 ? lanes.Length - 1 - i : i;
            var previous = lanes[lane];
            if (previous == null) { best = lane; break; }
            int free = previous.Start + previous.Duration;
            if (!item.Fixed && previous.Mode == item.Mode)
            {
                // The first comment must clear the entry edge and the following
                // one must not catch it before it exits. Test the wider of the two.
                int width = Math.Max(previous.Width, item.Width);
                free = previous.Start + (int)Math.Ceiling(previous.Duration * (width + 24d) / (1280 + width));
            }
            if (free < earliest) { best = lane; earliest = free; }
            if (free <= item.Start) break;
        }
        lanes[best] = item;
        return best;
    }
}
