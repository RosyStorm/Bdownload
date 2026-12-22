using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Bdownload;

internal static class BiliLinks
{
    private const int MaxLinks = 100;
    private const int MaxLength = 32 * 1024;
    private const string WeChatPrefix = "https://weixin.qq.com/sph/";
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    // Keep each URL intact so a BV code inside another site's URL is never a separate match.
    private static readonly Regex Separators = new(
        @"[\s，。！？；：“”‘’【】（）《》〈〉、…\[\]<>""'()|,;\u0060\uFEFF\u200B]+", Options);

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

    private static readonly Regex WeChatId = new(@"\A[A-Za-z0-9_-]{1,64}\z", Options);

    internal static bool IsWeChat(string url) =>
        url.StartsWith(WeChatPrefix, StringComparison.Ordinal) && WeChatId.IsMatch(url.AsSpan(WeChatPrefix.Length));

    public static IReadOnlyList<string> Parse(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            throw new FormatException("请粘贴哔哩哔哩或微信视频号链接，也可以输入 BV 号、av 号。");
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

            bool found = false;
            foreach (var part in Separators.Split(line))
            {
                var token = part.TrimEnd('.');
                var match = Link.Match(token);
                var url = match.Success ? Normalize(match, number) : ParseWeChat(token, number);
                if (url == null)
                {
                    if (token.Contains("://") || token.StartsWith("//", StringComparison.Ordinal)
                        || (token.Contains('/') && token.Contains('.')))
                        throw new FormatException($"第 {number} 行有不支持的链接，请使用哔哩哔哩视频页、番剧播放页、短链接或微信视频号分享链接。");
                    continue;
                }

                found = true;
                if (!seen.Add(url)) continue;
                if (links.Count == MaxLinks)
                    throw new FormatException($"一次最多添加 {MaxLinks} 个不同的链接，请分批下载。");
                links.Add(url);
            }
            if (!found)
                throw new FormatException($"第 {number} 行未找到哔哩哔哩或微信视频号链接，请检查网址、BV 号或 av 号。");
        }
        if (awaitingLink || links.Count == 0)
            throw new FormatException("请在分享标题后粘贴视频链接。");
        return links;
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
        if (!WeChatId.IsMatch(id))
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
