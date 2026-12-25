using System.IO;
using System.Reflection;

namespace SteamCompanion;

internal static class ScriptLibrary
{
    public static string WorkshopFix { get; } = Load("SteamCompanion.Scripts.WorkshopFix.js");
    public static string StoreContext { get; } = Load("SteamCompanion.Scripts.StoreContext.js");
    public static string StorePriceInject { get; } = Load("SteamCompanion.Scripts.StorePriceInject.js");

    public static string WorkshopFixExpression => $"({WorkshopFix})()";
    public static string StoreContextExpression => $"({StoreContext})()";

    private static string Load(string resourceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"找不到嵌入脚本：{resourceName}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
