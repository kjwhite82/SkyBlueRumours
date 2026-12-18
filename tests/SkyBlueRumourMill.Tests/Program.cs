using System.Text.Json;
using System.Text;
using System.Net;
using System.Globalization;
using SkyBlueRumourMill.Collector;

var tests = new (string Name, Func<Task> Run)[]
{
    ("parses saved RSS and Atom fixtures and filters transfer headlines", ParseFeeds),
    ("loads enabled RSS and news-aggregator sources and enforces RSS-NO kill switches", SourceConfiguration),
    ("accepts RSS-CAUTION sources without legal-rating filtering", AcceptsClearedAmber),
    ("parses Reddit title metadata without post body or author data", ParsesRedditMetadata),
    ("fetches enabled sources once and honors the 30-minute interval", CollectsEnabledSourceOnce),
    ("continues after blocked, broken and slow sources", HandlesSourceFailures),
    ("honors cooldowns, Retry-After, ETag and Last-Modified", HonorsHttpCachingAndCooldown),
    ("daily source checks add valid candidates and reject unsafe or irrelevant ones", DiscoversCandidates),
    ("preserves saved data and uses fictional samples only as fallback", PreservesDataOnEmptyCollection),
    ("deduplicates canonical URLs and similar headlines", Deduplicates),
    ("classifies rumour types and credibility", Classifies),
    ("scores outrageousness transparently", ScoresOutrageousness),
    ("generates valid JSON and preserves the 90-day archive", GeneratesJson)
};

var failures = new List<string>();
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception exception)
    {
        failures.Add($"{test.Name}: {exception.Message}");
        Console.Error.WriteLine($"FAIL {test.Name}: {exception}");
    }
}

Console.WriteLine($"{tests.Length - failures.Count}/{tests.Length} tests passed.");
return failures.Count == 0 ? 0 : 1;

static Task ParseFeeds()
{
    var rss = File.ReadAllText(Fixture("rumours.rss"));
    var rssItems = FeedCollector.ParseFeed(
        rss,
        new FeedDescriptor(
            "Fixture Green",
            "https://fixture.example/rss",
            SourceId: "fixture-green",
            AttributionText: "Fixture Green"));
    Assert(rssItems.Count == 3, "All feed entries should be parsed so diagnostics can count unmatched items.");
    Assert(rssItems[0].SourceName == "Fixture Green", "The configured publisher name should be retained.");
    Assert(rssItems[0].PublishedAtUtc?.Year == 2026, "RSS publication date should be parsed.");
    Assert(rssItems[0].Url == "https://publisher.example/rumour?utm_source=feed", "Original feed links should be retained.");
    Assert(rssItems.Count(item => RumourProcessor.IsRelevantHeadline(item.Headline)) == 1, "Only the relevant transfer headline should be included.");
    Assert(!RumourProcessor.IsRelevantHeadline("Coventry City season ticket prices and stadium update"), "General club news should be excluded.");
    Assert(!RumourProcessor.IsRelevantHeadline("Man City transfer news, rumours and gossip"), "Transfer news unrelated to Coventry should be excluded.");
    Assert(RumourProcessor.IsRelevantHeadline("Coventry City linked with a new forward"), "Transfer links should be included.");
    Assert(RumourProcessor.IsRelevantHeadline("Coventry City transfer news: Sky Blues in the mix for a striker"),
        "Transfer news with a speculation signal should be included.");
    Assert(RumourProcessor.IsRelevantHeadline("Sky Blues make an offer for a striker"), "Sky Blues offers should be included.");
    Assert(RumourProcessor.IsRelevantHeadline("CCFC are keeping tabs on a midfielder"), "CCFC monitoring should be included.");
    Assert(RumourProcessor.IsRelevantHeadline("Frank Lampard approaches a target", ["Frank Lampard"]), "Verified Coventry coach aliases should be included.");
    Assert(!RumourProcessor.IsRelevantHeadline("Coventry City injury update"), "Injury-only news should be excluded.");
    Assert(!RumourProcessor.IsRelevantHeadline("Joe Cole urges Coventry City to back Frank Lampard in January transfer window"),
        "A general transfer-window opinion without transfer intent should be excluded.");
    Assert(!RumourProcessor.IsRelevantHeadline("Transfer windows, squads and 100 up - inside a Coventry City press conference"),
        "A general transfer-window or press-conference item without speculation should be excluded.");
    Assert(!RumourProcessor.IsRelevantHeadline("Get even more Coventry City transfer news and analysis for £1"),
        "A generic transfer-news promotion without a rumour signal should be excluded.");
    Assert(!RumourProcessor.IsRelevantHeadline("Get even more Coventry City transfer news and analysis for £1 with our Winter Sale"),
        "A sale promotion should not be mistaken for a player sale.");
    Assert(RumourProcessor.IsRelevantHeadline("Leeds United set sights on signing Coventry City star as January sale stance emerges"),
        "A genuine player-sale headline should remain eligible.");
    Assert(!RumourProcessor.IsRelevantHeadline("Coventry City Loan Watch: defender finally getting his chance"),
        "A general loan-development feature without transfer intent should be excluded.");

    var taggedRumour = new RumourProcessor().Create(
        new FeedItem("Sheffield United target a Coventry City defender", "https://fixture.example/story", "Fixture", DateTimeOffset.UtcNow),
        DateTimeOffset.UtcNow);
    Assert(taggedRumour.Tags.Contains("sheffield", StringComparer.Ordinal),
        "Headline tags should retain the full token when the headline uses uppercase letters.");

    const string atom = """
        <feed xmlns="http://www.w3.org/2005/Atom"><entry>
          <title>Sky Blues in the mix for a shock transfer</title>
          <link href="https://publisher.example/atom"/>
          <updated>2026-12-17T11:00:00Z</updated>
        </entry></feed>
        """;
    var atomItems = FeedCollector.ParseFeed(atom, new FeedDescriptor("Fixture Atom", "https://fixture.example/atom"));
    Assert(atomItems.Count == 1 && atomItems[0].Url.EndsWith("/atom", StringComparison.Ordinal), "Atom links should be parsed.");

    var aggregatorFeed = File.ReadAllText(Fixture("news-aggregators.rss"));
    var googleItems = FeedCollector.ParseFeed(
        aggregatorFeed,
        new FeedDescriptor(
            "Google News",
            "https://news.google.com/rss/search?q=coventry",
            SourceId: "google-news-coventry-transfer"));
    Assert(googleItems[0].SourceName == "Football League World",
        "Google News publisher attribution should use the RSS source element.");
    Assert(new Uri(googleItems[0].Url).Host == "news.google.com",
        "Google News item links should retain the feed-provided redirect.");

    var bingItems = FeedCollector.ParseFeed(
        aggregatorFeed,
        new FeedDescriptor(
            "Bing News",
            "https://www.bing.com/news/search?q=coventry&format=rss",
            SourceId: "bing-news-coventry-transfer"));
    Assert(bingItems[1].Url == "https://example.co.uk/coventry/transfer?id=7&src=feed",
        "Bing News links should use the embedded HTTPS publisher URL when available.");
    Assert(bingItems[1].SourceName == "Bing News (example.co.uk)",
        "Bing News attribution should include the publisher host without inventing a publisher name.");

    AssertThrows<System.Xml.XmlException>(() =>
        FeedCollector.ParseFeed("<not-xml", new FeedDescriptor("broken", "https://example.test")));
    return Task.CompletedTask;
}

static async Task SourceConfiguration()
{
    var registry = await SourceRegistry.LoadAsync(Path.Combine(AppContext.BaseDirectory, "sources.json"));
    Assert(registry.Sources.Count == 13, "Expected the existing feeds, authorized restricted feeds, and blocked forum record.");
    Assert(registry.Sources.All(source => source.LegalRating is "green" or "amber" or "red"), "Every source needs a known legal rating.");
    Assert(registry.Sources.Count(source => source.Enabled) == 12, "All accessible and authorized feeds should be enabled.");
    Assert(registry.Sources.Where(source => source.Enabled)
            .All(source => source.RssClassification is "rss-ok" or "rss-caution"),
        "Enabled sources need an allowed RSS classification.");
    var newlyAuthorizedIds = new[]
    {
        "coventrylive-transfer",
        "bbc-coventry-city",
        "guardian-football",
        "teamtalk-football",
        "football365",
        "talksport-football",
        "youtube-all-things-sky-blue",
        "youtube-sky-blue-fans-tv"
    };
    var newlyAuthorizedSources = registry.Sources
        .Where(source => newlyAuthorizedIds.Contains(source.Id, StringComparer.Ordinal))
        .ToList();
    Assert(newlyAuthorizedSources.Count == newlyAuthorizedIds.Length
            && newlyAuthorizedSources.All(source => source.Enabled
                && source.RssClassification == "rss-caution"
                && source.LegalRating == "amber"
                && source.PublicMetadataUseApproved
                && source.AllowedFields.SequenceEqual(["headline", "sourceName", "publishedAt", "canonicalUrl"])),
        "Written-permission sources should be enabled, caution-classified and metadata-only.");
    var blockedForum = registry.Sources.Single(source => source.Id == "skybluestalk-coventry-forum");
    Assert(!blockedForum.Enabled && blockedForum.RssClassification == "rss-no",
        "The forum's HTTP 403 must remain disabled until the public endpoint works without bypassing the block.");
    Assert(registry.Sources.Where(source => source.Id is "google-news-coventry-transfer" or "bing-news-coventry-transfer")
            .All(source => source.RssClassification == "rss-caution"
                && source.LegalRating == "amber"
                && source.AllowedFields.SequenceEqual(["headline", "sourceName", "publishedAt", "canonicalUrl"])),
        "News aggregators should stay caution-classified and metadata-only.");
    Assert(registry.Sources.Single(source => source.Id == "google-news-coventry-transfer").RobotsAllowed,
        "Google feed collection is enabled only under the user's confirmed written permission overriding the robots rule.");

    var disabledAmber = CreateSource("amber-off", enabled: false, legalRating: "amber", automationAllowed: false);
    using var handler = new StubHandler((_, _) => throw new InvalidOperationException("Disabled AMBER source must not be fetched."));
    using var client = new HttpClient(handler);
    var result = await CollectWith([disabledAmber], client);
    Assert(result.Items.Count == 0 && handler.RequestCount == 0, "The AMBER kill switch should prevent network access.");

    var enabledRssNo = CreateSource("rss-no-on", enabled: true, legalRating: "green", automationAllowed: true)
        with { RssClassification = "rss-no" };
    var invalid = new SourceRegistry { Sources = [enabledRssNo] };
    AssertThrows<InvalidDataException>(invalid.Validate);
    using var redHandler = new StubHandler((_, _) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
    using var redClient = new HttpClient(redHandler);
    await AssertThrowsAsync<InvalidDataException>(() => CollectWith([enabledRssNo], redClient));
    Assert(redHandler.RequestCount == 0, "Invalid RSS-NO configuration must be rejected before any request.");

    var redLegalRating = CreateSource("red-rating-metadata", enabled: true, legalRating: "red", automationAllowed: true)
        with { RssClassification = "rss-ok" };
    using var metadataHandler = new StubHandler((_, _) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(File.ReadAllText(Fixture("rumours.rss")), Encoding.UTF8, "application/rss+xml")
        }));
    using var metadataClient = new HttpClient(metadataHandler);
    var collected = await CollectWith([redLegalRating], metadataClient);
    Assert(metadataHandler.RequestCount == 1 && collected.Items.Count == 1,
        "Legacy legalRating metadata must not exclude an RSS-OK source.");
}

static async Task AcceptsClearedAmber()
{
    var source = CreateSource(
        "amber-cleared",
        enabled: true,
        legalRating: "amber",
        automationAllowed: true,
        cacheItems: false);
    using var handler = new StubHandler((_, _) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(File.ReadAllText(Fixture("rumours.rss")), Encoding.UTF8, "application/rss+xml")
        }));
    using var client = new HttpClient(handler);
    var result = await CollectWith([source], client);
    Assert(result.Items.Count == 1, "A cleared AMBER source should be included; rating alone must not exclude it.");
    Assert(result.Items[0].LegalRating == "amber", "The legal rating should remain available for display.");
    Assert(result.Diagnostics.Single().Included == 1, "Diagnostics should report the final included count.");
    Assert(result.Diagnostics.Single().RssClassification == "rss-caution",
        "RSS classification should appear in source diagnostics.");
    Assert(result.Diagnostics.Single().FeedUrl == source.FeedUrl,
        "The feed URL should appear in source diagnostics.");
}

static async Task ParsesRedditMetadata()
{
    var source = CreateSource(
        "reddit-ccfc",
        enabled: true,
        legalRating: "amber",
        automationAllowed: true,
        type: "api",
        apiUrl: "https://oauth.reddit.example/r/ccfc/new",
        credentialEnvironmentVariable: "REDDIT_ACCESS_TOKEN",
        cacheItems: false,
        minimumFetchIntervalMinutes: 0);
    var previousToken = Environment.GetEnvironmentVariable("REDDIT_ACCESS_TOKEN");
    Environment.SetEnvironmentVariable("REDDIT_ACCESS_TOKEN", "fixture-token");
    try
    {
        var fixture = File.ReadAllText(Fixture("reddit-listing.json"));
        using var handler = new StubHandler((request, _) =>
        {
            Assert(request.Headers.Authorization?.Scheme == "Bearer", "Reddit requests must use authorized API credentials.");
            Assert(request.Headers.Authorization?.Parameter == "fixture-token", "The bearer token must come from the configured environment variable.");
            return Task.FromResult(JsonResponse(fixture));
        });
        using var client = new HttpClient(handler);
        var result = await CollectWith([source], client);
        Assert(result.Items.Count == 1, "Only the transfer-related subreddit title should be selected.");
        Assert(result.Items[0].SourceName == "Reddit — r/ccfc", "The configured Reddit attribution should be retained.");
        Assert(result.Items[0].Url == "https://www.reddit.com/r/ccfc/comments/abc123/shock_striker/", "The canonical Reddit post link should be constructed.");
        var output = JsonSerializer.Serialize(result.Items, JsonDataStore.Options);
        Assert(!output.Contains("must-not-be-copied", StringComparison.Ordinal)
            && !output.Contains("Private user post body", StringComparison.Ordinal),
            "Author data and post body must not enter stored source items.");
        Assert(handler.RequestCount == 1, "A configured source should be requested no more than once per collection.");
    }
    finally
    {
        Environment.SetEnvironmentVariable("REDDIT_ACCESS_TOKEN", previousToken);
    }
}

static async Task CollectsEnabledSourceOnce()
{
    var source = CreateSource(
        "fixture-green",
        enabled: true,
        legalRating: "green",
        automationAllowed: true,
        cacheItems: true);
    var fixture = File.ReadAllText(Fixture("rumours.rss"));
    using var handler = new StubHandler((_, _) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(fixture, Encoding.UTF8, "application/rss+xml")
        }));
    using var client = new HttpClient(handler);
    var directory = NewTempDirectory();
    try
    {
        var sourcesPath = Path.Combine(directory, "sources.json");
        var cachePath = Path.Combine(directory, "cache.json");
        await WriteRegistryAsync(sourcesPath, [source]);
        var collector = new FeedCollector(client);
        var first = await collector.CollectAsync(cachePath, sourcesPath);
        var second = await collector.CollectAsync(cachePath, sourcesPath);
        Assert(first.Items.Count == 1 && first.SuccessfulFeeds == 1, "A fixture GREEN feed should return one relevant result.");
        Assert(second.Items.Count == 1, "The permitted cached item should be available during the rate-limit window.");
        Assert(handler.RequestCount == 1, "The daily source interval must prevent a second request.");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
}

static async Task HandlesSourceFailures()
{
    var source = CreateSource("failure-fixture", enabled: true, legalRating: "green", automationAllowed: true);
    var responses = new Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>[]
    {
        (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)),
        (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
        (_, _) => Task.FromException<HttpResponseMessage>(new TaskCanceledException("Fixture timeout"))
    };

    foreach (var response in responses)
    {
        using var handler = new StubHandler(response);
        using var client = new HttpClient(handler);
        var result = await CollectWith([source], client);
        Assert(result.FailedFeeds == 1 && result.Items.Count == 0, "A failed source should be reported without aborting collection.");
        Assert(handler.RequestCount == 1, "Blocked, broken and slow endpoints must not be retried.");
    }
}

static async Task HonorsHttpCachingAndCooldown()
{
    var directory = NewTempDirectory();
    try
    {
        var source = CreateSource(
            "etag-fixture",
            enabled: true,
            legalRating: "green",
            automationAllowed: true,
            cacheItems: true);
        var sourcesPath = Path.Combine(directory, "sources.json");
        var cachePath = Path.Combine(directory, "cache.json");
        await WriteRegistryAsync(sourcesPath, [source]);
        var previousFetch = DateTimeOffset.UtcNow.AddHours(-2);
        var cachedItem = new FeedItem(
            "Coventry City linked with a striker",
            "https://publisher.example/striker",
            source.Name,
            previousFetch,
            SourceId: source.Id,
            LegalRating: source.LegalRating,
            AttributionText: source.AttributionText);
        var cache = new FeedCache
        {
            Feeds = new Dictionary<string, FeedCacheEntry>(StringComparer.Ordinal)
            {
                [source.Id] = new FeedCacheEntry(
                    "\"v1\"",
                    previousFetch,
                    [cachedItem],
                    previousFetch,
                    LastItemsReturned: 1,
                    LastCoventryMatches: 1,
                    LastTransferMatches: 1)
            }
        };
        await JsonDataStore.WriteAsync(cachePath, cache);
        using (var handler = new StubHandler((request, _) =>
        {
            Assert(request.Headers.IfNoneMatch.Any(tag => tag.Tag == "\"v1\""), "ETag should be sent conditionally.");
            Assert(request.Headers.IfModifiedSince.HasValue, "Last-Modified should be sent conditionally.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
        }))
        using (var client = new HttpClient(handler))
        {
            var result = await new FeedCollector(client).CollectAsync(cachePath, sourcesPath);
            Assert(result.Items.Count == 1 && result.Diagnostics.Single().Status == "not-modified",
                "A 304 should reuse explicitly cacheable items.");
        }

        using var cooldownHandler = new StubHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(2));
            return Task.FromResult(response);
        });
        using var cooldownClient = new HttpClient(cooldownHandler);
        var cooldownCachePath = Path.Combine(directory, "cooldown-cache.json");
        var firstFailure = await new FeedCollector(cooldownClient).CollectAsync(cooldownCachePath, sourcesPath);
        Assert(firstFailure.FailedFeeds == 1, "HTTP 429 should be reported as a failed fetch.");
        var secondAttempt = await new FeedCollector(cooldownClient).CollectAsync(cooldownCachePath, sourcesPath);
        Assert(secondAttempt.Diagnostics.Single().Status == "cooldown", "Retry-After should suppress the next request.");
        Assert(cooldownHandler.RequestCount == 1, "The source must not be fetched during its cooldown.");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
}

static async Task DiscoversCandidates()
{
    var directory = NewTempDirectory();
    try
    {
        var existing = CreateSource(
            "existing",
            enabled: false,
            legalRating: "green",
            automationAllowed: false);
        var registry = new SourceRegistry
        {
            Sources = [existing],
            CoventryPlayerCoachAliases = []
        };
        var sourcesPath = Path.Combine(directory, "sources.json");
        var candidatesPath = Path.Combine(directory, "candidates.json");
        var reportPath = Path.Combine(directory, "report.json");
        var docsPath = Path.Combine(directory, "sources.md");
        var cachePath = Path.Combine(directory, "cache.json");
        await File.WriteAllTextAsync(sourcesPath, JsonSerializer.Serialize(registry, JsonDataStore.Options));
        await File.WriteAllTextAsync(docsPath, $"before\n<!-- AUTO SOURCE DISCOVERY START -->\nold\n<!-- AUTO SOURCE DISCOVERY END -->\nafter\n");

        var recentFeed = File.ReadAllText(Fixture("rumours.rss"))
            .Replace(
                "Fri, 18 Dec 2026 12:00:00 GMT",
                DateTimeOffset.UtcNow.ToString("r", CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
        var irrelevantFeed = """
            <rss version="2.0"><channel><item>
            <title>Coventry City injury update before Saturday</title>
            <link>https://publisher.example/injury</link>
            <pubDate>Fri, 18 Dec 2026 12:00:00 GMT</pubDate>
            </item></channel></rss>
            """;
        using var handler = new StubHandler((request, _) =>
        {
            var host = request.RequestUri?.Host;
            if (host == "broken.example")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            }
            var feed = host == "irrelevant.example" ? irrelevantFeed : recentFeed;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(feed, Encoding.UTF8, "application/rss+xml")
            });
        });
        using var client = new HttpClient(handler);
        var candidates = new SourceDiscoveryPlan
        {
            SearchTerms = ["Coventry City transfer rumour"],
            MaxNewSourcesPerRun = 3,
            Candidates =
            [
                new SourceDiscoveryCandidate(
                    CreateCandidate("existing", "duplicate.example"),
                    "Reviewed fixture licence."),
                new SourceDiscoveryCandidate(
                    CreateCandidate("valid-new", "valid.example", legalRating: "amber") with { TermsUrl = null },
                    "Public feed path and RSS evidence reviewed."),
                new SourceDiscoveryCandidate(
                    CreateCandidate("broken-new", "broken.example"),
                    "Reviewed fixture licence."),
                new SourceDiscoveryCandidate(
                    CreateCandidate("irrelevant-new", "irrelevant.example"),
                    "Reviewed fixture licence."),
                new SourceDiscoveryCandidate(
                    CreateCandidate("red-new", "red.example", legalRating: "red"),
                    "No permission.")
            ]
        };
        await File.WriteAllTextAsync(candidatesPath, JsonSerializer.Serialize(candidates, JsonDataStore.Options));

        var report = await new SourceDiscovery(client).RunAsync(
            sourcesPath,
            candidatesPath,
            reportPath,
            docsPath,
            cachePath);
        var savedRegistry = await SourceRegistry.LoadAsync(sourcesPath);
        Assert(savedRegistry.Sources.Count == 2, "Only the unique valid candidate should be added.");
        Assert(savedRegistry.Sources.Single(source => source.Id == "valid-new").Enabled,
            "A reviewed, valid and recent RSS-CAUTION candidate should be enabled without a terms URL.");
        Assert(savedRegistry.Sources.Single(source => source.Id == "valid-new").RssClassification == "rss-caution",
            "The RSS-CAUTION classification should be preserved.");
        Assert(handler.RequestCount == 3, "Duplicate and RED candidates must be rejected before fetching.");
        Assert(report.Decisions.Any(decision => decision.Contains("duplicate", StringComparison.OrdinalIgnoreCase)),
            "Duplicate decisions should be logged.");
        Assert(report.Decisions.Any(decision => decision.Contains("HTTP 403", StringComparison.Ordinal)),
            "Blocked endpoints should be logged without retries.");
        Assert(report.Decisions.Any(decision => decision.Contains("no Coventry transfer", StringComparison.OrdinalIgnoreCase)),
            "Irrelevant feeds should be rejected and logged.");
        Assert((await File.ReadAllTextAsync(docsPath)).Contains("Daily discovery and health check", StringComparison.Ordinal),
            "The source audit should be updated with the daily decision log.");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
}

static async Task PreservesDataOnEmptyCollection()
{
    var directory = NewTempDirectory();
    try
    {
        var outputPath = Path.Combine(directory, "rumours.json");
        var samplePath = Path.Combine(AppContext.BaseDirectory, "sample-rumours.json");
        var now = DateTimeOffset.UtcNow;
        var liveRumour = new RumourProcessor().Create(
            new FeedItem(
                "Coventry City linked with a new striker",
                "https://publisher.example/live",
                "Fixture source",
                now,
                SourceId: "fixture"),
            now);
        await JsonDataStore.WriteAsync(outputPath, new RumourDocument
        {
            LastUpdatedUtc = now.AddHours(-1),
            Rumours = [liveRumour]
        });

        var updater = new RumourDataUpdater();
        var preserved = await updater.UpdateAsync(outputPath, samplePath, [], now);
        Assert(preserved.Rumours.Count == 1 && preserved.Rumours[0].Id == liveRumour.Id,
            "An empty run must preserve the previous live data.");
        Assert(preserved.IsStaleData && preserved.LastUpdatedUtc == now.AddHours(-1),
            "An empty run should mark old data stale without changing its last-good timestamp.");

        var emptyPath = Path.Combine(directory, "fresh.json");
        var fallback = await updater.UpdateAsync(emptyPath, samplePath, [], now);
        Assert(fallback.IsSampleData && fallback.Rumours.Count > 0,
            "No prior live data should produce the fictional sample fallback.");
        Assert(fallback.Rumours.All(rumour => rumour.Url.Length == 0 && rumour.Headline.StartsWith("ILLUSTRATIVE SAMPLE", StringComparison.Ordinal)),
            "Fallback items must be clearly fictional and must not invent source links.");
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
}

static Task Deduplicates()
{
    var tracked = RumourProcessor.CanonicalUrl("https://Example.com/story/?utm_source=rss&fbclid=abc&id=4");
    var clean = RumourProcessor.CanonicalUrl("https://example.com/story?id=4");
    Assert(tracked == clean, "Tracking parameters and trailing slash should be removed.");

    Assert(RumourProcessor.HeadlinesAreSimilar(
        "Coventry City are linked with a new striker",
        "Coventry City linked with new striker"), "Near-identical headlines should match.");

    var processor = new RumourProcessor();
    var now = DateTimeOffset.UtcNow;
    var first = processor.Create(new FeedItem(
        "Coventry City are linked with a new striker",
        "https://example.com/story",
        "Example A",
        now.AddDays(-1),
        SourceId: "example-a",
        LegalRating: "green",
        AttributionText: "Example A"), now.AddDays(-2));
    var secondItem = new FeedItem(
        "Coventry City linked with new striker",
        "https://example.net/another",
        "Example B",
        now,
        SourceId: "example-b",
        LegalRating: "amber",
        AttributionText: "Example B");
    var second = processor.Create(secondItem, now);
    var merged = processor.MergeAndArchive([first], [
        secondItem
    ], now);
    Assert(merged.Count == 1, "Similar stories should collapse to one rumour.");
    Assert(merged[0].FirstSeenAtUtc == first.FirstSeenAtUtc, "First-seen date must survive a duplicate refresh.");
    Assert(merged[0].Sources.Count == 2, "Different publishers reporting the same rumour should remain linked.");
    Assert(merged[0].Summary.Length == 0, "The collector must not generate summaries from source content.");

    var sameDatePrior = processor.Create(
        new FeedItem("Coventry City linked with a midfielder", "https://example.org/refreshed", "Example", now),
        now);
    var refreshed = processor.MergeAndArchive(
        [sameDatePrior],
        [new FeedItem("Coventry City in €9m fight for a January signing", sameDatePrior.Url, "Example", now)],
        now);
    Assert(refreshed.Single().Headline.Contains("€9m fight", StringComparison.Ordinal),
        "A refreshed feed headline should replace an archived duplicate with the same publication date.");
    Assert(refreshed.Single().OutrageousnessScore > sameDatePrior.OutrageousnessScore,
        "Refreshed duplicate metadata should receive the current scoring rules.");
    return Task.CompletedTask;
}

static Task Classifies()
{
    Assert(RumourProcessor.ClassifyType("Coventry City linked with striker") == "incoming", "Incoming link classification failed.");
    Assert(RumourProcessor.ClassifyType("Forward set for loan move to Coventry City") == "loanIn", "Loan-in classification failed.");
    Assert(RumourProcessor.ClassifyType("Coventry City winger leaves on loan") == "loanOut", "Loan-out classification failed.");
    Assert(RumourProcessor.ClassifyType("Manager signs a new contract") == "managerCoach", "Manager classification should take priority.");
    Assert(RumourProcessor.ClassifyCredibility(new FeedItem("Linked with a target", "https://example.com/a", "Football League World", null)) == "plausibleRumour",
        "Known secondary transfer publishers should be classified as plausible rumours.");

    var official = new FeedItem(
        "Coventry City announce signing",
        "https://www.ccfc.co.uk/news/2026/december/signing/",
        "Coventry City FC",
        DateTimeOffset.UtcNow);
    Assert(RumourProcessor.ClassifyCredibility(official) == "confirmed", "Official announcement should be confirmed.");
    var officialRumour = new RumourProcessor().Create(official, DateTimeOffset.UtcNow);
    Assert(officialRumour.Type == "confirmedSigning", "Confirmed incoming report should be distinguished from an unverified link.");
    Assert(RumourProcessor.ClassifyCredibility(new FeedItem("Transfer update", "https://example.com/a", "Unfamiliar site", null)) == "weakRumour",
        "Unrated sources should be weak rumours.");
    Assert(RumourProcessor.ClassifyCredibility(new FeedItem("Transfer update", "https://bbc.com/sport/a", "BBC Sport", null)) == "reputableReport",
        "Recognised news sources should be reputable reports.");
    Assert(RumourProcessor.ClassifyCredibility(new FeedItem("Transfer update", "https://theguardian.com/football/a", "The Guardian", null)) == "reputableReport",
        "The Guardian should retain its established publisher credibility classification.");
    Assert(RumourProcessor.ClassifyCredibility(new FeedItem("Transfer update", "https://football365.com/news/a", "Football365", null)) == "plausibleRumour",
        "Football365 should be recognized as a secondary transfer-reporting source.");
    return Task.CompletedTask;
}

static Task ScoresOutrageousness()
{
    var calm = RumourProcessor.ScoreOutrageousness("Coventry City linked with a midfielder", "incoming", "weakRumour");
    var wild = RumourProcessor.ScoreOutrageousness("Coventry target world-class Premier League superstar on free transfer", "incoming", "weakRumour");
    var transferBattle = RumourProcessor.ScoreOutrageousness("Coventry City in €9m fight for January signing", "incoming", "weakRumour");
    var confirmed = RumourProcessor.ScoreOutrageousness("Signing announced", "confirmedSigning", "confirmed");
    Assert(calm.Score < wild.Score, "Blockbuster language should score higher.");
    Assert(wild.Score <= 10 && wild.Explanation.Contains("headline", StringComparison.Ordinal), "Score should be bounded and explained.");
    Assert(transferBattle.Score > calm.Score && transferBattle.Explanation.Contains("specific transfer fee", StringComparison.Ordinal),
        "Specific fees and transfer battles should increase and explain outrageousness.");
    Assert(confirmed.Score == 1, "Confirmed news should have the lowest outrageousness.");
    return Task.CompletedTask;
}

static async Task GeneratesJson()
{
    var now = DateTimeOffset.UtcNow;
    var processor = new RumourProcessor();
    var old = processor.Create(new FeedItem("Old Coventry transfer link", "https://example.com/old", "Example", now.AddDays(-100)), now);
    var recent = processor.Create(new FeedItem("Coventry City talks with a new target", "https://example.com/new", "Example", now), now);
    var archive = processor.MergeAndArchive([old], [
        new FeedItem(recent.Headline, recent.Url, recent.SourceName, recent.PublishedAtUtc)
    ], now);
    Assert(archive.Count == 1 && archive[0].Id == recent.Id, "Older than 90 days should be pruned while recent stories remain.");

    var document = new RumourDocument { LastUpdatedUtc = now, IsSampleData = false, Rumours = archive };
    var json = JsonSerializer.Serialize(document, JsonDataStore.Options);
    using var parsed = JsonDocument.Parse(json);
    Assert(parsed.RootElement.GetProperty("rumours").GetArrayLength() == 1, "Generated data should be valid JSON.");
    Assert(parsed.RootElement.GetProperty("rumours")[0].GetProperty("outrageousnessScore").GetInt32() is >= 1 and <= 10,
        "Generated score should be present and bounded.");

    var path = Path.Combine(Path.GetTempPath(), $"sb-rumours-{Guid.NewGuid():N}.json");
    try
    {
        await JsonDataStore.WriteAsync(path, document);
        var roundTrip = await JsonDataStore.ReadAsync<RumourDocument>(path);
        Assert(roundTrip.Rumours.Count == 1 && roundTrip.Rumours[0].Id == recent.Id, "JSON write/read should round-trip.");
    }
    finally
    {
        if (File.Exists(path)) File.Delete(path);
    }
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void AssertThrows<TException>(Action action) where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }
    throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
}

static async Task AssertThrowsAsync<TException>(Func<Task> action) where TException : Exception
{
    try
    {
        await action();
    }
    catch (TException)
    {
        return;
    }
    throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
}

static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

static SourceDefinition CreateSource(
    string id,
    bool enabled,
    string legalRating,
    bool automationAllowed,
    string type = "rss",
    string? apiUrl = null,
    string? credentialEnvironmentVariable = null,
    bool cacheItems = false,
    int minimumFetchIntervalMinutes = 30) =>
    new()
    {
        Id = id,
        Name = id == "reddit-ccfc" ? "Reddit — r/ccfc" : id,
        HomepageUrl = id == "reddit-ccfc" ? "https://www.reddit.com/r/ccfc/" : "https://fixture.example/",
        FeedUrl = type is "rss" or "atom" ? "https://fixture.example/feed" : null,
        ApiUrl = type == "api" ? apiUrl ?? "https://fixture.example/api" : null,
        Type = type,
        Enabled = enabled,
        LegalRating = legalRating,
        RssClassification = type is "rss" or "atom"
            ? legalRating == "amber" ? "rss-caution" : legalRating == "red" ? "rss-no" : "rss-ok"
            : "rss-ok",
        AutomationAllowed = automationAllowed,
        RobotsAllowed = true,
        PublicMetadataUseApproved = automationAllowed,
        AttributionText = id,
        AllowedFields = ["headline", "sourceName", "publishedAt", "canonicalUrl"],
        RateLimitNotes = "Fixture: at most once per collection.",
        TermsUrl = "https://fixture.example/terms",
        LastChecked = "2026-12-18",
        OutrageousnessPotential = 8,
        Restrictions = legalRating == "amber" ? "Fixture restrictions; disabled until resolved." : string.Empty,
        CredentialEnvironmentVariable = credentialEnvironmentVariable,
        MinimumFetchIntervalMinutes = minimumFetchIntervalMinutes,
        CacheItems = cacheItems,
        RetentionDays = 90,
        UseConditionalRequests = true
    };

static SourceDefinition CreateCandidate(
    string id,
    string host,
    string legalRating = "green") =>
    CreateSource(
        id,
        enabled: false,
        legalRating,
        automationAllowed: true,
        cacheItems: false) with
    {
        HomepageUrl = $"https://{host}/",
        FeedUrl = $"https://{host}/feed.xml",
        ApiUrl = null,
        Type = "rss",
        PublicMetadataUseApproved = true,
        TermsUrl = $"https://{host}/terms",
        Restrictions = legalRating == "amber" ? "Reviewed fixture restrictions." : string.Empty,
        MinimumFetchIntervalMinutes = 30
    };

static async Task WriteRegistryAsync(string path, List<SourceDefinition> sources)
{
    var registry = new SourceRegistry { Sources = sources };
    var json = JsonSerializer.Serialize(registry, JsonDataStore.Options);
    await File.WriteAllTextAsync(path, json);
}

static async Task<FeedCollectionResult> CollectWith(
    List<SourceDefinition> sources,
    HttpClient client)
{
    var directory = NewTempDirectory();
    try
    {
        var sourcesPath = Path.Combine(directory, "sources.json");
        var cachePath = Path.Combine(directory, "cache.json");
        await WriteRegistryAsync(sourcesPath, sources);
        return await new FeedCollector(client).CollectAsync(cachePath, sourcesPath);
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
}

static string NewTempDirectory()
{
    var path = Path.Combine(Path.GetTempPath(), $"sb-rumour-tests-{Guid.NewGuid():N}");
    Directory.CreateDirectory(path);
    return path;
}

static HttpResponseMessage JsonResponse(string json) =>
    new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

sealed class StubHandler(
    Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    private int _requestCount;
    public int RequestCount => Volatile.Read(ref _requestCount);

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _requestCount);
        return send(request, cancellationToken);
    }
}
