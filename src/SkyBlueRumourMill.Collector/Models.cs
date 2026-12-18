using System.Text.Json.Serialization;

namespace SkyBlueRumourMill.Collector;

public sealed record FeedDescriptor(
    string Name,
    string Url,
    string? SearchTerm = null,
    string SourceId = "",
    string LegalRating = "green",
    string AttributionText = "");

public sealed record FeedItem(
    string Headline,
    string Url,
    string SourceName,
    DateTimeOffset? PublishedAtUtc,
    string? SearchTerm = null,
    string SourceId = "",
    string LegalRating = "green",
    string AttributionText = "");

public sealed record FeedCacheEntry(
    string? ETag,
    DateTimeOffset? LastModified,
    List<FeedItem> Items,
    DateTimeOffset? LastFetchedAtUtc = null);

public sealed class FeedCache
{
    public Dictionary<string, FeedCacheEntry> Feeds { get; init; } = new(StringComparer.Ordinal);
}

public sealed class FeedCollectionResult
{
    public required List<FeedItem> Items { get; init; }
    public required int SuccessfulFeeds { get; init; }
    public required int FailedFeeds { get; init; }
}

public sealed record Rumour
{
    public required string Id { get; init; }
    public required string Headline { get; init; }
    public required string Summary { get; init; }
    public required string SourceName { get; init; }
    public required string Url { get; init; }
    public string SourceId { get; init; } = "";
    public string LegalRating { get; init; } = "green";
    public List<RumourSource> Sources { get; init; } = [];
    public DateTimeOffset? PublishedAtUtc { get; init; }
    public required DateTimeOffset FirstSeenAtUtc { get; init; }
    public string? PlayerName { get; init; }
    public string? CurrentClub { get; init; }
    public string? LinkedClub { get; init; }
    public required string Type { get; init; }
    public string? ReportedFee { get; init; }
    public required string Credibility { get; init; }
    public required int OutrageousnessScore { get; init; }
    public required string OutrageousnessExplanation { get; init; }
    public required List<string> Tags { get; init; }
}

public sealed record RumourSource(
    string SourceId,
    string SourceName,
    string Url,
    DateTimeOffset? PublishedAtUtc,
    string LegalRating,
    string AttributionText);

public sealed class RumourDocument
{
    public DateTimeOffset? LastUpdatedUtc { get; init; }
    public bool IsSampleData { get; init; }
    public required List<Rumour> Rumours { get; init; }
}
