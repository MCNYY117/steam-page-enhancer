using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using SteamCompanion.Core;

namespace SteamCompanion;

public sealed record ActivityEntry(DateTimeOffset Time, string Kind, string Text);

public sealed class InjectorSnapshot
{
    public bool SteamRunning { get; init; }
    public bool CefMarkerPresent { get; init; }
    public bool CdpAvailable { get; init; }
    public int AllowedPageCount { get; init; }
    public int AttachedPageCount { get; init; }
    public int WorkshopFixCount { get; init; }
    public int PricePageCount { get; init; }
    public int PriceLabelCount { get; init; }
    public string StateCode { get; init; } = "Starting";
    public string StateTitle { get; init; } = "正在启动…";
    public string StateDetail { get; init; } = "正在检查 Steam 客户端。";
    public string? LastError { get; init; }
    public IReadOnlyList<ActivityEntry> Activities { get; init; } = Array.Empty<ActivityEntry>();
}

internal enum PageKind
{
    None,
    Store,
    Workshop,
}

internal sealed record TargetTickResult(
    bool WorkshopCalled = false,
    bool PriceApplied = false,
    bool NewStorePage = false,
    int LabelsAdded = 0,
    string? ActivityText = null,
    string? Error = null);

/// <summary>
/// Watches Steam's loopback CEF debugging endpoint. For every applicable page it
/// connects over WebSocket, evaluates a small JavaScript helper, and injects either
/// the Workshop image initializer or the historical-price panel into the real Steam
/// in-client browser DOM. It only needs Steam's local CEF endpoint and the public
/// Steam / Augmented Steam data endpoints.
/// </summary>
internal sealed class SteamInjectorService : IDisposable
{
    internal static readonly Regex StoreTargetRegex = new(
        @"^https?://store\.steampowered\.com/(?<kind>app|sub|bundle)/(?<id>\d+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly PriceService _priceService;
    private readonly HttpClient _cdpListClient;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, TargetSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _lastTargetErrors = new(StringComparer.Ordinal);
    private readonly LinkedList<ActivityEntry> _activities = new();
    private readonly string? _markerPath;
    private readonly bool _canAutoRestoreMarker;
    private DateTimeOffset _lastMarkerRestoreAttempt = DateTimeOffset.MinValue;
    private Task? _loop;
    private InjectorSnapshot _snapshot = new();
    private bool _disposed;
    private bool _lastSteamRunning;
    private DateTimeOffset _lastSteamCheck = DateTimeOffset.MinValue;
    private int _workshopFixCount;
    private int _pricePageCount;
    private int _priceLabelCount;
    private string? _lastError;
    private int _lastSleepMilliseconds = 900;

    public SteamInjectorService(PriceService priceService)
    {
        _priceService = priceService;
        _markerPath = SteamEnvironment.CefMarkerPath;
        _canAutoRestoreMarker = File.Exists(Path.Combine(AppContext.BaseDirectory, "cef-marker-owned.flag"));
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromMilliseconds(900),
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        };
        _cdpListClient = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(1600) };
    }

    public InjectorSnapshot GetSnapshot() => Volatile.Read(ref _snapshot);

    public void Start()
    {
        if (_loop is not null)
        {
            return;
        }

        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        AppLog.Info("Steam injector loop started.");
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await PollOnceAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    AppLog.Error("Injector poll failed.", ex);
                    await CloseAllSessionsAsync().ConfigureAwait(false);
                    _lastError = "注入循环发生错误，正在自动重试：" + ex.Message;
                    Publish("Error", "注入服务出现错误，正在重试", "程序会自动重试；如果长时间未恢复，可重启本程序或 Steam。",
                        _lastSteamRunning, IsMarkerPresent(), cdpAvailable: false, allowedCount: 0);
                    _lastSleepMilliseconds = 1500;
                }

                try
                {
                    await Task.Delay(_lastSleepMilliseconds, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        finally
        {
            await CloseAllSessionsAsync().ConfigureAwait(false);
            AppLog.Info("Steam injector loop stopped.");
        }
    }

    private async Task PollOnceAsync(CancellationToken cancellationToken)
    {
        var markerPresent = IsMarkerPresent();
        if (!markerPresent)
        {
            markerPresent = TryRestoreMarkerIfOwned();
        }

        var steamRunning = IsSteamRunningCached();

        string listJson;
        try
        {
            listJson = await _cdpListClient.GetStringAsync(SteamEnvironment.CdpBaseUrl + "/json/list", cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            await CloseAllSessionsAsync().ConfigureAwait(false);
            _lastSleepMilliseconds = 900;
            if (!steamRunning)
            {
                Publish("SteamOffline", "Steam 未运行", "启动 Steam 后，这里会自动连接并载入增强。",
                    steamRunning, markerPresent, cdpAvailable: false, allowedCount: 0);
            }
            else if (!markerPresent)
            {
                Publish("MarkerMissing", "Steam 网页调试入口未启用",
                    "点击下方“启用并重启 Steam”。只需执行一次，之后本程序会在后台自动载入两项增强。",
                    steamRunning, markerPresent, cdpAvailable: false, allowedCount: 0);
            }
            else
            {
                Publish("WaitingCdp", "正在等待 Steam 的本地调试端口…",
                    "若 Steam 已启动仍停在这里，请点击“重启 Steam”。Steam 刚启动时通常只需等待几秒。",
                    steamRunning, markerPresent, cdpAvailable: false, allowedCount: 0);
            }

            return;
        }

        Dictionary<string, TargetInfo> targets;
        try
        {
            targets = ParseAllowedTargets(listJson);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            await CloseAllSessionsAsync().ConfigureAwait(false);
            _lastError = "本机 8080 端口返回的不是 Steam 调试数据，可能被其他程序占用。";
            Publish("Error", "Steam 调试端口返回异常", _lastError,
                steamRunning, markerPresent, cdpAvailable: false, allowedCount: 0);
            _lastSleepMilliseconds = 1500;
            return;
        }

        foreach (var staleId in _sessions.Keys.Where(id => !targets.ContainsKey(id)).ToList())
        {
            await RemoveSessionAsync(staleId).ConfigureAwait(false);
        }

        foreach (var pair in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = pair.Value;
            if (!_sessions.TryGetValue(target.Id, out var session))
            {
                session = new TargetSession(target.Id, target.WebSocketUrl, _priceService);
                try
                {
                    await session.ConnectAsync(cancellationToken).ConfigureAwait(false);
                    _sessions[target.Id] = session;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    await session.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
                catch (Exception ex)
                {
                    AppLog.Error($"Connecting to Steam CEF target {target.Id} failed.", ex);
                    await session.DisposeAsync().ConfigureAwait(false);
                    _lastError = "连接 Steam 页面失败，正在自动重试。";
                    continue;
                }
            }

            try
            {
                var tick = await session.TickAsync(target.Kind, cancellationToken).ConfigureAwait(false);
                ApplyTickResult(target.Id, tick);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLog.Info($"Steam CEF target {target.Id} disconnected or failed: {ex.Message}");
                await RemoveSessionAsync(target.Id).ConfigureAwait(false);
            }
        }

        var allowedCount = targets.Count;
        if (allowedCount == 0)
        {
            Publish("ConnectedIdle", "已连接 Steam · 等待打开商店或工坊页面",
                "在 Steam 内置浏览器打开商店游戏页或创意工坊物品页，两项增强会自动载入，无需刷新或安装脚本。",
                steamRunning, markerPresent, cdpAvailable: true, allowedCount);
            _lastSleepMilliseconds = 800;
        }
        else
        {
            Publish("Enhancing", $"已连接 Steam · 当前有 {allowedCount} 个适用网页",
                "已自动检查并载入增强；在 Steam 里切换页面后会继续自动生效。",
                steamRunning, markerPresent, cdpAvailable: true, allowedCount);
            _lastSleepMilliseconds = 500;
        }
    }

    private void ApplyTickResult(string targetId, TargetTickResult tick)
    {
        if (tick.WorkshopCalled)
        {
            _workshopFixCount++;
            AddActivity("workshop", tick.ActivityText ?? "已修复创意工坊预览大图");
            _lastError = null;
            _lastTargetErrors.Remove(targetId);
        }

        if (tick.PriceApplied)
        {
            if (tick.NewStorePage)
            {
                _pricePageCount++;
            }

            _priceLabelCount += tick.LabelsAdded;
            AddActivity("price", tick.ActivityText ?? "已写入 Steam 历史最低价标签");
            _lastError = null;
            _lastTargetErrors.Remove(targetId);
        }

        if (!string.IsNullOrWhiteSpace(tick.Error) &&
            (!_lastTargetErrors.TryGetValue(targetId, out var prior) || prior != tick.Error))
        {
            _lastTargetErrors[targetId] = tick.Error!;
            _lastError = tick.Error;
            AddActivity("error", tick.Error!);
        }
    }

    private void Publish(
        string stateCode,
        string stateTitle,
        string stateDetail,
        bool steamRunning,
        bool markerPresent,
        bool cdpAvailable,
        int allowedCount)
    {
        Volatile.Write(ref _snapshot, BuildSnapshot(
            stateCode, stateTitle, stateDetail, steamRunning, markerPresent,
            cdpAvailable, allowedCount, _sessions.Count));
    }

    private InjectorSnapshot BuildSnapshot(
        string stateCode,
        string stateTitle,
        string stateDetail,
        bool steamRunning,
        bool markerPresent,
        bool cdpAvailable,
        int allowedCount,
        int attachedCount)
    {
        return new InjectorSnapshot
        {
            SteamRunning = steamRunning,
            CefMarkerPresent = markerPresent,
            CdpAvailable = cdpAvailable,
            AllowedPageCount = allowedCount,
            AttachedPageCount = attachedCount,
            WorkshopFixCount = _workshopFixCount,
            PricePageCount = _pricePageCount,
            PriceLabelCount = _priceLabelCount,
            StateCode = stateCode,
            StateTitle = stateTitle,
            StateDetail = stateDetail,
            LastError = _lastError,
            Activities = _activities.ToArray(),
        };
    }

    private void AddActivity(string kind, string text)
    {
        _activities.AddFirst(new ActivityEntry(DateTimeOffset.Now, kind, text));
        while (_activities.Count > 8)
        {
            _activities.RemoveLast();
        }
    }

    private bool IsMarkerPresent() => _markerPath is not null && File.Exists(_markerPath);

    /// <summary>
    /// Steam updates can occasionally clear files in its install directory. When
    /// this installation owns the debug marker, put it back automatically. Steam
    /// is never killed or restarted here; if it is already running, the UI tells
    /// the user to restart it.
    /// </summary>
    private bool TryRestoreMarkerIfOwned()
    {
        if (!_canAutoRestoreMarker || _markerPath is null)
        {
            return false;
        }

        var now = DateTimeOffset.UtcNow;
        if (now - _lastMarkerRestoreAttempt < TimeSpan.FromSeconds(15))
        {
            return false;
        }

        _lastMarkerRestoreAttempt = now;
        try
        {
            var directory = Path.GetDirectoryName(_markerPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(_markerPath, string.Empty);
            AppLog.Info("Restored missing Steam CEF debug marker automatically.");
            AddActivity("info", "检测到 Steam 调试标记缺失，已自动恢复；如 Steam 正在运行，请重启 Steam 使其生效。");
            return File.Exists(_markerPath);
        }
        catch (Exception ex)
        {
            AppLog.Error("Restoring the Steam CEF debug marker failed.", ex);
            _lastError = "Steam 调试标记缺失且自动恢复失败：" + ex.Message;
            return false;
        }
    }

    private bool IsSteamRunningCached()
    {
        var now = DateTimeOffset.UtcNow;
        if (now - _lastSteamCheck < TimeSpan.FromSeconds(1.5))
        {
            return _lastSteamRunning;
        }

        _lastSteamRunning = SteamEnvironment.IsSteamRunning();
        _lastSteamCheck = now;
        return _lastSteamRunning;
    }

    private static Dictionary<string, TargetInfo> ParseAllowedTargets(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("CDP /json/list 返回的不是数组。");
        }

        var targets = new Dictionary<string, TargetInfo>(StringComparer.Ordinal);
        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (!element.TryGetProperty("id", out var idElement) ||
                !element.TryGetProperty("type", out var typeElement) ||
                typeElement.GetString() != "page" ||
                !element.TryGetProperty("url", out var urlElement) ||
                !element.TryGetProperty("webSocketDebuggerUrl", out var wsElement))
            {
                continue;
            }

            var id = idElement.GetString();
            var url = urlElement.GetString();
            var ws = wsElement.GetString();
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(ws))
            {
                continue;
            }

            var kind = ClassifyUrl(url);
            if (kind != PageKind.None)
            {
                targets[id] = new TargetInfo(id, kind, ws!);
            }
        }

        return targets;
    }

    internal static PageKind ClassifyUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return PageKind.None;
        }

        if (uri.Host.Equals("store.steampowered.com", StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(uri.AbsolutePath, @"^/(app|sub|bundle)/\d+", RegexOptions.IgnoreCase))
        {
            return PageKind.Store;
        }

        if ((uri.Host.Equals("steamcommunity.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.Equals("www.steamcommunity.com", StringComparison.OrdinalIgnoreCase)) &&
            Regex.IsMatch(uri.AbsolutePath, @"^/(sharedfiles|workshop)/filedetails/?$", RegexOptions.IgnoreCase))
        {
            return PageKind.Workshop;
        }

        return PageKind.None;
    }

    private async Task RemoveSessionAsync(string targetId)
    {
        if (_sessions.Remove(targetId, out var session))
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }

        _lastTargetErrors.Remove(targetId);
    }

    private async Task CloseAllSessionsAsync()
    {
        foreach (var session in _sessions.Values)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }

        _sessions.Clear();
        _lastTargetErrors.Clear();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts.Cancel();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // Process shutdown is in progress.
        }

        if (_loop is null || _loop.IsCompleted)
        {
            try
            {
                CloseAllSessionsAsync().GetAwaiter().GetResult();
            }
            catch
            {
                // Ignore cleanup races on exit.
            }
        }

        _cdpListClient.Dispose();
        _cts.Dispose();
    }

    private sealed record TargetInfo(string Id, PageKind Kind, string WebSocketUrl);
}

internal sealed class TargetSession : IAsyncDisposable
{
    private readonly string _webSocketUrl;
    private readonly PriceService _priceService;
    private readonly CdpConnection _cdp = new();
    private string? _lastHref;
    private string? _lastStoreSignature;
    private DateTimeOffset _nextPriceAttempt = DateTimeOffset.MinValue;
    private DateTimeOffset _noPurchaseInputsSince = DateTimeOffset.MinValue;

    public TargetSession(string targetId, string webSocketUrl, PriceService priceService)
    {
        _webSocketUrl = webSocketUrl;
        _priceService = priceService;
    }

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(_webSocketUrl, UriKind.Absolute, out var wsUri))
        {
            throw new InvalidOperationException("Steam 返回了无效的调试连接地址。");
        }

        await _cdp.ConnectAsync(wsUri, cancellationToken).ConfigureAwait(false);
    }

    public async Task<TargetTickResult> TickAsync(PageKind kind, CancellationToken cancellationToken)
    {
        if (kind == PageKind.None)
        {
            return new TargetTickResult();
        }

        JsonElement context;
        try
        {
            context = await _cdp.EvaluateAsync(ScriptLibrary.StoreContextExpression, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (CdpScriptException ex)
        {
            return new TargetTickResult(Error: "读取 Steam 页面状态失败：" + ex.Message);
        }

        if (context.ValueKind != JsonValueKind.Object)
        {
            return new TargetTickResult();
        }

        var href = GetString(context, "href") ?? _lastHref ?? string.Empty;
        var title = GetString(context, "title") ?? "Steam 页面";
        if (!string.Equals(href, _lastHref, StringComparison.Ordinal))
        {
            _lastHref = href;
            _lastStoreSignature = null;
            _nextPriceAttempt = DateTimeOffset.MinValue;
            _noPurchaseInputsSince = DateTimeOffset.MinValue;
        }

        if (kind == PageKind.Workshop)
        {
            JsonElement result;
            try
            {
                result = await _cdp.EvaluateAsync(ScriptLibrary.WorkshopFixExpression, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (CdpScriptException ex)
            {
                return new TargetTickResult(Error: "创意工坊大图修复执行失败：" + ex.Message);
            }

            if (result.ValueKind != JsonValueKind.Object)
            {
                return new TargetTickResult();
            }

            var state = GetString(result, "state") ?? "waiting";
            if (state == "called")
            {
                var pageTitle = GetString(result, "title") ?? title;
                return new TargetTickResult(
                    WorkshopCalled: true,
                    ActivityText: $"已修复创意工坊预览大图：{pageTitle}");
            }

            if (state == "error")
            {
                return new TargetTickResult(
                    Error: "创意工坊大图修复执行失败：" + (GetString(result, "message") ?? "未知脚本错误"));
            }

            return new TargetTickResult();
        }

        return await TickStoreAsync(context, href, title, cancellationToken).ConfigureAwait(false);
    }

    private async Task<TargetTickResult> TickStoreAsync(
        JsonElement context,
        string href,
        string title,
        CancellationToken cancellationToken)
    {
        if (GetString(context, "ready") == "loading")
        {
            return new TargetTickResult();
        }

        var subs = ReadLongArray(context, "subs");
        var bundles = ReadLongArray(context, "bundles");
        var boxes = ReadStringArray(context, "boxes");
        if (subs.Count == 0 && bundles.Count == 0)
        {
            // Purchase options can be rendered a moment after DOMContentLoaded.
            if (GetString(context, "ready") != "complete")
            {
                _noPurchaseInputsSince = DateTimeOffset.MinValue;
                return new TargetTickResult();
            }

            if (_noPurchaseInputsSince == DateTimeOffset.MinValue)
            {
                _noPurchaseInputsSince = DateTimeOffset.UtcNow;
            }
            else if (DateTimeOffset.UtcNow - _noPurchaseInputsSince >= TimeSpan.FromSeconds(6))
            {
                return new TargetTickResult(
                    Error: "未在 Steam 商店页面找到购买选项，页面结构可能已随 Steam 更新变化；刷新页面仍无效时请关注程序更新。");
            }

            return new TargetTickResult();
        }

        _noPurchaseInputsSince = DateTimeOffset.MinValue;

        if (!TryParseStoreTarget(href, out var target))
        {
            return new TargetTickResult();
        }

        var country = GetString(context, "country") ?? "cn";
        if (!Regex.IsMatch(country, "^[a-z]{2}$"))
        {
            country = "cn";
        }

        var normalizedHref = href.Split('#')[0];
        var signature = $"{normalizedHref}|{country}|{string.Join(',', subs)}|{string.Join(',', bundles)}";
        var boxCount = boxes.Count(value => !string.IsNullOrWhiteSpace(value));

        if (signature == _lastStoreSignature && boxCount > 0)
        {
            return new TargetTickResult();
        }

        if (signature == _lastStoreSignature && boxCount == 0)
        {
            // The page was reloaded: the old DOM nodes are gone, so fetch fresh data.
            _lastStoreSignature = null;
            _nextPriceAttempt = DateTimeOffset.MinValue;
        }

        if (DateTimeOffset.UtcNow < _nextPriceAttempt)
        {
            return new TargetTickResult();
        }

        if (_lastStoreSignature is not null && _lastStoreSignature != signature && boxCount > 0)
        {
            try
            {
                await _cdp.EvaluateAsync(
                    "(function(){document.querySelectorAll('.steam-companion-lowest[data-steam-companion]').forEach(function(n){n.remove();});return true;})()",
                    cancellationToken).ConfigureAwait(false);
            }
            catch (CdpScriptException)
            {
                // The following render evaluates with fresh data anyway.
            }
        }

        try
        {
            var pricesJson = await _priceService.FetchPagePricesJsonAsync(target, subs, bundles, country, cancellationToken)
                .ConfigureAwait(false);
            var expression = $"({ScriptLibrary.StorePriceInject})(JSON.parse({JsonSerializer.Serialize(pricesJson)}))";
            var result = await _cdp.EvaluateAsync(expression, cancellationToken).ConfigureAwait(false);
            var inserted = 0;
            if (result.ValueKind == JsonValueKind.Object &&
                result.TryGetProperty("inserted", out var insertedElement) &&
                insertedElement.TryGetInt32(out var parsedInserted))
            {
                inserted = parsedInserted;
            }

            if (inserted > 0)
            {
                var isNewPage = !string.Equals(_lastStoreSignature, signature, StringComparison.Ordinal);
                _lastStoreSignature = signature;
                _nextPriceAttempt = DateTimeOffset.MinValue;
                var pageName = string.IsNullOrWhiteSpace(title) ? normalizedHref : title;
                return new TargetTickResult(
                    PriceApplied: true,
                    NewStorePage: isNewPage,
                    LabelsAdded: inserted,
                    ActivityText: $"已写入 Steam 史低标签：{pageName}（{inserted} 个购买选项）");
            }

            _nextPriceAttempt = DateTimeOffset.UtcNow.AddSeconds(15);
            return new TargetTickResult(
                Error: "Steam 历史低价：价格库暂未收录当前页面的购买选项，稍后会自动重试。");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (SteamNetworkException ex)
        {
            _nextPriceAttempt = DateTimeOffset.UtcNow.AddSeconds(15);
            return new TargetTickResult(Error: "Steam 历史低价：价格接口暂时不可用，" + ex.Message);
        }
        catch (UserFacingException ex)
        {
            _nextPriceAttempt = DateTimeOffset.UtcNow.AddSeconds(15);
            return new TargetTickResult(Error: "Steam 历史低价：" + ex.Message);
        }
        catch (CdpScriptException ex)
        {
            _nextPriceAttempt = DateTimeOffset.UtcNow.AddSeconds(15);
            return new TargetTickResult(Error: "Steam 历史低价标签写入失败：" + ex.Message);
        }
        catch (JsonException)
        {
            _nextPriceAttempt = DateTimeOffset.UtcNow.AddSeconds(15);
            return new TargetTickResult(Error: "Steam 历史低价：价格服务返回了无法识别的数据。");
        }
    }

    private static bool TryParseStoreTarget(string href, out PriceQueryTarget target)
    {
        target = null!;
        var match = SteamInjectorService.StoreTargetRegex.Match(href);
        if (!match.Success || !long.TryParse(match.Groups["id"].Value, out var id) || id <= 0)
        {
            return false;
        }

        var kind = match.Groups["kind"].Value.ToLowerInvariant() switch
        {
            "sub" => PriceEntryKind.Sub,
            "bundle" => PriceEntryKind.Bundle,
            _ => PriceEntryKind.App,
        };
        target = new PriceQueryTarget(id, kind);
        return true;
    }

    private static string? GetString(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    private static List<long> ReadLongArray(JsonElement parent, string propertyName)
    {
        var result = new List<long>();
        if (!parent.TryGetProperty(propertyName, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var numeric))
            {
                result.Add(numeric);
            }
            else if (element.ValueKind == JsonValueKind.String &&
                     long.TryParse(element.GetString(), out var parsed))
            {
                result.Add(parsed);
            }
        }

        return result;
    }

    private static List<string> ReadStringArray(JsonElement parent, string propertyName)
    {
        var result = new List<string>();
        if (!parent.TryGetProperty(propertyName, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind == JsonValueKind.String)
            {
                result.Add(element.GetString() ?? string.Empty);
            }
        }

        return result;
    }

    public ValueTask DisposeAsync() => _cdp.DisposeAsync();
}
