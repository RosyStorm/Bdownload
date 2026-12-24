using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Bdownload;

internal static class BiliLinks
{
    private const int MaxLinks = 100;
    private const int MaxLength = 32 * 1024;
    private const string WeChatPrefix = "https://weixin.qq.com/sph/";
    private const string XiaohongshuPrefix = "https://www.xiaohongshu.com/explore/";
    private const string XiaohongshuShortPrefix = "https://xhslink.com/";
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    // Keep each URL intact so a BV code inside another site's URL is never a separate match.
    private static readonly Regex Separators = new(
        @"(?:[\s，。！？；：“”‘’【】（）《》〈〉、…\[\]<>""'()|,;\u0060\uFEFF\u200B\u200D\u2600-\u27BF\uFE0F]|[\uD83C-\uD83E][\uDC00-\uDFFF])+", Options);

    private static readonly Regex Link = new(
        """
        ^
        (?:
            (?:(?:https?://)?(?:(?:www|m)\.)?bilibili\.com/video/)?
            (?<video>BV[a-z0-9]{10}|av[1-9][0-9]{0,17})
          | (?:https?://)?(?:(?:www|m)\.)?bilibili\.com/bangumi/play/
            (?<episode>(?:ep|ss)[1-9][0-9]{0,17})
          | (?:https?://)?(?<host>b23\.tv|bili2233\.cn)/(?<code>[a-z0-9_-]{1,32})
        )
        /? (?:\?(?<query>[^#]*))? (?:\#.*)? $
        """, Options | RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace);

    // A copied message can run directly into the URL. Only allow Chinese text
    // before the scheme, never an arbitrary URL containing a nested share link.
    private static readonly Regex WeChatLink = new(
        """
        ^ (?:\#?[\u3400-\u9fff]+:?)? (?i:https?://)
        (?:
            (?i:weixin\.qq\.com)/sph/(?<code>[^/?#]+)
          | (?i:channels\.weixin\.qq\.com)/finder-preview/pages/sph
        )
        /? (?:\?(?<query>[^#]*))? (?:\#.*)? $
        """, Options | RegexOptions.IgnorePatternWhitespace);

    private static readonly Regex ShareCode = new(@"\A[A-Za-z0-9_-]{1,64}\z", Options);

    internal static bool IsWeChat(string url) =>
        url.StartsWith(WeChatPrefix, StringComparison.Ordinal) && ShareCode.IsMatch(url.AsSpan(WeChatPrefix.Length));

    // Some copied shares escape the scheme colon (https\://). Keep the host and path strict.
    private static readonly Regex DouyinLink = new(
        """
        ^ (?:(?:\#?[\u3400-\u9fff]+:?)? (?i:https?\\?://))?
        (?<host>(?i:(?:www\.|m\.|v\.)?douyin\.com|(?:www\.)?iesdouyin\.com))
        (?<path>/[^?#\\]*)? (?:\?(?<query>[^#]*))? (?:\#.*)? $
        """, Options | RegexOptions.IgnorePatternWhitespace);

    private static readonly Regex DouyinUrl = new(
        @"\Ahttps://(?:www\.douyin\.com/video/[1-9][0-9]{0,19}|v\.douyin\.com/[A-Za-z0-9_-]{1,64}/)\z", Options);

    internal static bool IsDouyin(string url) => DouyinUrl.IsMatch(url);

    private static readonly Regex XiaohongshuLink = new(
        """
        \A (?:(?:\#?[\u3400-\u9fff]+:?)? (?i:https?\\?://))?
        (?:
            (?i:xhslink\.com)/(?<code>(?:[a-z]/)?(?<key>[A-Za-z0-9_-]+))
          | (?i:(?:(?:www|m)\.)?xiaohongshu\.com)/
            (?:explore|discovery/item|search_result|user/profile/[A-Fa-f0-9]{24})/(?<note>[A-Fa-f0-9]{24})
        )
        /? (?:\?(?<query>[^#\s\\]*))? (?:\#[^\s\\]*)? \z
        """, Options | RegexOptions.IgnorePatternWhitespace);

    private static readonly Regex XiaohongshuToken = new(@"\A[A-Za-z0-9_+./~-]+={0,2}\z", Options);

    internal static bool IsXiaohongshu(string url) =>
        (url.StartsWith(XiaohongshuPrefix, StringComparison.Ordinal) ||
         url.StartsWith(XiaohongshuShortPrefix, StringComparison.Ordinal)) && ParseXiaohongshu(url) == url;

    public static IReadOnlyList<string> Parse(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            throw new FormatException("请粘贴哔哩哔哩、抖音、小红书或微信视频号链接，也可以输入 BV 号、av 号。");
        if (input.Length > MaxLength)
            throw new FormatException($"粘贴的内容过长，请分批输入，每次最多 {MaxLength} 个字符。");
        if (Uri.TryCreate(input.Trim(), UriKind.Absolute, out var page) &&
            page.Host is "bilibili.com" or "www.bilibili.com" or "m.bilibili.com" && page.AbsolutePath == "/")
            throw new FormatException("这是哔哩哔哩首页。请先打开想保存的视频，再复制播放页链接。");

        var links = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        using var reader = new StringReader(input.Replace("&amp;", "&", StringComparison.OrdinalIgnoreCase));
        int number = 0;
        bool awaitingLink = false;
        while (reader.ReadLine() is { } line)
        {
            number++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (line.Trim().StartsWith('【') && line.Trim().EndsWith('】') && !line.Contains("://"))
            {
                awaitingLink = true;
                continue;
            }
            awaitingLink = false;
            // A shared title can itself mention an ID (or the AV1 codec).
            int start = line.IndexOf("http", StringComparison.OrdinalIgnoreCase);
            if (start > 0 && line.TrimStart().StartsWith('【') && line[..start].TrimEnd().EndsWith('】'))
                line = line[start..];

            var candidates = new List<(string Url, bool BareId)>();
            bool hasCaption = line.Contains('【') || line.Contains("抖音") || line.Contains("小红书");
            foreach (var part in Separators.Split(line))
            {
                var token = part.TrimEnd('.');
                if (token.Length == 0) continue;
                var match = Link.Match(token);
                var url = match.Success ? Normalize(match, number) :
                    ParseWeChat(token, number) ?? ParseDouyin(token) ?? ParseXiaohongshu(token);
                if (url == null)
                {
                    if (token.Contains("://") || token.StartsWith("//", StringComparison.Ordinal)
                        || (token.Contains('/') && token.Contains('.') && !token.EndsWith(":/", StringComparison.Ordinal)))
                        throw new FormatException($"第 {number} 行有不支持的链接，请使用哔哩哔哩、抖音、小红书或微信视频号的视频链接。");
                    hasCaption = true;
                    continue;
                }
                candidates.Add((url, match.Success && match.Groups["video"].Success && !token.Contains('/')));
            }

            if (candidates.Count == 0)
            {
                // The app's copy action can put this instruction on a separate line.
                if (links.Count > 0 && IsXiaohongshu(links[^1]) && line.Contains("小红书") &&
                    line.Contains("复制") && line.Contains("打开")) continue;
                throw new FormatException($"第 {number} 行未找到哔哩哔哩、抖音、小红书或微信视频号链接，请检查网址、BV 号或 av 号。");
            }
            // Share captions may contain "AV1" and similar words. Keep explicit links
            // in captions, and continue accepting mixed bare IDs in plain link lists.
            bool captionedShare = hasCaption && candidates.Exists(c => IsDouyin(c.Url) || IsXiaohongshu(c.Url));
            foreach (var (url, bareId) in candidates)
            {
                if (captionedShare && bareId) continue;
                if (!seen.Add(url)) continue;
                if (links.Count == MaxLinks)
                    throw new FormatException($"一次最多添加 {MaxLinks} 个不同的链接，请分批下载。");
                links.Add(url);
            }
        }
        if (awaitingLink || links.Count == 0)
            throw new FormatException("请在分享标题后粘贴视频链接。");
        return links;
    }

    // Also used on a redirect target, where splitting the URL as a caption would be unsafe.
    internal static string? ParseXiaohongshu(string token)
    {
        var match = XiaohongshuLink.Match(token);
        if (!match.Success) return null;
        if (match.Groups["code"].Success)
            return match.Groups["key"].Length is >= 2 and <= 64 ? XiaohongshuShortPrefix + match.Groups["code"].Value : null;

        // Preserve the public note's access parameters but drop all tracking fields.
        string? access = null, source = null;
        foreach (var field in match.Groups["query"].Value.Split('&'))
        {
            var pair = field.Split('=', 2);
            var key = Uri.UnescapeDataString(pair[0]);
            if (key is not ("xsec_token" or "xsec_source")) continue;
            if (pair.Length != 2) return null;
            var value = Uri.UnescapeDataString(pair[1]);
            if (key == "xsec_token")
            {
                if (access != null || value.Length > 1024 || !XiaohongshuToken.IsMatch(value)) return null;
                access = Uri.EscapeDataString(value);
            }
            else
            {
                if (source != null || !ShareCode.IsMatch(value)) return null;
                source = value;
            }
        }
        var url = XiaohongshuPrefix + match.Groups["note"].Value.ToLowerInvariant();
        if (access != null) url += "?xsec_token=" + access;
        if (source != null) url += (access != null ? "&" : "?") + "xsec_source=" + source;
        return url;
    }

    private static string? ParseDouyin(string token)
    {
        var match = DouyinLink.Match(token);
        if (!match.Success) return null;
        var host = match.Groups["host"].Value.ToLowerInvariant();
        var path = match.Groups["path"].Value;
        if (path.EndsWith('/')) path = path[..^1];
        if (host == "v.douyin.com")
        {
            var shortLink = "https://v.douyin.com" + path + "/";
            return IsDouyin(shortLink) ? shortLink : null;
        }

        string? id = null;
        if (path.StartsWith("/share/video/", StringComparison.Ordinal))
            id = path["/share/video/".Length..];
        else if (host is "iesdouyin.com" or "www.iesdouyin.com")
            return null;
        else if (path.StartsWith("/video/", StringComparison.Ordinal))
            id = path["/video/".Length..];
        else if (path.Contains("//") || path.Split('/').Any(segment => segment is "." or ".."))
            return null;

        // The web player opens videos in a modal on search, profile and home pages.
        string? modal = null;
        foreach (var field in match.Groups["query"].Value.Split('&'))
        {
            var pair = field.Split('=', 2);
            if (Uri.UnescapeDataString(pair[0]) != "modal_id") continue;
            if (pair.Length != 2 || modal != null) return null;
            modal = Uri.UnescapeDataString(pair[1]);
        }
        if (id != null && modal != null && id != modal) return null;
        var url = "https://www.douyin.com/video/" + (id ?? modal);
        return IsDouyin(url) ? url : null;
    }

    private static string? ParseWeChat(string token, int number)
    {
        var match = WeChatLink.Match(token);
        if (!match.Success) return null;

        string id = match.Groups["code"].Value;
        if (id.Length == 0)
        {
            foreach (var field in match.Groups["query"].Value.Split('&'))
            {
                var pair = field.Split('=', 2);
                if (Uri.UnescapeDataString(pair[0]) != "id") continue;
                if (pair.Length != 2 || pair[1].Length == 0 || id.Length > 0)
                    throw new FormatException($"第 {number} 行的微信视频号链接参数有误，请重新复制分享链接。");
                id = Uri.UnescapeDataString(pair[1]);
            }
        }
        if (!ShareCode.IsMatch(id))
            throw new FormatException($"第 {number} 行的微信视频号链接缺少有效的视频标识，请重新复制分享链接。");
        return WeChatPrefix + id;
    }

    private static string Normalize(Match match, int number)
    {
        var groups = match.Groups;
        string url;
        if (groups["video"].Success)
        {
            var id = groups["video"].Value;
            var prefix = id.StartsWith("BV", StringComparison.OrdinalIgnoreCase) ? "BV" : "av";
            url = "https://www.bilibili.com/video/" + prefix + id[2..];
        }
        else if (groups["episode"].Success)
        {
            return "https://www.bilibili.com/bangumi/play/" + groups["episode"].Value.ToLowerInvariant();
        }
        else
        {
            url = "https://" + groups["host"].Value.ToLowerInvariant() + "/" + groups["code"].Value;
        }

        // Drop tracking parameters. An explicit page, including p=1, affects playlist selection.
        int? page = null;
        foreach (var field in groups["query"].Value.Split('&'))
        {
            var pair = field.Split('=', 2);
            if (!Uri.UnescapeDataString(pair[0]).Equals("p", StringComparison.OrdinalIgnoreCase)) continue;
            if (pair.Length != 2 || !int.TryParse(Uri.UnescapeDataString(pair[1]), NumberStyles.None,
                CultureInfo.InvariantCulture, out var value) || value < 1 || (page != null && page != value))
                throw new FormatException($"第 {number} 行的分 P 参数有误，请使用 p=1 这样的正整数。");
            page = value;
        }
        return page == null ? url : url + "?p=" + page.Value.ToString(CultureInfo.InvariantCulture);
    }
}
