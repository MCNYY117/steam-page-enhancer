using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace SteamCompanion.Core;

/// <summary>
/// Sends read-only Steam requests. Normal requests go straight to a DoH-resolved
/// origin (not through a hosts-file redirect), with an optional system-network
/// fallback. steamcommunity.com prefers the system network first because in some
/// regions direct connections are blocked while a separately installed accelerator
/// or VPN may be able to reach it.
/// </summary>
public sealed class SmartHttpClient : IDisposable
{
    private readonly HttpClient _systemClient;
    private readonly HttpClient _directClient;
    private readonly DohResolver _resolver;
    private readonly bool _enableSystemFallback;

    public SmartHttpClient(bool enableSystemFallback = true)
    {
        _enableSystemFallback = enableSystemFallback;
        _resolver = new DohResolver();

        var systemHandler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 8,
            UseCookies = true,
            UseProxy = true,
            ConnectTimeout = TimeSpan.FromSeconds(6),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };

        var directHandler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 8,
            UseCookies = true,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(6),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = ConnectDirectAsync,
        };

        _systemClient = CreateClient(systemHandler);
        _directClient = CreateClient(directHandler);
    }

    private static HttpClient CreateClient(SocketsHttpHandler handler)
    {
        var client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(28),
        };
        return client;
    }

    private async ValueTask<Stream> ConnectDirectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = await _resolver.ResolveAsync(host, cancellationToken).ConfigureAwait(false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        Exception? lastError = null;
        foreach (var address in addresses.Take(3))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,
            };
            try
            {
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, timeout.Token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                socket.Dispose();
                lastError = ex;
                if (timeout.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        throw new HttpRequestException($"无法直连 {host}（{lastError?.Message ?? "没有可用地址"}）", lastError);
    }

    /// <summary>
    /// Sends a request and transparently retries on the other network path when the
    /// first path is unavailable or reports a transient server error.
    /// </summary>
    public async Task<HttpResponseMessage> SendAsync(
        Func<HttpRequestMessage> requestFactory,
        CancellationToken cancellationToken = default,
        HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead)
    {
        string host;
        using (var probe = requestFactory())
        {
            if (probe.RequestUri is null)
            {
                throw new ArgumentException("Request URI is missing.", nameof(requestFactory));
            }

            host = probe.RequestUri.Host;
        }

        var systemFirst = host.EndsWith("steamcommunity.com", StringComparison.OrdinalIgnoreCase);
        var useSystemFirst = systemFirst;
        var attempts = new List<(HttpClient Client, bool UseSystem)>
        {
            useSystemFirst ? (_systemClient, true) : (_directClient, false),
        };
        if (_enableSystemFallback && useSystemFirst)
        {
            attempts.Add((_directClient, false));
        }
        else if (_enableSystemFallback)
        {
            attempts.Add((_systemClient, true));
        }

        var errors = new List<string>();
        foreach (var (client, useSystem) in attempts)
        {
            using var request = requestFactory();
            request.Headers.TryAddWithoutValidation("User-Agent", "SteamCompanion/1.0 (Windows desktop utility)");
            request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.7");

            try
            {
                var response = await client.SendAsync(request, completionOption, cancellationToken)
                    .ConfigureAwait(false);
                if (response.IsSuccessStatusCode || !IsTransient(response.StatusCode))
                {
                    response.RequestMessage!.Options.Set(
                        new HttpRequestOptionsKey<string>("SteamCompanion.Route"),
                        useSystem ? "system" : "direct");
                    return response;
                }

                errors.Add($"{(useSystem ? "系统网络" : "直连")}: HTTP {(int)response.StatusCode}");
                response.Dispose();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                errors.Add($"{(useSystem ? "系统网络" : "直连")}: 超时");
            }
            catch (HttpRequestException ex)
            {
                errors.Add($"{(useSystem ? "系统网络" : "直连")}: {Shorten(ex.Message)}");
            }
        }

        var details = string.Join("；", errors);
        var hint = host.EndsWith("steamcommunity.com", StringComparison.OrdinalIgnoreCase)
            ? "当前网络无法打开 Steam 社区。可配置可用的系统代理/VPN 后重试。"
            : "请检查网络连接后重试。";
        throw new SteamNetworkException($"无法访问 {host}。{hint}", details);
    }

    public async Task<string> GetStringAsync(string url, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<byte[]> GetBytesAsync(string url, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken = default)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string body = string.Empty;
        try
        {
            body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The status code is enough for the user-facing error.
        }

        body = body.Length > 300 ? body[..300] : body;
        throw new UserFacingException($"服务返回 HTTP {(int)response.StatusCode}。{body}".Trim());
    }

    public void Dispose()
    {
        _systemClient.Dispose();
        _directClient.Dispose();
        _resolver.Dispose();
    }

    private static bool IsTransient(HttpStatusCode statusCode)
    {
        var code = (int)statusCode;
        return code is 408 or 425 or 429 or 500 or 502 or 503 or 504;
    }

    private static string Shorten(string value) => value.Length <= 180 ? value : value[..180] + "…";
}
