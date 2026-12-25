using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace SteamCompanion.Core;

/// <summary>
/// Resolves public host names over DNS-over-HTTPS. This is used only by the direct
/// fallback path, so a stale hosts-file entry cannot make the application depend on
/// another local proxy being alive.
/// </summary>
public sealed class DohResolver : IDisposable
{
    private static readonly string[] Providers =
    {
        "https://dns.alidns.com/resolve?name={0}&type=A",
        "https://doh.pub/dns-query?name={0}&type=A",
    };

    private readonly HttpClient _client;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);

    public DohResolver()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(4),
        };
        _client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(5),
        };
        _client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-json"));
        _client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "SteamCompanion/1.0");
    }

    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken = default)
    {
        if (IPAddress.TryParse(host, out var literal))
        {
            return new[] { literal };
        }

        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return new[] { IPAddress.Loopback };
        }

        if (_cache.TryGetValue(host, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
        {
            return cached.Addresses;
        }

        var errors = new List<string>();
        foreach (var pattern in Providers)
        {
            try
            {
                var url = string.Format(pattern, Uri.EscapeDataString(host));
                using var response = await _client.GetAsync(url, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    errors.Add($"{new Uri(url).Host}: HTTP {(int)response.StatusCode}");
                    continue;
                }

                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var document = JsonDocument.Parse(json);
                var addresses = new List<IPAddress>();
                if (document.RootElement.TryGetProperty("Answer", out var answers) &&
                    answers.ValueKind == JsonValueKind.Array)
                {
                    foreach (var answer in answers.EnumerateArray())
                    {
                        if (answer.TryGetProperty("type", out var type) && type.TryGetInt32(out var typeNumber) &&
                            typeNumber == 1 &&
                            answer.TryGetProperty("data", out var data) &&
                            IPAddress.TryParse(data.GetString(), out var address) &&
                            !addresses.Contains(address))
                        {
                            addresses.Add(address);
                        }
                    }
                }

                if (addresses.Count > 0)
                {
                    _cache[host] = new CacheEntry(addresses, DateTimeOffset.UtcNow.AddMinutes(10));
                    return addresses;
                }

                errors.Add($"{new Uri(url).Host}: 没有 A 记录");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                errors.Add($"{new Uri(string.Format(pattern, host)).Host}: 超时");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add(ex.Message);
            }
        }

        throw new HttpRequestException($"无法解析 {host} 的公网地址（{string.Join("；", errors)}）");
    }

    public void Dispose() => _client.Dispose();

    private sealed record CacheEntry(IReadOnlyList<IPAddress> Addresses, DateTimeOffset ExpiresAt);
}
