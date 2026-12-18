using System.Net;
using System.Xml;

namespace SkyBlueRumourMill.Collector;

public sealed class SourceDiscovery(HttpClient httpClient)
{
    private const int MaximumResponseBytes = 4_194_304;
    private static readonly string[] DocumentationMarkers =
    [
        "<!-- AUTO SOURCE DISCOVERY START -->",
        "<!-- AUTO SOURCE DISCOVERY END -->"
    ];

    public async Task<SourceDiscoveryReport> RunAsync(
        string sourcesPath,
        string candidatesPath,
        string diagnosticsPath,
        string documentationPath,
        string cachePath,
        CancellationToken cancellationToken = default)
    {
        var registry = await SourceRegistry.LoadAsync(sourcesPath, cancellationToken);
        var plan = await JsonDataStore.ReadAsync<SourceDiscoveryPlan>(candidatesPath, cancellationToken);
        if (plan.MaxNewSourcesPerRun is < 1 or > 10)
        {
            throw new InvalidDataException("maxNewSourcesPerRun must be between 1 and 10.");
        }

        var cache = File.Exists(cachePath)
            ? await JsonDataStore.ReadAsync<FeedCache>(cachePath, cancellationToken)
            : new FeedCache();
        var now = DateTimeOffset.UtcNow;
        var decisions = new List<string>
        {
            "Checked the reviewed publisher/feed candidate catalog. No general search-engine RSS or unapproved search API is used."
        };
        var health = new Dictionary<string, (string Status, string? Message)>(StringComparer.Ordinal);
        for (var index = 0; index < registry.Sources.Count; index++)
        {
            var source = registry.Sources[index];
            var cached = cache.Feeds.GetValueOrDefault(source.Id);
            if (source.Enabled && cached?.ConsecutiveFailures >= 5)
            {
                var reason = $"Disabled after {cached.ConsecutiveFailures} consecutive fetch failures.";
                registry.Sources[index] = source with
                {
                    Enabled = false,
                    Restrictions = $"{source.Restrictions} {reason}".Trim()
                };
                health[source.Id] = ("disabled-repeated-failures", reason);
                decisions.Add($"Disabled {source.Name}: {reason}");
            }
            else if (source.Enabled && cached?.ConsecutiveEmptyRuns >= 144)
            {
                var reason = $"Disabled after {cached.ConsecutiveEmptyRuns} consecutive 30-minute checks with no relevant items.";
                registry.Sources[index] = source with
                {
                    Enabled = false,
                    Restrictions = $"{source.Restrictions} {reason}".Trim()
                };
                health[source.Id] = ("disabled-repeatedly-irrelevant", reason);
                decisions.Add($"Disabled {source.Name}: {reason}");
            }
            else if (cached?.ConsecutiveFailures >= 3)
            {
                health[source.Id] = ("failing", cached.LastError);
            }
            else if (cached?.ConsecutiveEmptyRuns >= 6)
            {
                health[source.Id] = ("repeatedly-empty", "Several recent checks had no relevant transfer headlines.");
            }
            else if (!source.Enabled)
            {
                health[source.Id] = ("disabled", source.Restrictions);
            }
            else
            {
                health[source.Id] = ("checked-by-collection-workflow", cached?.LastError);
            }
        }

        var diagnostics = registry.Sources.Select(source =>
        {
            var cached = cache.Feeds.GetValueOrDefault(source.Id);
            var sourceHealth = health.GetValueOrDefault(
                source.Id,
                (Status: "disabled", Message: source.Restrictions));
            return new SourceDiagnostic(
                source.Id,
                source.Name,
                source.Enabled,
                sourceHealth.Status,
                cached?.LastItemsReturned ?? 0,
                cached?.LastCoventryMatches ?? 0,
                cached?.LastTransferMatches ?? 0,
                source.CacheItems
                    ? cached?.Items.Count(item =>
                        RumourProcessor.IsRelevantHeadline(item, registry.CoventryPlayerCoachAliases)) ?? 0
                    : 0,
                cached?.ConsecutiveFailures ?? 0,
                cached?.ConsecutiveEmptyRuns ?? 0,
                cached?.CooldownUntilUtc,
                sourceHealth.Message ?? cached?.LastError ?? source.Restrictions,
                source.FeedUrl,
                source.RssClassification);
        }).ToList();

        var knownIds = registry.Sources.Select(source => source.Id).ToHashSet(StringComparer.Ordinal);
        var knownEndpoints = registry.Sources
            .Select(source => source.FeedUrl ?? source.ApiUrl)
            .Where(endpoint => !string.IsNullOrWhiteSpace(endpoint))
            .Select(endpoint => RumourProcessor.CanonicalUrl(endpoint!))
            .ToHashSet(StringComparer.Ordinal);
        var added = 0;

        foreach (var candidate in plan.Candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = candidate.Source;
            if (knownIds.Contains(source.Id))
            {
                decisions.Add($"Rejected {source.Name}: duplicate source ID '{source.Id}'.");
                continue;
            }

            var endpointText = source.FeedUrl ?? source.ApiUrl;
            if (!string.IsNullOrWhiteSpace(endpointText)
                && knownEndpoints.Contains(RumourProcessor.CanonicalUrl(endpointText)))
            {
                decisions.Add($"Rejected {source.Name}: duplicate machine-readable endpoint.");
                continue;
            }

            if (source.RssClassification == "rss-no")
            {
                decisions.Add($"Rejected {source.Name}: RSS-NO source; it cannot be enabled or fetched.");
                continue;
            }

            if (source.RssClassification is not ("rss-ok" or "rss-caution"))
            {
                decisions.Add($"Rejected {source.Name}: unknown RSS classification '{source.RssClassification}'.");
                continue;
            }

            if (!source.AutomationAllowed || !source.RobotsAllowed || !source.PublicMetadataUseApproved)
            {
                decisions.Add($"Deferred {source.Name}: terms, public metadata use, or robots/access clearance is incomplete; endpoint was not fetched.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(candidate.UseEvidence))
            {
                decisions.Add($"Deferred {source.Name}: checked feed/terms evidence is required before endpoint validation.");
                continue;
            }

            if (source.TermsUrl is not null
                && (!Uri.TryCreate(source.TermsUrl, UriKind.Absolute, out var termsUri)
                    || termsUri.Scheme != Uri.UriSchemeHttps)
                || string.IsNullOrWhiteSpace(source.AttributionText)
                || !new[] { "headline", "sourceName", "publishedAt", "canonicalUrl" }
                    .All(field => source.AllowedFields.Contains(field, StringComparer.OrdinalIgnoreCase)))
            {
                decisions.Add($"Deferred {source.Name}: HTTPS terms when available, attribution, and metadata-only fields must be documented.");
                continue;
            }

            if (source.Type is not ("rss" or "atom"))
            {
                decisions.Add($"Deferred {source.Name}: no validated parser is available for source type '{source.Type}'.");
                continue;
            }

            if (added >= plan.MaxNewSourcesPerRun)
            {
                decisions.Add($"Capped {source.Name}: daily limit of {plan.MaxNewSourcesPerRun} new sources reached.");
                continue;
            }

            if (!Uri.TryCreate(source.EndpointUrl, UriKind.Absolute, out var endpoint)
                || endpoint.Scheme != Uri.UriSchemeHttps)
            {
                decisions.Add($"Rejected {source.Name}: endpoint must be an absolute HTTPS URL.");
                continue;
            }

            try
            {
                using var response = await httpClient.GetAsync(
                    endpoint,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    var message = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}".Trim();
                    diagnostics.Add(CandidateDiagnostic(source, "endpoint-failed", message));
                    decisions.Add($"Rejected {source.Name}: {message}; no retry or alternate endpoint was attempted.");
                    continue;
                }

                if (response.Content.Headers.ContentLength is > MaximumResponseBytes)
                {
                    decisions.Add($"Rejected {source.Name}: response exceeded the 4 MiB safety limit.");
                    continue;
                }

                var content = await response.Content.ReadAsStringAsync(cancellationToken);
                if (content.Length > MaximumResponseBytes)
                {
                    decisions.Add($"Rejected {source.Name}: response exceeded the 4 MiB safety limit.");
                    continue;
                }

                var parsed = FeedCollector.ParseFeed(
                    content,
                    new FeedDescriptor(
                        source.Name,
                        source.EndpointUrl,
                        SourceId: source.Id,
                        LegalRating: source.LegalRating,
                        AttributionText: source.AttributionText),
                    registry.CoventryPlayerCoachAliases);
                var relevant = parsed
                    .Where(item => RumourProcessor.IsRelevantHeadline(item, registry.CoventryPlayerCoachAliases))
                    .ToList();
                var recent = relevant.Any(item =>
                    item.PublishedAtUtc is { } published && published >= now.AddDays(-30));
                var coventryMatches = parsed.Count(item =>
                    RumourProcessor.MentionsCoventry(item.Headline, registry.CoventryPlayerCoachAliases));
                var transferMatches = parsed.Count(item => RumourProcessor.IsTransferHeadline(item.Headline));

                if (relevant.Count == 0)
                {
                    diagnostics.Add(CandidateDiagnostic(source, "irrelevant", "Feed returned no Coventry transfer-gossip headlines."));
                    decisions.Add($"Rejected {source.Name}: valid feed, but no Coventry transfer-gossip headlines matched.");
                    continue;
                }

                if (!recent)
                {
                    diagnostics.Add(CandidateDiagnostic(source, "stale", "No relevant item was published within the last 14 days."));
                    decisions.Add($"Rejected {source.Name}: relevant items were not recent (30-day limit).");
                    continue;
                }

                var enabledSource = source with
                {
                    Enabled = true,
                    DateDiscovered = DateOnly.FromDateTime(now.UtcDateTime).ToString("yyyy-MM-dd"),
                    LastChecked = DateOnly.FromDateTime(now.UtcDateTime).ToString("yyyy-MM-dd"),
                    MinimumFetchIntervalMinutes = Math.Max(30, source.MinimumFetchIntervalMinutes)
                };
                registry.Sources.Add(enabledSource);
                knownIds.Add(enabledSource.Id);
                knownEndpoints.Add(RumourProcessor.CanonicalUrl(enabledSource.EndpointUrl));
                added++;
                diagnostics.Add(new SourceDiagnostic(
                    enabledSource.Id,
                    enabledSource.Name,
                    true,
                    "candidate-added",
                    parsed.Count,
                    coventryMatches,
                    transferMatches,
                    relevant.Count,
                    0,
                    0,
                    null,
                    candidate.UseEvidence));
                decisions.Add($"Added and enabled {enabledSource.Name}: {relevant.Count} relevant item(s), latest within 14 days. {candidate.UseEvidence}");
            }
            catch (Exception exception) when (exception is HttpRequestException
                or TaskCanceledException
                or XmlException
                or InvalidDataException
                or IOException
                or UriFormatException)
            {
                diagnostics.Add(CandidateDiagnostic(source, "endpoint-failed", exception.Message));
                decisions.Add($"Rejected {source.Name}: {exception.Message}; no retry or access-control workaround was attempted.");
            }
        }

        registry.Validate();
        await JsonDataStore.WriteAsync(sourcesPath, registry, cancellationToken);
        var report = new SourceDiscoveryReport
        {
            CheckedOn = DateOnly.FromDateTime(now.UtcDateTime),
            Diagnostics = diagnostics,
            Decisions = decisions
        };
        await JsonDataStore.WriteAsync(diagnosticsPath, report, cancellationToken);
        await UpdateDocumentationAsync(documentationPath, report, cancellationToken);
        return report;
    }

    private static SourceDiagnostic CandidateDiagnostic(SourceDefinition source, string status, string message) =>
        new(
            source.Id,
            source.Name,
            false,
            status,
            0,
            0,
            0,
            0,
            0,
            0,
            null,
            message,
            source.FeedUrl,
            source.RssClassification);

    private static async Task UpdateDocumentationAsync(
        string path,
        SourceDiscoveryReport report,
        CancellationToken cancellationToken)
    {
        var content = await File.ReadAllTextAsync(path, cancellationToken);
        var start = content.IndexOf(DocumentationMarkers[0], StringComparison.Ordinal);
        var end = content.IndexOf(DocumentationMarkers[1], StringComparison.Ordinal);
        if (start < 0 || end < start)
        {
            throw new InvalidDataException("Source documentation is missing its generated discovery-report markers.");
        }

        var reportText = new System.Text.StringBuilder()
            .AppendLine(DocumentationMarkers[0])
            .AppendLine("### Daily discovery and health check")
            .AppendLine()
            .AppendLine($"Checked: **{report.CheckedOn:yyyy-MM-dd}**. This run validates the reviewed publisher/feed candidate catalog; it does not use Google/Bing RSS or an unapproved search API.")
            .AppendLine()
            .AppendLine("| Source / decision | Outcome |")
            .AppendLine("|---|---|");
        foreach (var decision in report.Decisions)
        {
            var safeDecision = decision.Replace("|", "\\|", StringComparison.Ordinal);
            reportText.AppendLine($"| {safeDecision} | recorded |");
        }
        reportText.AppendLine()
            .AppendLine(DocumentationMarkers[1]);

        var afterEnd = end + DocumentationMarkers[1].Length;
        content = content[..start] + reportText.ToString() + content[afterEnd..];
        await File.WriteAllTextAsync(path, content, cancellationToken);
    }
}
