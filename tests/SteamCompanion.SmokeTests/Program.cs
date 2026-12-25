using System.Text;
using SteamCompanion.Core;

var failures = new List<string>();
var passed = 0;

void Check(bool condition, string name)
{
    if (condition)
    {
        passed++;
        Console.WriteLine($"  PASS  {name}");
    }
    else
    {
        failures.Add(name);
        Console.WriteLine($"  FAIL  {name}");
    }
}

void Section(string title) => Console.WriteLine($"\n== {title} ==");

Section("输入解析");
Check(WorkshopService.ParseWorkshopId("3829696854") == 3829696854, "工坊纯数字 ID");
Check(WorkshopService.ParseWorkshopId("https://steamcommunity.com/sharedfiles/filedetails/?id=3829696854&context=1") == 3829696854, "工坊完整链接");
Check(WorkshopService.ParseWorkshopId("steam://url/CommunityFilePage/3829696854") == 3829696854, "steam:// 工坊链接");
Check(WorkshopService.ParseWorkshopId("not a workshop link") is null, "拒绝无效工坊输入");
Check(PriceService.ParseTarget("https://store.steampowered.com/app/1091500/Cyberpunk_2077/") == new PriceQueryTarget(1091500, PriceEntryKind.App), "Steam 商店 app 链接");
Check(PriceService.ParseTarget("https://store.steampowered.com/sub/54029/") == new PriceQueryTarget(54029, PriceEntryKind.Sub), "Steam sub 链接");
Check(PriceService.ParseTarget("730") == new PriceQueryTarget(730, PriceEntryKind.App), "纯数字 AppID");
Check(PriceService.ParseTarget("赛博朋克 2077") is null, "游戏名交给商店搜索");

Section("离线 HTML 解析");
const string fixture = """
<html><head><title>Steam Workshop::Fixture Item</title></head><body>
<script>
var rgFullScreenshotURLs = [
  { 'previewid' : '11', 'url': 'https://images.steamusercontent.com/ugc/1/AAA/?imw=5000&imh=5000&ima=fit&impolicy=Letterbox' },
  { "previewid" : "12", "url": "https:\/\/images.steamusercontent.com\/ugc\/2\/BBB\/?imw=5000&imh=5000&ima=fit" }
];
</script></body></html>
""";
var fixtureItem = WorkshopService.ParsePage(42, fixture);
Check(fixtureItem.Title == "Fixture Item", "从 title 提取工坊标题");
Check(fixtureItem.Images.Count == 2, "解析两种引号的图片数组");
Check(fixtureItem.Images[1].OriginalUrl.StartsWith("https://images.steamusercontent.com/ugc/2/BBB/"), "反转义 JS 斜杠");
Check(fixtureItem.Images[0].ThumbnailUrl.Contains("imw=640") && fixtureItem.Images[0].ThumbnailUrl.Contains("imh=360"), "生成 640×360 缩略图地址");

// 仅启用 DoH 直连路径（不使用系统代理或 hosts 重定向）。
using var directHttp = new SmartHttpClient(enableSystemFallback: false);
var priceService = new PriceService(directHttp);

Section("历史低价 - DoH 直连，无系统代理回退");
try
{
    var target = new PriceQueryTarget(1091500, PriceEntryKind.App);
    var quote = await priceService.LookupAsync(target, "cn");
    Check(quote.Name.Contains("赛博朋克 2077", StringComparison.Ordinal), "从 Steam 读取游戏名称");
    Check(quote.Current is not null && quote.Current.Price.Currency == "CNY", "当前价为 CNY");
    Check(quote.Lowest is not null && quote.Lowest.Price.Amount > 0, "历史最低价为正数");
    Check(quote.Lowest?.Price.Currency == "CNY", "历史最低价为 CNY");
    Check(quote.Lowest?.Timestamp is not null, "史低带历史日期");
    Check(!string.IsNullOrWhiteSpace(quote.HistoryUrl), "带历史价格链接");
    Check(!string.IsNullOrWhiteSpace(quote.ImageUrl), "带游戏头图");
    Console.WriteLine($"       {quote.Name}: 现价 {quote.Current?.Price.Amount} {quote.Current?.Price.Currency}, 史低 {quote.Lowest?.Price.Amount} {quote.Lowest?.Price.Currency}, 进包 {quote.BundledCount}");
}
catch (Exception ex)
{
    Check(false, $"价格查询异常: {ex.GetType().Name}: {ex.Message}");
}

Section("按名称搜索 - DoH 直连");
try
{
    var results = await priceService.SearchAppsAsync("赛博朋克 2077", "cn");
    Check(results.Any(x => x.Id == 1091500), "商店搜索找到 AppID 1091500");
    Console.WriteLine($"       Top: {string.Join(" | ", results.Take(3).Select(x => $"{x.Id} {x.Name}"))}");
}
catch (Exception ex)
{
    Check(false, $"名称搜索异常: {ex.GetType().Name}: {ex.Message}");
}

Section("商店页多购买选项价格 - DoH 直连");
try
{
    var rawPrices = await priceService.FetchPagePricesJsonAsync(
        new PriceQueryTarget(1091500, PriceEntryKind.App),
        new long[] { 367653 },
        new long[] { 32470 },
        "cn");
    using var pricesDocument = System.Text.Json.JsonDocument.Parse(rawPrices);
    var priceRoot = pricesDocument.RootElement;
    Check(priceRoot.TryGetProperty("sub/367653", out var subPrice) && subPrice.ValueKind == System.Text.Json.JsonValueKind.Object, "页面价格包含 sub/367653");
    Check(priceRoot.TryGetProperty("bundle/32470", out var bundlePrice) && bundlePrice.ValueKind == System.Text.Json.JsonValueKind.Object, "页面价格包含 bundle/32470");
    Check(subPrice.TryGetProperty("lowest", out _) && subPrice.TryGetProperty("current", out _), "页面价格同时含史低与当前价");
}
catch (Exception ex)
{
    Check(false, $"商店页多选项价格异常: {ex.GetType().Name}: {ex.Message}");
}

Section("Steam 工坊大图 - 真实物品");
using var systemHttp = new SmartHttpClient(enableSystemFallback: true);
var workshopService = new WorkshopService(systemHttp);
try
{
    var item = await workshopService.FetchAsync("https://steamcommunity.com/sharedfiles/filedetails/?id=3829696854");
    Check(item.Title.Contains("少女当铺", StringComparison.Ordinal), "读取真实工坊标题");
    Check(item.Images.Count >= 5, "读取到多张工坊截图 URL");
    Check(item.Images.All(x => x.OriginalUrl.Contains("images.steamusercontent.com", StringComparison.Ordinal)), "大图均来自 Steam 图片 CDN");
    Check(item.Images.Select(x => x.OriginalUrl).Distinct().Count() == item.Images.Count, "大图 URL 无重复");
    if (item.Images.Count > 0)
    {
        var bytes = await systemHttp.GetBytesAsync(item.Images[0].ThumbnailUrl);
        Check(bytes.Length > 10_000, "成功下载首张缩略图");
        var magic = bytes.Length >= 12 ? Convert.ToHexString(bytes.AsSpan(0, 12)) : "";
        Check(magic.StartsWith("FFD8", StringComparison.Ordinal) || magic.StartsWith("89504E47", StringComparison.Ordinal) || magic.Contains("57454250", StringComparison.Ordinal), "缩略图是有效图片格式");
        Console.WriteLine($"       共 {item.Images.Count} 张，首张缩略图 {bytes.Length:N0} 字节，魔数 {magic[..Math.Min(12, magic.Length)]}");
    }
}
catch (Exception ex)
{
    Check(false, $"工坊抓取异常: {ex.GetType().Name}: {ex.Message}");
}

Console.WriteLine($"\n结果：{passed} 通过，{failures.Count} 失败");
if (failures.Count > 0)
{
    Console.WriteLine("失败项：" + string.Join("；", failures));
    Environment.ExitCode = 1;
}
