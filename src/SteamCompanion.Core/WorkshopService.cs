using System.Net;
using System.Text.RegularExpressions;

namespace SteamCompanion.Core;

public sealed partial class WorkshopService
{
    private readonly SmartHttpClient _http;

    public WorkshopService(SmartHttpClient http)
    {
        _http = http;
    }

    /// <summary>Accepts a Steam Workshop URL, a steam:// link, or a bare numeric ID.</summary>
    public static long? ParseWorkshopId(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var text = input.Trim();
        if (text.All(char.IsDigit) && long.TryParse(text, out var direct) && direct > 0)
        {
            return direct;
        }

        foreach (var pattern in IdPatterns())
        {
            var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Success && long.TryParse(match.Groups["id"].Value, out var id) && id > 0)
            {
                return id;
            }
        }

        return null;
    }

    public async Task<WorkshopItem> FetchAsync(string input, CancellationToken cancellationToken = default)
    {
        var id = ParseWorkshopId(input)
            ?? throw new UserFacingException("没有识别到工坊物品 ID。请粘贴创意工坊链接，或直接输入数字 ID。");

        var sourceUrl = $"https://steamcommunity.com/sharedfiles/filedetails/?id={id}";
        var requestUrl = $"{sourceUrl}&l=schinese";
        using var response = await _http.SendAsync(
            () => new HttpRequestMessage(HttpMethod.Get, requestUrl),
            cancellationToken).ConfigureAwait(false);

        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            throw new UserFacingException("未找到这个创意工坊物品，可能已下架或 ID 有误。");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new UserFacingException($"Steam 社区返回 HTTP {(int)response.StatusCode}，暂时无法读取这个工坊页面。");
        }

        var html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var parsed = ParsePage(id, html, sourceUrl);
        return parsed;
    }

    public static WorkshopItem ParsePage(long id, string html, string? sourceUrl = null)
    {
        var title = ExtractTitle(html, id);
        var images = ExtractScreenshotUrls(html);
        return new WorkshopItem(
            id,
            title,
            sourceUrl ?? $"https://steamcommunity.com/sharedfiles/filedetails/?id={id}",
            images);
    }

    private static List<WorkshopImage> ExtractScreenshotUrls(string html)
    {
        var result = new List<WorkshopImage>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var pattern in ScreenshotPairPatterns())
        {
            foreach (Match match in Regex.Matches(html, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline))
            {
                AddImage(result, seen, match.Groups["preview"].Value, match.Groups["url"].Value);
            }
        }

        if (result.Count == 0)
        {
            // Fallback for a page layout that keeps the URL array but drops previewid.
            var marker = html.IndexOf("rgFullScreenshotURLs", StringComparison.OrdinalIgnoreCase);
            if (marker >= 0)
            {
                var end = html.IndexOf("];", marker, StringComparison.Ordinal);
                var block = end > marker ? html[marker..(end + 2)] : html[marker..];
                var index = 0;
                foreach (Match match in Regex.Matches(
                             block,
                             @"['""]url['""]\s*:\s*['""](?<url>https?://[^'""]+)['""]",
                             RegexOptions.IgnoreCase))
                {
                    AddImage(result, seen, $"img-{++index}", match.Groups["url"].Value);
                }
            }
        }

        return result;
    }

    private static void AddImage(List<WorkshopImage> result, HashSet<string> seen, string previewId, string rawUrl)
    {
        var url = WebUtility.HtmlDecode(rawUrl).Replace("\\/", "/").Trim();
        if (url.StartsWith("//", StringComparison.Ordinal))
        {
            url = "https:" + url;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !seen.Add(url))
        {
            return;
        }

        result.Add(new WorkshopImage(previewId, url, MakeThumbnailUrl(url)));
    }

    public static string MakeThumbnailUrl(string originalUrl)
    {
        if (!Uri.TryCreate(originalUrl, UriKind.Absolute, out var uri))
        {
            return originalUrl;
        }

        var builder = new UriBuilder(uri);
        var query = builder.Query.TrimStart('?');
        var parts = query.Split('&', StringSplitOptions.RemoveEmptyEntries).ToList();
        SetQuery(parts, "imw", "640");
        SetQuery(parts, "imh", "360");
        builder.Query = string.Join("&", parts);
        return builder.Uri.AbsoluteUri;
    }

    private static void SetQuery(List<string> parts, string key, string value)
    {
        var found = false;
        for (var i = 0; i < parts.Count; i++)
        {
            if (parts[i].StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
            {
                parts[i] = $"{key}={value}";
                found = true;
            }
        }

        if (!found)
        {
            parts.Add($"{key}={value}");
        }
    }

    private static string ExtractTitle(string html, long id)
    {
        var meta = Regex.Match(
            html,
            @"<meta[^>]+property\s*=\s*['""]og:title['""][^>]+content\s*=\s*['""](?<value>[^'""]+)['""]",
            RegexOptions.IgnoreCase);
        var title = meta.Success ? meta.Groups["value"].Value : string.Empty;

        if (string.IsNullOrWhiteSpace(title))
        {
            var tag = Regex.Match(html, @"<title[^>]*>(?<value>.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (tag.Success)
            {
                title = tag.Groups["value"].Value;
            }
        }

        title = WebUtility.HtmlDecode(Regex.Replace(title, @"\s+", " ")).Trim();
        var separator = title.LastIndexOf("::", StringComparison.Ordinal);
        if (separator >= 0 && separator + 2 < title.Length)
        {
            title = title[(separator + 2)..].Trim();
        }

        if (string.IsNullOrWhiteSpace(title) || title.Contains("<", StringComparison.Ordinal))
        {
            return $"工坊物品 {id}";
        }

        return title;
    }

    [GeneratedRegex(@"(?:[?&]id=|filedetails/\?id=|CommunityFilePage/)(?<id>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex PrimaryIdPattern();

    private static IEnumerable<string> IdPatterns()
    {
        yield return PrimaryIdPattern().ToString();
        yield return @"/sharedfiles/filedetails/(?<id>\d+)";
        yield return @"[?&]id=(?<id>\d+)";
    }

    private static IEnumerable<string> ScreenshotPairPatterns()
    {
        // Steam currently emits: { 'previewid' : '123', 'url': 'https://...' }
        yield return @"\{[^{}]*?['""]previewid['""]\s*:\s*['""](?<preview>\d+)['""][^{}]*?['""]url['""]\s*:\s*['""](?<url>[^'""]+)['""][^{}]*?\}";
    }
}
