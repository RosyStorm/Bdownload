using System;
using System.Linq;

namespace Bdownload;

internal static class LinkChecks
{
    private const string Id = "BV1xx411c7mD";
    private const string Video = "https://www.bilibili.com/video/";
    private const string Show = "https://www.bilibili.com/bangumi/play/";
    private const string ShareId = "MockShare1";
    private const string Share = "https://weixin.qq.com/sph/" + ShareId;
    private const string Preview = "https://channels.weixin.qq.com/finder-preview/pages/sph";

    public static void Run()
    {
        Expect($"【新视频-哔哩哔哩】 {Video}{Id}/?spm_id_from=123&p=002&t=5#reply", Video + Id + "?p=2");
        Expect($"【AV1 视频编码测试-哔哩哔哩】{Video}{Id}", Video + Id);
        Expect($"【视频标题-哔哩哔哩】\r\n{Video}{Id}", Video + Id);
        Expect($"链接（http://m.bilibili.com/video/{Id}?foo=bar&amp;p=1）。", Video + Id + "?p=1");
        Expect($"bv1xx411c7mD {Id}，AV42\r\n\r\nav42\n{Id}?p=2", Video + Id, Video + "av42", Video + Id + "?p=2");
        Expect($"bilibili.com/video/{Id}/?%70=%33", Video + Id + "?p=3");
        Expect($"【测试】https://b23.tv/Ab_CD0-x?share_source=copy_web，复制后打开哔哩哔哩",
            "https://b23.tv/Ab_CD0-x");
        Expect($"BILI2233.cn/AbC123/?p=4 {Show}EP3344/ {Show}ss52/?a=b",
            "https://bili2233.cn/AbC123?p=4", Show + "ep3344", Show + "ss52");
        Expect($"【视频】https://www.bilibili.com/video/{Id}?share_source=copy_web&url=https://other.com",
            Video + Id);
        Expect($"{Video}{Id} {Video}{Id.ToLowerInvariant()}", Video + Id, Video + "BV1xx411c7md");
        Expect(Share, Share);
        Expect($"#微信视频号:{Share}", Share);
        Expect($"朋友分享了这个视频{Share}?from=timeline&scene=1#wechat，点击查看。", Share);
        Expect($"{Preview}?id={ShareId}", Share);
        Expect($"【微信视频号】\r\n{Preview}/?scene=10&amp;id=%4DockShare1&from=share#top", Share);
        Expect($"{Id} {Share}/\n{Preview}?id={ShareId}，av42", Video + Id, Share, Video + "av42");
        Expect($"微信视频号{Preview}?id={ShareId}，{Share.ToLowerInvariant()}", Share, Share.ToLowerInvariant());
        if (!BiliLinks.IsWeChat(Share) || BiliLinks.IsWeChat(Video + Id) ||
            BiliLinks.IsWeChat(Share + "/x") || BiliLinks.IsWeChat("https://weixin.qq.com.example/sph/abc"))
            throw new Exception("Unexpected classification of normalized links");
        foreach (var value in new[]
        {
            "https://weixin.qq.com/sph/", Share + "/next", "https://weixin.qq.com/sph/../foo",
            "https://weixin.qq.com.example/sph/abc", "https://evil.example@weixin.qq.com/sph/abc",
            "https://weixin.qq.com@evil.example/sph/abc", "https://other.weixin.qq.com/sph/abc",
            $"https://evil.example/?url={Share}", $"https://evil.example/分享{Share}",
            $"https://channels.weixin.qq.com.example/finder-preview/pages/sph?id={ShareId}",
            Preview, Preview + "?foo=x#id=" + ShareId, Preview + "?id=", Preview + "?id=a&id=b",
            Preview + "?id=&id=a", Preview + "?id=a%2Fb", Preview + "?id=abc%0A", Preview + "?id=" + new string('a', 65)
        })
            Reject(value, "微信视频号");
        foreach (var value in new[]
        {
            "", " \n\t", "BV123", Id + "x", "av0", "av-1", "https://www.bilibili.com/",
            "https://space.bilibili.com/1", "https://b23.tv/", "https://bili2233.cn/one/two",
            $"https://evil.example/video/{Id}", $"https://evil.example/?x={Video}{Id}",
            $"https://evil.example/?x={Id}", $"https://www.bilibili.com.evil.example/video/{Id}",
            $"https://www.bilibili.com@evil.example/video/{Id}", $"https://evil.example@www.bilibili.com/video/{Id}",
            $"file://www.bilibili.com/video/{Id}", $"https://www.bilibili.com/read/{Id}",
            $"{Video}{Id}/../av1", $"{Video}{Id} --exec https://evil.example",
            $"{Video}{Id}?p=-1", $"{Video}av42?p=0", $"{Id}?p=x", $"{Id}?p", $"{Id}?p=2&p=1",
            $"{Id}?p=99999999999", "https://b23.tv/code?p=", new string('a', 32769),
            string.Join("\n", Enumerable.Range(1, 101).Select(i => "av" + i)),
        })
            Reject(value);
        Reject($"{Id}\r\n\r\n未知内容", "第 3 行");
        Reject($"{Id}\nhttps://evil.example", "第 2 行");
    }

    private static void Expect(string input, params string[] expected)
    {
        var actual = BiliLinks.Parse(input);
        if (!actual.SequenceEqual(expected))
            throw new Exception($"Unexpected parsing of {input}: {string.Join(", ", actual)}");
    }

    private static void Reject(string input, string? message = null)
    {
        try { BiliLinks.Parse(input); }
        catch (FormatException ex) when (message == null || ex.Message.Contains(message)) { return; }
        throw new Exception($"Expected rejection of {input}");
    }
}
