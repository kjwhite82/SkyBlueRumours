namespace SkyBlueRumourMill.Collector;

public sealed class RumourDataUpdater
{
    public async Task<RumourDocument> UpdateAsync(
        string outputPath,
        string samplesPath,
        IEnumerable<FeedItem> incoming,
        DateTimeOffset attemptedAtUtc,
        CancellationToken cancellationToken = default)
    {
        var current = await JsonDataStore.ReadAsync(outputPath, cancellationToken);
        var incomingItems = incoming.ToList();
        var existing = current.IsSampleData
            ? []
            : current.Rumours.Select(rumour => rumour with { Summary = string.Empty }).ToList();
        var merged = new RumourProcessor().MergeAndArchive(existing, incomingItems, attemptedAtUtc);

        RumourDocument updated;
        if (merged.Count > 0)
        {
            var hasFreshItems = incomingItems.Count > 0;
            updated = new RumourDocument
            {
                LastUpdatedUtc = hasFreshItems ? attemptedAtUtc : current.LastUpdatedUtc,
                LastAttemptedAtUtc = attemptedAtUtc,
                IsSampleData = false,
                IsStaleData = !hasFreshItems,
                FallbackMessage = hasFreshItems
                    ? null
                    : "No new transfer-gossip items were collected; showing the last saved stories.",
                Rumours = merged
            };
        }
        else if (!current.IsSampleData && current.Rumours.Count > 0)
        {
            updated = new RumourDocument
            {
                LastUpdatedUtc = current.LastUpdatedUtc,
                LastAttemptedAtUtc = attemptedAtUtc,
                IsSampleData = false,
                IsStaleData = true,
                FallbackMessage = "No transfer-gossip items were collected; keeping the last saved stories.",
                Rumours = current.Rumours.Select(rumour => rumour with { Summary = string.Empty }).ToList()
            };
        }
        else
        {
            var samples = await JsonDataStore.ReadAsync<RumourDocument>(samplesPath, cancellationToken);
            if (samples.Rumours.Count == 0 || !samples.IsSampleData)
            {
                throw new InvalidDataException("The fallback file must contain explicitly labelled sample data.");
            }

            updated = new RumourDocument
            {
                LastUpdatedUtc = null,
                LastAttemptedAtUtc = attemptedAtUtc,
                IsSampleData = true,
                IsStaleData = true,
                FallbackMessage = "Live collection returned no usable stories. These clearly labelled examples are fictional.",
                Rumours = samples.Rumours
                    .Select(rumour => rumour with
                    {
                        FirstSeenAtUtc = attemptedAtUtc,
                        Summary = string.Empty,
                        Sources = []
                    })
                    .ToList()
            };
        }

        await JsonDataStore.WriteAsync(outputPath, updated, cancellationToken);
        return updated;
    }
}
