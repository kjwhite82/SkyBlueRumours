using SkyBlueRumourMill.Collector;

var command = args.FirstOrDefault()?.ToLowerInvariant() ?? "help";

try
{
    switch (command)
    {
        case "collect":
        {
            var outputPath = ReadOption(args, "--output") ?? Path.Combine("site", "data", "rumours.json");
            var cachePath = ReadOption(args, "--cache") ?? Path.Combine("site", "data", "feed-cache.json");
            var sourcesPath = ReadOption(args, "--sources") ?? Path.Combine("collector", "sources.json");
            var diagnosticsPath = ReadOption(args, "--diagnostics") ?? Path.Combine("collector", "source-diagnostics.json");
            var samplesPath = ReadOption(args, "--samples") ?? Path.Combine("site", "data", "sample-rumours.json");
            var registry = await SourceRegistry.LoadAsync(sourcesPath);
            using var client = FeedCollector.CreateHttpClient();
            var collector = new FeedCollector(client);
            var result = await collector.CollectAsync(cachePath, sourcesPath);

            var eligibleSourceIds = registry.Sources
                .Where(source => source.Enabled
                    && source.AutomationAllowed
                    && source.RobotsAllowed
                    && source.PublicMetadataUseApproved
                    && source.RssClassification != "rss-no"
                    && source.RetentionDays > 0)
                .Select(source => source.Id)
                .ToHashSet(StringComparer.Ordinal);
            var includedItems = result.Items
                .Where(item => eligibleSourceIds.Contains(item.SourceId))
                .Where(item => RumourProcessor.IsRelevantHeadline(item, registry.CoventryPlayerCoachAliases))
                .ToList();
            var diagnostics = result.Diagnostics
                .Select(diagnostic => diagnostic with
                {
                    Included = includedItems.Count(item => item.SourceId == diagnostic.SourceId)
                })
                .ToList();
            var now = DateTimeOffset.UtcNow;
            var document = await new RumourDataUpdater().UpdateAsync(
                outputPath,
                samplesPath,
                includedItems,
                now);
            await JsonDataStore.WriteAsync(
                diagnosticsPath,
                new CollectionDiagnosticsDocument
                {
                    LastRunAtUtc = now,
                    Sources = diagnostics
                });
            foreach (var diagnostic in diagnostics)
            {
                Console.WriteLine(
                    $"SOURCE {diagnostic.SourceName}: enabled={diagnostic.Enabled}; status={diagnostic.Status}; "
                    + $"feed={diagnostic.FeedUrl ?? "none"}; classification={diagnostic.RssClassification ?? "unknown"}; "
                    + $"returned={diagnostic.ItemsReturned}; Coventry={diagnostic.CoventryMatches}; "
                    + $"transfer={diagnostic.TransferMatches}; included={diagnostic.Included}; "
                    + $"failures={diagnostic.ConsecutiveFailures}; empty={diagnostic.ConsecutiveEmptyRuns}; "
                    + $"cooldown={diagnostic.CooldownUntilUtc?.ToString("O") ?? "none"}; "
                    + $"message={diagnostic.Message ?? "none"}");
            }
            Console.WriteLine(
                $"Fetched {result.SuccessfulFeeds} feed(s); {result.FailedFeeds} fetch(es) failed; "
                + $"processed {includedItems.Count} matching item(s), retained {document.Rumours.Count} rumour(s) "
                + $"({(document.IsSampleData ? "fictional sample fallback" : document.IsStaleData ? "stale-data fallback" : "live data")}); "
                + $"wrote {Path.GetFullPath(outputPath)}.");
            break;
        }
        case "discover-sources":
        {
            var sourcesPath = ReadOption(args, "--sources") ?? Path.Combine("collector", "sources.json");
            var candidatesPath = ReadOption(args, "--candidates") ?? Path.Combine("collector", "discovery-candidates.json");
            var diagnosticsPath = ReadOption(args, "--diagnostics") ?? Path.Combine("collector", "source-discovery-report.json");
            var documentationPath = ReadOption(args, "--docs") ?? Path.Combine("docs", "sources.md");
            var cachePath = ReadOption(args, "--cache") ?? Path.Combine("site", "data", "feed-cache.json");
            using var client = FeedCollector.CreateHttpClient();
            var discovery = new SourceDiscovery(client);
            var report = await discovery.RunAsync(
                sourcesPath,
                candidatesPath,
                diagnosticsPath,
                documentationPath,
                cachePath);
            foreach (var decision in report.Decisions)
            {
                Console.WriteLine($"DISCOVERY {decision}");
            }
            Console.WriteLine(
                $"Source check completed on {report.CheckedOn:yyyy-MM-dd}; "
                + $"{report.Diagnostics.Count} source diagnostic(s) recorded.");
            break;
        }
        case "preview":
            await StaticPreviewServer.RunAsync(Path.Combine(Environment.CurrentDirectory, "site"), 5088);
            break;
        case "help":
        case "--help":
        case "-h":
            Console.WriteLine("Sky Blue Rumour Mill collector");
            Console.WriteLine("  collect [--sources path] [--output path] [--cache path] [--diagnostics path] [--samples path]  Fetch enabled RSS feeds and preserve the last good data");
            Console.WriteLine("  discover-sources [--sources path] [--candidates path] [--diagnostics path]  Validate reviewed RSS candidates and source health");
            Console.WriteLine("  preview                                  Serve the site at http://localhost:5088");
            break;
        default:
            Console.Error.WriteLine($"Unknown command: {command}");
            return 2;
    }

    return 0;
}
catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Operation failed: {exception.Message}");
    return 1;
}

static string? ReadOption(string[] arguments, string option)
{
    var index = Array.IndexOf(arguments, option);
    if (index < 0)
    {
        return null;
    }

    if (index + 1 >= arguments.Length || arguments[index + 1].StartsWith("--", StringComparison.Ordinal))
    {
        throw new ArgumentException($"Expected a path after {option}.");
    }

    return arguments[index + 1];
}
