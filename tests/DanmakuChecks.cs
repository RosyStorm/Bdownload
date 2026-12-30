using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Bdownload;

internal static class DanmakuChecks
{
    private const string Url = "https://comment.bilibili.com/123.xml";

    internal static async Task RunAsync(string root)
    {
        string dir = Directory.CreateDirectory(Path.Combine(root, "弹幕 " + Guid.NewGuid().ToString("N")[..8])).FullName;
        string video = Path.Combine(dir, "片段 [P2].mp4");
        string file = Path.ChangeExtension(video, ".ass");
        await File.WriteAllTextAsync(video, "unchanged");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        const string xml = """
            <i><chatid>123</chatid>
            <d p="4,4,25,0,a,b,c">底部</d><d p="4,5,25,255,a,b,c">顶部</d>
            <d p="1.25,1,25,16711680,a,b,c">红色 &amp; 滚动</d><d p="1.25,1,25,65535,a,b,c">另一行</d>
            <d p="8,6,25,16777215">反向{\pos(0,0)}\N&#xA;Dialogue: 1</d>
            <d p="NaN,1,25,0">忽略</d><d p="0,8,25,0">忽略脚本</d>
            </i>
            """;

        using var source = new Reply(() => Xml(xml));
        foreach (string? url in new[] { null, "http://comment.bilibili.com/123.xml", Url + "?token=SECRET",
            "https://comment.bilibili.com.example/123.xml", "https://comment.bilibili.com/user/123.xml" })
            Check(!(await Danmaku.SaveAsync(url, video, token, source)).Saved, "Invalid source accepted");
        Check(source.Calls == 0, "Invalid URL sent to network");

        async Task RejectAsync(Func<HttpResponseMessage> response)
        {
            using var handler = new Reply(response);
            var result = await Danmaku.SaveAsync(Url, video, token, handler);
            Check(!result.Saved && result.Detail.Length > 0 && !result.Detail.Contains("SECRET") &&
                handler.Calls == 1 && Directory.GetFiles(dir).Single() == video, "Failed track left a file or leaked a URL");
        }

        await RejectAsync(() => Xml("<i/>"));
        await RejectAsync(() => Xml("<i><chatid>321</chatid><d p=\"1,1,25,1\">other</d></i>"));
        await RejectAsync(() => Xml("<i><bad>"));
        await RejectAsync(() => Xml("<!DOCTYPE i [<!ENTITY a 'x'>]><i><d p=\"1,1,25,1\">&a;</d></i>"));
        await RejectAsync(() => new(HttpStatusCode.Found) { Headers = { Location = new Uri("https://example.com/") } });
        await RejectAsync(() => throw new HttpRequestException("SECRET"));
        await RejectAsync(() => throw new TaskCanceledException("SECRET"));
        await RejectAsync(() =>
        {
            var oversized = Xml(xml);
            oversized.Content.Headers.ContentLength = 32 * 1024 * 1024;
            return oversized;
        });

        try
        {
            await Danmaku.SaveAsync(Url, video, new CancellationToken(true), source);
            throw new Exception("Cancellation was not propagated");
        }
        catch (OperationCanceledException) { }
        Check(source.Calls == 0 && !File.Exists(file), "Cancelled request touched network or disk");

        var saved = await Danmaku.SaveAsync(Url, video, token, source);
        var lines = (await File.ReadAllLinesAsync(file, token)).Where(s => s.StartsWith("Dialogue:")).ToArray();
        Check(saved.Saved && lines.Length == 5 && lines[0].Contains(@"0:00:01.25,0:00:08.25") &&
            lines[0].Contains(@"\c&H0000FF&") && lines[0].EndsWith("红色 & 滚动"), "Timing, color or text mismatch");
        Check(lines[0].Contains(@"\move(1280,4,") && lines[1].Contains(@"\move(1280,52,") &&
            lines[2].Contains(@"\pos(640,676)") && lines[3].Contains(@"\pos(640,100)") &&
            lines[4].Contains(@"\move(-"), "Incorrect motion or overlapping lanes");
        Check(!lines[4].Contains(@"\pos(") && !lines[4].Contains(@"\N") && lines[4].Count(c => c == '{') == 1,
            "Untrusted ASS override or line break");
        await File.WriteAllTextAsync(file, "custom", token);
        var existing = await Danmaku.SaveAsync(Url, video, token, source);
        Check(existing.Saved && source.Calls == 1 && await File.ReadAllTextAsync(file, token) == "custom" &&
            await File.ReadAllTextAsync(video, token) == "unchanged" && Directory.GetFiles(dir).Length == 2,
            "Existing subtitles or video changed");
    }

    private static HttpResponseMessage Xml(string xml) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(xml, Encoding.UTF8, "text/xml")
    };

    private sealed class Reply(Func<HttpResponseMessage> reply) : HttpMessageHandler
    {
        internal int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Check(request.Method == HttpMethod.Get && request.RequestUri?.AbsoluteUri == Url &&
                !request.Headers.Contains("Cookie") && request.Headers.Authorization == null, "Unexpected comment request");
            return Task.FromResult(reply());
        }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
}
