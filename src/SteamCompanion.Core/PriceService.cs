using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SteamCompanion.Core;

public sealed partial class PriceService
{
    private readonly SmartHttpClient _http;

    public PriceService(SmartHttpClient http)
    {
        _http = http;
    }

    public static PriceQueryTarget? ParseTarget(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var text = input.Trim();
        if (text.All(char.IsDigit) && long.TryParse(text, out var plainId) && plainId > 0)
        {
            return new PriceQueryTarget(plainId, PriceEntryKind.App);
        }

        var match = Regex.Match(
            text,
            @"(?:store\.steampowered\.com)?/(?<kind>app|sub|bundle)/(?<id>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (match.Success && long.TryParse(match.Groups["id"].Value, out var id) && id > 0)
        {
            var kind = match.Groups["kind"].Value.ToLowerInvariant() switch
            {
                "sub" => PriceEntryKind.Sub,
                "bundle" => PriceEntryKind.Bundle,
                _ => PriceEntryKind.App,
            };
            return new PriceQueryTarget(id, kind);
        }

        return null;
    }

    public async Task<IReadOnlyList<AppSearchResult>> SearchAppsAsync(
        string query,
        string country,
        CancellationToken cancellationToken = default)
    {
        country = NormalizeCountry(country);
        var url = $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(query.Trim())}&l=schinese&cc={country}";
        var json = await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        var results = new List<AppSearchResult>();
        if (!document.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return results;
        }

        foreach (var item in items.EnumerateArray())
        {
            if (!TryGetInt64(item, "id", out var id) ||
                !item.TryGetProperty("name", out var nameValue) ||
                nameValue.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var image = item.TryGetProperty("tiny_image", out var imageValue) && imageValue.ValueKind == JsonValueKind.String
                ? imageValue.GetString()
                : null;
            results.Add(new AppSearchResult(id, nameValue.GetString() ?? string.Empty, image));
            if (results.Count >= 8)
            {
                break;
            }
        }

        return results;
    }

    public async Task<PriceQuote> LookupAsync(
        PriceQueryTarget target,
        string country,
        CancellationToken cancellationToken = default)
    {
        country = NormalizeCountry(country);
        var (priceJson, responseStatus) = await RequestPricesAsync(target, country, cancellationToken).ConfigureAwait(false);
        if (responseStatus == HttpStatusCode.NotFound)
        {
            throw new UserFacingException("价格库没有收录这个条目。");
        }

        if (responseStatus == HttpStatusCode.TooManyRequests)
        {
            throw new UserFacingException("价格服务请求过于频繁，请稍等一分钟再试。");
        }

        if ((int)responseStatus >= 400)
        {
            throw new UserFacingException($"价格服务返回 HTTP {(int)responseStatus}。");
        }

        PricePoint? current = null;
        PricePoint? lowest = null;
        var bundled = 0;
        string? historyUrl = null;
        string? infoUrl = null;

        using (var document = JsonDocument.Parse(priceJson))
        {
            if (!document.RootElement.TryGetProperty("prices", out var prices) ||
                prices.ValueKind != JsonValueKind.Object)
            {
                throw new UserFacingException("价格服务返回了无法识别的数据。");
            }

            if (!TryFindPriceEntry(prices, target, out var info))
            {
                throw new UserFacingException("价格库暂未收录这个条目的 Steam 历史价格。");
            }

            if (info.ValueKind == JsonValueKind.Object)
            {
                current = ParsePoint(info, "current");
                lowest = ParsePoint(info, "lowest");
                bundled = GetInt(info, "bundled") ?? 0;
                if (info.TryGetProperty("urls", out var urls) && urls.ValueKind == JsonValueKind.Object)
                {
                    historyUrl = GetString(urls, "history");
                    infoUrl = GetString(urls, "info");
                }
            }
        }

        var meta = await GetMetaAsync(target, country, cancellationToken).ConfigureAwait(false);
        var name = string.IsNullOrWhiteSpace(meta.Name)
            ? $"{KindDisplayName(target.Kind)} #{target.Id}"
            : meta.Name!;

        return new PriceQuote(
            target,
            country,
            name,
            current,
            lowest,
            bundled,
            historyUrl,
            infoUrl,
            meta.ImageUrl,
            target.StoreUrl);
    }

    /// <summary>
    /// Fetches the raw "prices" object for a Steam store page. The page injector
    /// uses one request for all of a page's packages/bundles; its script then only
    /// renders the entries that actually correspond to visible purchase inputs.
    /// </summary>
    public async Task<string> FetchPagePricesJsonAsync(
        PriceQueryTarget pageTarget,
        IEnumerable<long> subIds,
        IEnumerable<long> bundleIds,
        string country,
        CancellationToken cancellationToken = default)
    {
        country = NormalizeCountry(country);
        var subs = subIds
            .Append(pageTarget.Kind == PriceEntryKind.Sub ? pageTarget.Id : 0)
            .Where(id => id > 0)
            .Distinct()
            .Take(40)
            .ToArray();
        var bundles = bundleIds
            .Append(pageTarget.Kind == PriceEntryKind.Bundle ? pageTarget.Id : 0)
            .Where(id => id > 0)
            .Distinct()
            .Take(40)
            .ToArray();

        var payload = new PriceRequestPayload
        {
            Country = country,
            Apps = pageTarget.Kind == PriceEntryKind.App ? new[] { pageTarget.Id } : Array.Empty<long>(),
            Subs = subs,
            Bundles = bundles,
            Voucher = true,
            Shops = new[] { 61 },
        };
        var json = JsonSerializer.Serialize(payload);
        using var response = await _http.SendAsync(
            () => new HttpRequestMessage(HttpMethod.Post, "https://api.augmentedsteam.com/prices/v2")
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            },
            cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new UserFacingException("价格服务请求过于频繁，请稍等一分钟再重试。");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new UserFacingException($"价格服务返回 HTTP {(int)response.StatusCode}。");
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("prices", out var prices) ||
            prices.ValueKind != JsonValueKind.Object)
        {
            throw new UserFacingException("价格服务返回了无法识别的数据。");
        }

        return prices.GetRawText();
    }

    private async Task<(string Json, HttpStatusCode Status)> RequestPricesAsync(
        PriceQueryTarget target,
        string country,
        CancellationToken cancellationToken)
    {
        var payload = new PriceRequestPayload
        {
            Country = country,
            Apps = target.Kind == PriceEntryKind.App ? new[] { target.Id } : Array.Empty<long>(),
            Subs = target.Kind == PriceEntryKind.Sub ? new[] { target.Id } : Array.Empty<long>(),
            Bundles = target.Kind == PriceEntryKind.Bundle ? new[] { target.Id } : Array.Empty<long>(),
            Voucher = true,
            Shops = new[] { 61 },
        };
        var json = JsonSerializer.Serialize(payload);

        using var response = await _http.SendAsync(
            () => new HttpRequestMessage(HttpMethod.Post, "https://api.augmentedsteam.com/prices/v2")
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            },
            cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return (body, response.StatusCode);
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return (body, response.StatusCode);
        }

        if (!response.IsSuccessStatusCode)
        {
            return (body, response.StatusCode);
        }

        return (body, response.StatusCode);
    }

    private async Task<(string? Name, string? ImageUrl)> GetMetaAsync(
        PriceQueryTarget target,
        string country,
        CancellationToken cancellationToken)
    {
        if (target.Kind == PriceEntryKind.App)
        {
            try
            {
                var url = $"https://store.steampowered.com/api/appdetails?appids={target.Id}&cc={country}&l=schinese";
                var json = await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.TryGetProperty(target.Id.ToString(CultureInfo.InvariantCulture), out var entry) &&
                    entry.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True &&
                    entry.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                {
                    return (GetString(data, "name"), GetString(data, "header_image") ?? GetString(data, "capsule_image"));
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The price result is still useful if the optional store metadata lookup fails.
            }
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var url = $"{target.StoreUrl}?cc={country}&l=schinese";
            using var response = await _http.SendAsync(
                () => new HttpRequestMessage(HttpMethod.Get, url),
                cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (null, null);
            }

            var html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var titleMatch = Regex.Match(html, @"<title[^>]*>(?<value>.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var title = titleMatch.Success ? WebUtility.HtmlDecode(titleMatch.Groups["value"].Value).Trim() : null;
            if (!string.IsNullOrEmpty(title))
            {
                title = Regex.Replace(title, @"\s+(on|在)\s+Steam.*$", "", RegexOptions.IgnoreCase).Trim();
            }

            var imageMatch = Regex.Match(
                html,
                @"<meta[^>]+property\s*=\s*['""]og:image['""][^>]+content\s*=\s*['""](?<value>[^'""]+)['""]",
                RegexOptions.IgnoreCase);
            var image = imageMatch.Success ? WebUtility.HtmlDecode(imageMatch.Groups["value"].Value) : null;
            return (string.IsNullOrWhiteSpace(title) ? null : title, image);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, null);
        }
    }

    private static bool TryFindPriceEntry(JsonElement prices, PriceQueryTarget target, out JsonElement info)
    {
        info = default;
        var preferred = $"{target.KindKey}/{target.Id}";
        if (prices.TryGetProperty(preferred, out info))
        {
            return true;
        }

        foreach (var property in prices.EnumerateObject())
        {
            if (property.Name.EndsWith("/" + target.Id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) &&
                property.Name.StartsWith(target.KindKey + "/", StringComparison.OrdinalIgnoreCase))
            {
                info = property.Value;
                return true;
            }
        }

        return false;
    }

    private static PricePoint? ParsePoint(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var element) || element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var price = ParseMoney(element, "price");
        if (price is null)
        {
            return null;
        }

        var regular = ParseMoney(element, "regular") ?? price;
        var shopName = "Steam";
        if (element.TryGetProperty("shop", out var shop) && shop.ValueKind == JsonValueKind.Object)
        {
            shopName = GetString(shop, "name") ?? shopName;
        }

        DateTimeOffset? timestamp = null;
        var timestampText = GetString(element, "timestamp");
        if (DateTimeOffset.TryParse(
                timestampText,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsedTimestamp))
        {
            timestamp = parsedTimestamp;
        }

        return new PricePoint(price, regular, GetInt(element, "cut") ?? 0, timestamp, shopName);
    }

    private static Money? ParseMoney(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var price) || price.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        decimal amount;
        if (price.TryGetProperty("amount", out var amountValue) && amountValue.TryGetDecimal(out var parsedAmount))
        {
            amount = parsedAmount;
        }
        else if (price.TryGetProperty("amountInt", out var amountIntValue) && amountIntValue.TryGetInt64(out var amountInt))
        {
            amount = amountInt / 100m;
        }
        else
        {
            return null;
        }

        return new Money(amount, GetString(price, "currency") ?? "CNY");
    }

    private static string? GetString(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    private static int? GetInt(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.TryGetInt32(out var number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var decimalNumber))
        {
            return (int)decimalNumber;
        }

        return null;
    }

    private static bool TryGetInt64(JsonElement element, string name, out long value)
    {
        value = 0;
        if (!element.TryGetProperty(name, out var property))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.Number)
        {
            return property.TryGetInt64(out value);
        }

        return property.ValueKind == JsonValueKind.String && long.TryParse(property.GetString(), out value);
    }

    private static string NormalizeCountry(string country)
    {
        var normalized = (country ?? string.Empty).Trim().ToLowerInvariant();
        if (!Regex.IsMatch(normalized, "^[a-z]{2}$"))
        {
            throw new UserFacingException("价格区域代码无效。");
        }

        return normalized;
    }

    private static string KindDisplayName(PriceEntryKind kind) => kind switch
    {
        PriceEntryKind.Sub => "Sub",
        PriceEntryKind.Bundle => "Bundle",
        _ => "App",
    };

    private sealed class PriceRequestPayload
    {
        [System.Text.Json.Serialization.JsonPropertyName("country")]
        public string Country { get; set; } = "cn";

        [System.Text.Json.Serialization.JsonPropertyName("apps")]
        public long[] Apps { get; set; } = Array.Empty<long>();

        [System.Text.Json.Serialization.JsonPropertyName("subs")]
        public long[] Subs { get; set; } = Array.Empty<long>();

        [System.Text.Json.Serialization.JsonPropertyName("bundles")]
        public long[] Bundles { get; set; } = Array.Empty<long>();

        [System.Text.Json.Serialization.JsonPropertyName("voucher")]
        public bool Voucher { get; set; } = true;

        [System.Text.Json.Serialization.JsonPropertyName("shops")]
        public int[] Shops { get; set; } = { 61 };
    }
}
