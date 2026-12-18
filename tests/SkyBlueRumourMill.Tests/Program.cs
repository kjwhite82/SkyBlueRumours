using System.Text.Json;
using System.Text;
using System.Net;
using SkyBlueRumourMill.Collector;

var tests = new (string Name, Func<Task> Run)[]
{
    ("parses saved RSS and Atom fixtures and filters transfer headlines", ParseFeeds),
    ("loads source registry and enforces legal kill switches", SourceConfiguration),
    ("parses Reddit title metadata without post body or author data", ParsesRedditMetadata),
    ("fetches enabled sources once and honors daily cache intervals", CollectsEnabledSourceOnce),
    ("continues after blocked, broken and slow sources", HandlesSourceFailures),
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
    Assert(rssItems.Count == 1, "Expected one RSS entry.");
    Assert(rssItems[0].SourceName == "Fixture Green", "The configured publisher name should be retained.");
    Assert(rssItems[0].PublishedAtUtc?.Year == 2026, "RSS publication date should be parsed.");
    Assert(rssItems[0].Url == "https://publisher.example/rumour?utm_source=feed", "Original feed links should be retained.");
    Assert(!RumourProcessor.IsRelevantHeadline("Coventry City season ticket prices and stadium update"), "General club news should be excluded.");
    Assert(!RumourProcessor.IsRelevantHeadline("Man City transfer news, rumours and gossip"), "Transfer news unrelated to Coventry should be excluded.");
    Assert(RumourProcessor.IsRelevantHeadline("Coventry City linked with a new forward"), "Transfer links should be included.");

    const string atom = """
        <feed xmlns="http://www.w3.org/2005/Atom"><entry>
          <title>Sky Blues in the mix for a shock transfer</title>
          <link href="https://publisher.example/atom"/>
          <updated>2026-12-17T11:00:00Z</updated>
        </entry></feed>
        """;
    var atomItems = FeedCollector.ParseFeed(atom, new FeedDescriptor("Fixture Atom", "https://fixture.example/atom"));
    Assert(atomItems.Count == 1 && atomItems[0].Url.EndsWith("/atom", StringComparison.Ordinal), "Atom links should be parsed.");

    AssertThrows<System.Xml.XmlException>(() =>
        FeedCollector.ParseFeed("<not-xml", new FeedDescriptor("broken", "https://example.test")));
    return Task.CompletedTask;
}

static async Task SourceConfiguration()
{
    var registry = await SourceRegistry.LoadAsync(Path.Combine(AppContext.BaseDirectory, "sources.json"));
    Assert(registry.Sources.Count == 4, "Expected all discovered candidate sources in the registry.");
    Assert(registry.Sources.All(source => source.LegalRating is "green" or "amber" or "red"), "Every source needs a known legal rating.");
    Assert(registry.Sources.All(source => !source.Enabled), "No candidate with unresolved restrictions may be enabled.");
    Assert(registry.Sources.All(source => source.LegalRating != "red" || !source.Enabled), "RED sources must never be enabled.");

    var disabledAmber = CreateSource("amber-off", enabled: false, legalRating: "amber", automationAllowed: false);
    using var handler = new StubHandler((_, _) => throw new InvalidOperationException("Disabled AMBER source must not be fetched."));
    using var client = new HttpClient(handler);
    var result = await CollectWith([disabledAmber], client);
    Assert(result.Items.Count == 0 && handler.RequestCount == 0, "The AMBER kill switch should prevent network access.");

    var enabledRed = CreateSource("red-on", enabled: true, legalRating: "red", automationAllowed: true);
    var invalid = new SourceRegistry { Sources = [enabledRed] };
    AssertThrows<InvalidDataException>(invalid.Validate);
    using var redHandler = new StubHandler((_, _) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
    using var redClient = new HttpClient(redHandler);
    await AssertThrowsAsync<InvalidDataException>(() => CollectWith([enabledRed], redClient));
    Assert(redHandler.RequestCount == 0, "Invalid RED configuration must be rejected before any request.");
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
        minimumFetchIntervalHours: 0);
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
    return Task.CompletedTask;
}

static Task ScoresOutrageousness()
{
    var calm = RumourProcessor.ScoreOutrageousness("Coventry City linked with a midfielder", "incoming", "weakRumour");
    var wild = RumourProcessor.ScoreOutrageousness("Coventry target world-class Premier League superstar on free transfer", "incoming", "weakRumour");
    var confirmed = RumourProcessor.ScoreOutrageousness("Signing announced", "confirmedSigning", "confirmed");
    Assert(calm.Score < wild.Score, "Blockbuster language should score higher.");
    Assert(wild.Score <= 10 && wild.Explanation.Contains("headline", StringComparison.Ordinal), "Score should be bounded and explained.");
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
    int minimumFetchIntervalHours = 24) =>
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
        AutomationAllowed = automationAllowed,
        RobotsAllowed = true,
        AttributionText = id,
        AllowedFields = ["headline", "sourceName", "publishedAt", "canonicalUrl"],
        RateLimitNotes = "Fixture: at most once per collection.",
        TermsUrl = "https://fixture.example/terms",
        LastChecked = "2026-12-18",
        OutrageousnessPotential = 8,
        Restrictions = legalRating == "amber" ? "Fixture restrictions; disabled until resolved." : string.Empty,
        CredentialEnvironmentVariable = credentialEnvironmentVariable,
        MinimumFetchIntervalHours = minimumFetchIntervalHours,
        CacheItems = cacheItems,
        RetentionDays = 90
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
