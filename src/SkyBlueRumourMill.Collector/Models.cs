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
    string AttributionText = "",
    bool CoventryContextVerified = false);

public sealed record FeedCacheEntry(
    string? ETag,
    DateTimeOffset? LastModified,
    List<FeedItem> Items,
    DateTimeOffset? LastFetchedAtUtc = null,
    int ConsecutiveFailures = 0,
    int ConsecutiveEmptyRuns = 0,
    DateTimeOffset? CooldownUntilUtc = null,
    string? LastError = null,
    int LastItemsReturned = 0,
    int LastCoventryMatches = 0,
    int LastTransferMatches = 0);

public sealed class FeedCache
{
    public Dictionary<string, FeedCacheEntry> Feeds { get; init; } = new(StringComparer.Ordinal);
}

public sealed class FeedCollectionResult
{
    public required List<FeedItem> Items { get; init; }
    public required int SuccessfulFeeds { get; init; }
    public required int FailedFeeds { get; init; }
    public required List<SourceDiagnostic> Diagnostics { get; init; }
}

public sealed record SourceDiagnostic(
    string SourceId,
    string SourceName,
    bool Enabled,
    string Status,
    int ItemsReturned,
    int CoventryMatches,
    int TransferMatches,
    int Included,
    int ConsecutiveFailures,
    int ConsecutiveEmptyRuns,
    DateTimeOffset? CooldownUntilUtc,
    string? Message,
    string? FeedUrl = null,
    string? RssClassification = null);

public sealed record SourceDiscoveryCandidate(
    SourceDefinition Source,
    string UseEvidence);

public sealed class SourceDiscoveryPlan
{
    public int MaxNewSourcesPerRun { get; init; } = 3;
    public required List<string> SearchTerms { get; init; }
    public required List<SourceDiscoveryCandidate> Candidates { get; init; }
}

public sealed class SourceDiscoveryReport
{
    public DateOnly CheckedOn { get; init; }
    public required List<SourceDiagnostic> Diagnostics { get; init; }
    public required List<string> Decisions { get; init; }
}

public sealed class CollectionDiagnosticsDocument
{
    public DateTimeOffset LastRunAtUtc { get; init; }
    public required List<SourceDiagnostic> Sources { get; init; }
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
    public DateTimeOffset? LastAttemptedAtUtc { get; init; }
    public bool IsSampleData { get; init; }
    public bool IsStaleData { get; init; }
    public string? FallbackMessage { get; init; }
    public required List<Rumour> Rumours { get; init; }
}
