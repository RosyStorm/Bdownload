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
        CheckDouyin();
        CheckXiaohongshu();
    }

    private static void CheckXiaohongshu()
    {
        const string id = "0123456789abcdef01234567";
        const string note = "https://www.xiaohongshu.com/explore/" + id;
        const string withAccess = note + "?xsec_token=Mock%2BAb%2Fc%3D%3D&xsec_source=pc_feed";
        const string shortLink = "https://xhslink.com/o/Mock-X_1";
        const string douyin = "https://v.douyin.com/MockShort/";
        Expect(note, note);
        Expect($"http://xiaohongshu.com/explore/{id.ToUpperInvariant()}/?share_id=discard#top", note);
        Expect($"https://m.xiaohongshu.com/discovery/item/{id}?xsec_source=pc_feed&amp;xsec_token=Mock+Ab/c==&appuid=discard", withAccess);
        Expect($"www.xiaohongshu.com/user/profile/0123456789abcdef12345678/{id}?xsec_token=Mock%3D", note + "?xsec_token=Mock%3D");
        Expect($"https://www.xiaohongshu.com/search_result/{id}?xsec_source=pc_search", note + "?xsec_source=pc_search");
        Expect($"{withAccess}\n{withAccess}&utm_source=discard", withAccess);
        Expect("https://xhslink.com/AbC123?from=share", "https://xhslink.com/AbC123");
        Expect("http://xhslink.com/a/MockCode/ xhslink.com/m/MockCode", "https://xhslink.com/a/MockCode", "https://xhslink.com/m/MockCode");
        Expect(@"小红书分享HTTPS\://XHSLINK.COM/o/Mock-X_1/?share_id=discard", shortLink);
        Expect($"分享了一篇小红书笔记，快来看吧！ 🎬 AV1 {shortLink}，复制后打开【小红书】查看笔记！", shortLink);
        Expect($"【视频标题】\r\n{shortLink}\r\n复制本条信息，打开【小红书】App查看精彩内容！", shortLink);
        Expect($"{Id} {shortLink} {Share} {douyin}\n{note} {shortLink}", Video + Id, shortLink, Share, douyin, note);
        if (!BiliLinks.IsXiaohongshu(note) || !BiliLinks.IsXiaohongshu(withAccess) || !BiliLinks.IsXiaohongshu(shortLink) ||
            BiliLinks.IsXiaohongshu(douyin) || BiliLinks.IsXiaohongshu(note + "?tracking=1") ||
            BiliLinks.IsXiaohongshu(shortLink + "/x") || BiliLinks.ParseXiaohongshu(shortLink + " " + note) != null)
            throw new Exception("Unexpected classification of normalized Xiaohongshu links");

        foreach (var value in new[]
        {
            "https://www.xiaohongshu.com/", "https://www.xiaohongshu.com/explore/", note[..^1], note + "0",
            note[..^1] + "z", note + "/more", note + "/../" + id, note + "%2Fextra",
            $"https://www.xiaohongshu.com/user/profile/{id}", $"https://www.xiaohongshu.com/user/profile/../{id}",
            $"https://www.xiaohongshu.com.example/explore/{id}", $"https://other.xiaohongshu.com/explore/{id}",
            $"https://www.xiaohongshu.com:8443/explore/{id}", $"https://bad@www.xiaohongshu.com/explore/{id}",
            $"https://www.xiaohongshu.com@evil.example/explore/{id}", $"https://evil.example/?url={note}",
            "https://xhslink.com/", "https://xhslink.com/o/", "https://xhslink.com/other/Abcd",
            "https://xhslink.com/o/Mock%2FExtra", shortLink + "/extra", "https://xhslink.com/" + new string('a', 65),
            "https://notxhslink.com/Abcd", @"https\://xhslink.com.example/o/Abcd", @"https://xhslink.com/o/Ab\cd",
            "https://xhslink.com@evil.example/o/Abcd", "ftp://xhslink.com/o/Abcd",
            note + "?xsec_token=", note + "?xsec_token=a%0Ab", note + "?xsec_token=x%26other%3Dy",
            note + "?xsec_token=a&xsec_token=b", note + "?xsec_source=a&xsec_source=b",
            note + "?xsec_source=%2F", note + "?xsec_token=" + new string('x', 1025),
            $"{shortLink}，打开小红书 https://evil.example/video", $"{note}\n复制后打开小红书 https://evil.example/video"
        })
            Reject(value, "小红书");
    }

    private static void CheckDouyin()
    {
        const string id = "7123456789012345678";
        const string video = "https://www.douyin.com/video/" + id;
        const string shortLink = "https://v.douyin.com/Ab-C_dE123/";
        const string escaped = @"https\://v.douyin.com/Ab-C_dE123/";
        const string suffix = " :6am k@w.SY abC:/ 02/26 ";
        Expect(escaped + suffix, shortLink);
        Expect(shortLink + suffix, shortLink);
        Expect($"抖音分享{escaped} {shortLink}\n{Share}", shortLink, Share);
        Expect($@"HTTPS\://www.douyin.com/video/{id}", video);
        Expect(video, video);
        Expect($"（{video}/?previous_page=web&from=share#top）。", video);
        Expect($"douyin.com/video/{id} http://WWW.DOUYIN.COM/video/{id}/", video);
        Expect($"https://m.douyin.com/share/video/{id}/?from=copy", video);
        Expect($"https://www.iesdouyin.com/share/video/{id}/?share_app_id=1#abc", video);
        Expect($"https://www.douyin.com/?modal_id={id}", video);
        Expect($"https://douyin.com/user/MockUser?showTab=post&amp;modal_id={id}#top", video);
        Expect($"https://www.douyin.com/search/示例?modal_id=%37{id[1..]}&type=general", video);
        Expect($"{shortLink}?a=b#top，v.douyin.com/Ab-C_dE123", shortLink);
        Expect($"3.21 复制打开抖音，看看【测试用户的作品】 AV1 视频编码🎬{shortLink} 02/26 k@w.SY abC:/", shortLink);
        Expect($"抖音分享{video}🔥，打开抖音直接观看。", video);
        Expect($"【AV42 测试】❤️{shortLink}！ k@w.SY:/ 01/21", shortLink);
        Expect($"【视频标题】\n{shortLink} {Video}{Id}，{Share} {video}\n{shortLink}", shortLink, Video + Id, Share, video);
        Expect($"{Id} {shortLink} av42 {Share}", Video + Id, shortLink, Video + "av42", Share);
        if (!BiliLinks.IsDouyin(video) || !BiliLinks.IsDouyin(shortLink) || BiliLinks.IsDouyin(Share)
            || BiliLinks.IsDouyin(Video + Id) || BiliLinks.IsDouyin(shortLink + "x") || BiliLinks.IsDouyin(video + "?a=b"))
            throw new Exception("Unexpected classification of normalized Douyin links");

        foreach (var value in new[]
        {
            "https://www.douyin.com/", "https://www.douyin.com/video/", "https://www.douyin.com/video/0",
            "https://douyin.com/video/0123", "https://douyin.com/video/-1", "https://www.douyin.com/video/abc",
            video + "123", video + "/other", video + "/../video/1", video + "?modal_id=42",
            "https://www.douyin.com/user/profile?modal_id=", "https://douyin.com?modal_id=abc",
            "https://www.douyin.com/?modal_id=123&modal_id=456", "https://www.douyin.com/?modal_id=2%2F3",
            "https://www.douyin.com/#modal_id=123", "https://m.douyin.com/share/video/abc/",
            "https://www.iesdouyin.com/?modal_id=123", "https://v.douyin.com/", shortLink + "extra",
            "https://v.douyin.com/id%2Ftwo", "https://v.douyin.com/" + new string('a', 65),
            @"https\://v.douyin.com.evil.example/Abcd/", @"https\://v.douyin.com/Ab\cd/",
            @"https\\://v.douyin.com/Abcd/", $"https://evil.example/?url={escaped}",
            "https://v.douyin.com.evil.example/Abcd/", "https://www.douyin.com@evil.example/video/123",
            "https://evil.example@www.douyin.com/video/123", "https://www.douyin.com:8080/video/42",
            "https://notdouyin.com/video/123", "https://other.douyin.com/?modal_id=123",
            "https://www.iesdouyin.com.example/share/video/123/", $"https://evil.example/?url={video}",
            $"https://evil.example/分享{shortLink}", $"ftp://www.douyin.com/video/{id}",
            $"{Share} https://evil.example/{id}"
        })
            Reject(value, "抖音");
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
