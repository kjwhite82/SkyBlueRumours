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
            var registry = await SourceRegistry.LoadAsync(sourcesPath);
            using var client = FeedCollector.CreateHttpClient();
            var collector = new FeedCollector(client);
            var result = await collector.CollectAsync(cachePath, sourcesPath);

            var current = await JsonDataStore.ReadAsync(outputPath);
            var processor = new RumourProcessor();
            var enabledSourceIds = registry.Sources
                .Where(source => source.Enabled
                    && source.AutomationAllowed
                    && source.LegalRating is ("green" or "amber")
                    && source.RetentionDays > 0)
                .Select(source => source.Id)
                .ToHashSet(StringComparer.Ordinal);
            var retained = current.IsSampleData
                ? []
                : current.Rumours
                    .Select(rumour => RetainEnabledSources(rumour, enabledSourceIds))
                    .Where(rumour => rumour is not null)
                    .Select(rumour => rumour!)
                    .ToList();
            var rumours = processor.MergeAndArchive(
                retained,
                result.Items,
                DateTimeOffset.UtcNow);
            var document = new RumourDocument
            {
                LastUpdatedUtc = DateTimeOffset.UtcNow,
                IsSampleData = false,
                Rumours = rumours
            };

            await JsonDataStore.WriteAsync(outputPath, document);
            Console.WriteLine(
                $"Collected {result.SuccessfulFeeds} source(s), {result.FailedFeeds} failed; wrote {rumours.Count} rumours to {Path.GetFullPath(outputPath)}.");
            break;
        }
        case "preview":
            await StaticPreviewServer.RunAsync(Path.Combine(Environment.CurrentDirectory, "site"), 5088);
            break;
        case "help":
        case "--help":
        case "-h":
            Console.WriteLine("Sky Blue Rumour Mill collector");
            Console.WriteLine("  collect [--sources path] [--output path] [--cache path]  Fetch enabled, cleared sources and update JSON data");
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

static Rumour? RetainEnabledSources(Rumour rumour, HashSet<string> enabledSourceIds)
{
    var sources = rumour.Sources.Count > 0
        ? rumour.Sources.Where(source => enabledSourceIds.Contains(source.SourceId)).ToList()
        : enabledSourceIds.Contains(rumour.SourceId)
            ? [new RumourSource(
                rumour.SourceId,
                rumour.SourceName,
                rumour.Url,
                rumour.PublishedAtUtc,
                rumour.LegalRating,
                rumour.SourceName)]
            : [];
    if (sources.Count == 0)
    {
        return null;
    }

    var primary = sources.OrderByDescending(source => source.PublishedAtUtc).First();
    return rumour with
    {
        Summary = string.Empty,
        SourceId = primary.SourceId,
        SourceName = primary.SourceName,
        Url = primary.Url,
        LegalRating = primary.LegalRating,
        Sources = sources
    };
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
