namespace SkyBlueRumourMill.Collector;

public sealed class SourceRegistry
{
    public required List<SourceDefinition> Sources { get; init; }
    public List<string> CoventryPlayerCoachAliases { get; init; } = [];
    public string? CoventryAliasesLastChecked { get; init; }

    public static async Task<SourceRegistry> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        var registry = await JsonDataStore.ReadAsync<SourceRegistry>(path, cancellationToken);
        registry.Validate();
        return registry;
    }

    public void Validate()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in Sources)
        {
            if (string.IsNullOrWhiteSpace(source.Id) || !ids.Add(source.Id))
            {
                throw new InvalidDataException($"Source IDs must be non-empty and unique: '{source.Id}'.");
            }

            if (source.LegalRating is not ("green" or "amber" or "red"))
            {
                throw new InvalidDataException($"Source '{source.Id}' has invalid legal rating '{source.LegalRating}'.");
            }

            if (source.RssClassification is not ("rss-ok" or "rss-caution" or "rss-no"))
            {
                throw new InvalidDataException(
                    $"Source '{source.Id}' has invalid RSS classification '{source.RssClassification}'.");
            }

            if (source.Enabled && source.RssClassification == "rss-no")
            {
                throw new InvalidDataException($"RSS-NO source '{source.Id}' must never be enabled.");
            }
        }
    }
}

public sealed record SourceDefinition
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string HomepageUrl { get; init; }
    public string? FeedUrl { get; init; }
    public string? ApiUrl { get; init; }
    public required string Type { get; init; }
    public bool Enabled { get; init; }
    public required string LegalRating { get; init; }
    public string RssClassification { get; init; } = "rss-ok";
    public required bool AutomationAllowed { get; init; }
    public required bool RobotsAllowed { get; init; }
    public required string AttributionText { get; init; }
    public List<string> AllowedFields { get; init; } = [];
    public required string RateLimitNotes { get; init; }
    public string? TermsUrl { get; init; }
    public required string LastChecked { get; init; }
    public required int OutrageousnessPotential { get; init; }
    public required string Restrictions { get; init; }
    public bool PublicMetadataUseApproved { get; init; }
    public string? DateDiscovered { get; init; }
    public string? Notes { get; init; }
    public string? CredentialEnvironmentVariable { get; init; }
    public int MinimumFetchIntervalMinutes { get; init; } = 30;
    public bool CacheItems { get; init; }
    public int RetentionDays { get; init; } = 90;
    public bool UseConditionalRequests { get; init; } = true;

    public string EndpointUrl => Type is "rss" or "atom"
        ? FeedUrl ?? throw new InvalidDataException($"Source '{Id}' has no feedUrl.")
        : ApiUrl ?? throw new InvalidDataException($"Source '{Id}' has no apiUrl.");
}
