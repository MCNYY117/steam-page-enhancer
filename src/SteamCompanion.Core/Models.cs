namespace SteamCompanion.Core;

public enum PriceEntryKind
{
    App,
    Sub,
    Bundle,
}

public sealed record PriceQueryTarget(long Id, PriceEntryKind Kind)
{
    public string KindKey => Kind switch
    {
        PriceEntryKind.App => "app",
        PriceEntryKind.Sub => "sub",
        PriceEntryKind.Bundle => "bundle",
        _ => "app",
    };

    public string StorePath => $"/{KindKey}/{Id}/";
    public string StoreUrl => $"https://store.steampowered.com{StorePath}";
    public override string ToString() => $"{KindKey}/{Id}";
}

public sealed record Money(decimal Amount, string Currency);

public sealed record PricePoint(
    Money Price,
    Money Regular,
    int Cut,
    DateTimeOffset? Timestamp,
    string ShopName);

public sealed record WorkshopImage(
    string PreviewId,
    string OriginalUrl,
    string ThumbnailUrl);

public sealed record WorkshopItem(
    long Id,
    string Title,
    string SourceUrl,
    IReadOnlyList<WorkshopImage> Images);

public sealed record AppSearchResult(
    long Id,
    string Name,
    string? ImageUrl);

public sealed record PriceQuote(
    PriceQueryTarget Target,
    string Country,
    string Name,
    PricePoint? Current,
    PricePoint? Lowest,
    int BundledCount,
    string? HistoryUrl,
    string? InfoUrl,
    string? ImageUrl,
    string StoreUrl);

/// <summary>An error whose message can be shown directly to the user.</summary>
public class UserFacingException : Exception
{
    public UserFacingException(string message) : base(message)
    {
    }

    public UserFacingException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

public sealed class SteamNetworkException : UserFacingException
{
    public SteamNetworkException(string message, string details) : base(message)
    {
        Details = details;
    }

    public string Details { get; }
}
