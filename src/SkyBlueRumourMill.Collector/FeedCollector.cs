using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace SkyBlueRumourMill.Collector;

public sealed class FeedCollector(HttpClient httpClient)
{
    public static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SkyBlueRumourMill/1.0 (+https://github.com; RSS reader)");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/rss+xml"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/atom+xml"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    public async Task<FeedCollectionResult> CollectAsync(
        string cachePath,
        string sourcesPath,
        CancellationToken cancellationToken = default)
    {
        var registry = await SourceRegistry.LoadAsync(sourcesPath, cancellationToken);
        var cache = File.Exists(cachePath)
            ? await JsonDataStore.ReadAsync<FeedCache>(cachePath, cancellationToken)
            : new FeedCache();
        var updatedFeeds = new Dictionary<string, FeedCacheEntry>(cache.Feeds, StringComparer.Ordinal);
        var items = new List<FeedItem>();
        var diagnostics = new List<SourceDiagnostic>();
        var successes = 0;
        var failures = 0;
        var now = DateTimeOffset.UtcNow;

        foreach (var source in registry.Sources)
        {
            var cached = cache.Feeds.GetValueOrDefault(source.Id);
            if (!source.Enabled)
            {
                diagnostics.Add(ToDiagnostic(source, "disabled", cached, "Source kill switch is off."));
                continue;
            }

            if (source.RssClassification == "rss-no")
            {
                diagnostics.Add(ToDiagnostic(source, "blocked-rss-no", cached, "RSS-NO sources are never fetched."));
                continue;
            }

            if (!source.AutomationAllowed)
            {
                diagnostics.Add(ToDiagnostic(source, "blocked-by-policy", cached, "Automated access has not been cleared."));
                continue;
            }

            if (!source.RobotsAllowed)
            {
                diagnostics.Add(ToDiagnostic(source, "blocked-by-robots", cached, "Robots or access rules prohibit this request."));
                continue;
            }

            if (!source.PublicMetadataUseApproved)
            {
                diagnostics.Add(ToDiagnostic(source, "needs-use-approval", cached, "Public metadata use has not been explicitly cleared."));
                continue;
            }

            if (cached?.CooldownUntilUtc is { } cooldownUntil && cooldownUntil > now)
            {
                var cachedItems = source.CacheItems ? cached.Items : [];
                items.AddRange(cachedItems);
                diagnostics.Add(ToDiagnostic(source, "cooldown", cached, $"Cooling down until {cooldownUntil:O}."));
                continue;
            }

            var minimumFetchInterval = Math.Max(30, source.MinimumFetchIntervalMinutes);
            if (cached?.LastFetchedAtUtc is { } lastFetched
                && lastFetched > now.AddMinutes(-minimumFetchInterval))
            {
                var cachedItems = source.CacheItems ? cached.Items : [];
                items.AddRange(cachedItems);
                diagnostics.Add(ToDiagnostic(source, "rate-limited", cached, $"Fetched within the last {minimumFetchInterval} minute(s)."));
                continue;
            }

            var result = await FetchAsync(source, cached, registry.CoventryPlayerCoachAliases, cancellationToken);
            updatedFeeds[source.Id] = result.CacheEntry;
            items.AddRange(result.Items);
            if (result.Succeeded)
            {
                successes++;
            }
            else
            {
                failures++;
            }
            diagnostics.Add(new SourceDiagnostic(
                source.Id,
                source.Name,
                source.Enabled,
                result.Status,
                result.ItemsReturned,
                result.CoventryMatches,
                result.TransferMatches,
                result.Items.Count,
                result.CacheEntry.ConsecutiveFailures,
                result.CacheEntry.ConsecutiveEmptyRuns,
                result.CacheEntry.CooldownUntilUtc,
                result.Message,
                source.FeedUrl,
                source.RssClassification));
        }

        await JsonDataStore.WriteAsync(cachePath, new FeedCache { Feeds = updatedFeeds }, cancellationToken);
        return new FeedCollectionResult
        {
            Items = items,
            SuccessfulFeeds = successes,
            FailedFeeds = failures,
            Diagnostics = diagnostics
        };
    }

    public static List<FeedItem> ParseFeed(
        string xml,
        FeedDescriptor feed,
        IReadOnlyCollection<string>? knownCoventryNames = null)
    {
        var document = XDocument.Parse(xml, LoadOptions.None);
        var entries = document.Descendants()
            .Where(element => element.Name.LocalName is "item" or "entry");
        var parsed = new List<FeedItem>();

        foreach (var entry in entries)
        {
            var headline = ChildValue(entry, "title");
            var linkElement = entry.Elements().FirstOrDefault(element => element.Name.LocalName == "link");
            var link = linkElement?.Attribute("href")?.Value ?? linkElement?.Value;
            if (string.IsNullOrWhiteSpace(headline))
            {
                continue;
            }

            headline = WebUtility.HtmlDecode(headline.Trim());
            if (!Uri.TryCreate(link?.Trim(), UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https"))
            {
                continue;
            }

            var publisherName = feed.SourceId == "google-news-coventry-transfer"
                ? ChildValue(entry, "source")
                : null;
            var bingOriginalUrl = feed.SourceId == "bing-news-coventry-transfer"
                ? TryGetBingOriginalUrl(uri)
                : null;
            if (bingOriginalUrl is not null)
            {
                uri = bingOriginalUrl;
            }

            var dateValue = ChildValue(entry, "pubDate")
                ?? ChildValue(entry, "published")
                ?? ChildValue(entry, "updated")
                ?? ChildValue(entry, "date");
            DateTimeOffset? publishedAt = DateTimeOffset.TryParse(
                dateValue,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsedDate)
                ? parsedDate
                : null;

            parsed.Add(new FeedItem(
                headline,
                uri.ToString(),
                !string.IsNullOrWhiteSpace(publisherName)
                    ? WebUtility.HtmlDecode(publisherName.Trim())
                    : bingOriginalUrl is not null
                        ? $"{feed.Name} ({DisplayHost(bingOriginalUrl)})"
                        : feed.Name,
                publishedAt,
                feed.SearchTerm,
                feed.SourceId,
                feed.LegalRating,
                feed.AttributionText,
                RumourProcessor.MentionsCoventry(headline, knownCoventryNames)));
        }

        return parsed;
    }

    private static Uri? TryGetBingOriginalUrl(Uri uri)
    {
        if (!uri.Host.Equals("www.bing.com", StringComparison.OrdinalIgnoreCase)
            || !uri.AbsolutePath.Equals("/news/apiclick.aspx", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        foreach (var parameter in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = parameter.Split('=', 2);
            if (parts.Length != 2
                || !Uri.UnescapeDataString(parts[0]).Equals("url", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = Uri.UnescapeDataString(parts[1].Replace('+', ' '));
            if (Uri.TryCreate(value, UriKind.Absolute, out var originalUrl)
                && originalUrl.Scheme == Uri.UriSchemeHttps
                && !originalUrl.IdnHost.Equals("bing.com", StringComparison.OrdinalIgnoreCase)
                && !originalUrl.IdnHost.EndsWith(".bing.com", StringComparison.OrdinalIgnoreCase))
            {
                return originalUrl;
            }
        }

        return null;
    }

    private static string DisplayHost(Uri uri) =>
        uri.IdnHost.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
            ? uri.IdnHost[4..]
            : uri.IdnHost;

    private async Task<FetchResult> FetchAsync(
        SourceDefinition source,
        FeedCacheEntry? cached,
        IReadOnlyCollection<string> knownCoventryNames,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!source.AutomationAllowed)
            {
                throw new InvalidDataException("automated access is not cleared for this source");
            }

            if (source.Type is not ("rss" or "atom" or "api"))
            {
                throw new InvalidDataException($"unsupported source type '{source.Type}'");
            }

            if (!Uri.TryCreate(source.EndpointUrl, UriKind.Absolute, out var endpoint)
                || endpoint.Scheme != Uri.UriSchemeHttps)
            {
                throw new InvalidDataException("source endpoint must be an absolute HTTPS URL");
            }

            if (source.Type == "api" && source.Id != "reddit-ccfc")
            {
                throw new InvalidDataException(
                    $"no approved API parser is available for '{source.Id}'; its endpoint will not be requested");
            }

            if (source.Id == "reddit-ccfc" && source.CredentialEnvironmentVariable is null)
            {
                throw new InvalidDataException("Reddit's authorized Data API requires an access-token environment variable.");
            }

            if (!string.IsNullOrWhiteSpace(source.CredentialEnvironmentVariable)
                && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(source.CredentialEnvironmentVariable)))
            {
                throw new InvalidDataException(
                    $"required credential is not configured in {source.CredentialEnvironmentVariable}");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, source.EndpointUrl);
            if (source.UseConditionalRequests)
            {
                if (cached?.ETag is not null && EntityTagHeaderValue.TryParse(cached.ETag, out var entityTag))
                {
                    request.Headers.IfNoneMatch.Add(entityTag);
                }
                if (cached?.LastModified is not null)
                {
                    request.Headers.IfModifiedSince = cached.LastModified;
                }
            }

            if (source.CredentialEnvironmentVariable is { Length: > 0 } environmentVariable)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue(
                    "Bearer",
                    Environment.GetEnvironmentVariable(environmentVariable));
            }

            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotModified && cached is not null)
            {
                var notModifiedCache = cached with
                {
                    LastFetchedAtUtc = DateTimeOffset.UtcNow,
                    ConsecutiveFailures = 0,
                    CooldownUntilUtc = null,
                    LastError = null
                };
                var unchangedItems = source.CacheItems ? cached.Items : [];
                return new FetchResult(
                    unchangedItems,
                    notModifiedCache,
                    true,
                    "not-modified",
                    cached.LastItemsReturned,
                    cached.LastCoventryMatches,
                    cached.LastTransferMatches,
                    null);
            }

            if (!response.IsSuccessStatusCode)
            {
                var statusCode = (int)response.StatusCode;
                var error = $"HTTP {statusCode} {response.ReasonPhrase}".Trim();
                return FailedResult(source, cached, error, response.Headers.RetryAfter, response.StatusCode);
            }

            if (response.Content.Headers.ContentLength is > 4_194_304)
            {
                return FailedResult(source, cached, "Feed response exceeded the 4 MiB safety limit.", null);
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (body.Length > 4_194_304)
            {
                return FailedResult(source, cached, "Feed response exceeded the 4 MiB safety limit.", null);
            }

            var items = source.Type switch
            {
                "rss" or "atom" => ParseFeed(body, new FeedDescriptor(
                    source.Name,
                    source.EndpointUrl,
                    SourceId: source.Id,
                    LegalRating: source.LegalRating,
                    AttributionText: source.AttributionText), knownCoventryNames),
                "api" when source.Id == "reddit-ccfc" => ParseReddit(body, source),
                _ => throw new InvalidDataException($"unsupported source type '{source.Type}'")
            };
            var coventryMatches = items.Count(item =>
                RumourProcessor.MentionsCoventry(item.Headline, knownCoventryNames)
                || item.SourceId == "reddit-ccfc");
            var transferMatches = items.Count(item => RumourProcessor.IsTransferHeadline(item.Headline));
            var relevantItems = items
                .Where(item => RumourProcessor.IsRelevantHeadline(item, knownCoventryNames))
                .Select(item => item with { CoventryContextVerified = true })
                .ToList();
            var consecutiveEmptyRuns = relevantItems.Count == 0
                ? (cached?.ConsecutiveEmptyRuns ?? 0) + 1
                : 0;
            var updatedCache = new FeedCacheEntry(
                response.Headers.ETag?.ToString() ?? cached?.ETag,
                response.Content.Headers.LastModified ?? cached?.LastModified,
                source.CacheItems ? relevantItems : [],
                DateTimeOffset.UtcNow,
                0,
                consecutiveEmptyRuns,
                null,
                null,
                items.Count,
                coventryMatches,
                transferMatches);
            var status = relevantItems.Count == 0 ? "empty-or-irrelevant" : "ok";
            return new FetchResult(
                relevantItems,
                updatedCache,
                true,
                status,
                items.Count,
                coventryMatches,
                transferMatches,
                relevantItems.Count == 0 ? "No current Coventry transfer-gossip headlines matched." : null);
        }
        catch (Exception exception) when (exception is HttpRequestException
            or TaskCanceledException
            or XmlException
            or JsonException
            or InvalidOperationException
            or InvalidDataException
            or UriFormatException)
        {
            return FailedResult(source, cached, exception.Message, null);
        }
    }

    private static FetchResult FailedResult(
        SourceDefinition source,
        FeedCacheEntry? cached,
        string error,
        RetryConditionHeaderValue? retryAfter,
        HttpStatusCode? statusCode = null)
    {
        var now = DateTimeOffset.UtcNow;
        var failures = (cached?.ConsecutiveFailures ?? 0) + 1;
        var backoffMinutes = statusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
            ? 7 * 24 * 60
            : statusCode == HttpStatusCode.TooManyRequests
                ? 60 * Math.Pow(2, Math.Min(failures - 1, 5))
                : Math.Min(24 * 60, 30 * Math.Pow(2, Math.Min(failures - 1, 5)));
        var cooldownUntil = retryAfter?.Date
            ?? (retryAfter?.Delta is { } delta ? now.Add(delta) : now.AddMinutes(backoffMinutes));
        if (cooldownUntil < now)
        {
            cooldownUntil = now.AddMinutes(30);
        }

        var entry = new FeedCacheEntry(
            cached?.ETag,
            cached?.LastModified,
            source.CacheItems ? cached?.Items ?? [] : [],
            now,
            failures,
            cached?.ConsecutiveEmptyRuns ?? 0,
            cooldownUntil,
            error,
            cached?.LastItemsReturned ?? 0,
            cached?.LastCoventryMatches ?? 0,
            cached?.LastTransferMatches ?? 0);
        Console.Error.WriteLine($"FAILED {source.Name}: {error}; cooldown until {cooldownUntil:O}.");
        return new FetchResult(
            source.CacheItems ? entry.Items : [],
            entry,
            false,
            "failed",
            entry.LastItemsReturned,
            entry.LastCoventryMatches,
            entry.LastTransferMatches,
            error);
    }

    private static SourceDiagnostic ToDiagnostic(
        SourceDefinition source,
        string status,
        FeedCacheEntry? cache,
        string? message) =>
        new(
            source.Id,
            source.Name,
            source.Enabled,
            status,
            cache?.LastItemsReturned ?? 0,
            cache?.LastCoventryMatches ?? 0,
            cache?.LastTransferMatches ?? 0,
            source.CacheItems ? cache?.Items.Count ?? 0 : 0,
            cache?.ConsecutiveFailures ?? 0,
            cache?.ConsecutiveEmptyRuns ?? 0,
            cache?.CooldownUntilUtc,
            message ?? cache?.LastError,
            source.FeedUrl,
            source.RssClassification);

    private static List<FeedItem> ParseReddit(string json, SourceDefinition source)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("data", out var listing)
            || !listing.TryGetProperty("children", out var children)
            || children.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Reddit API response did not contain a subreddit listing.");
        }

        var items = new List<FeedItem>();
        foreach (var child in children.EnumerateArray())
        {
            if (!child.TryGetProperty("data", out var post)
                || !post.TryGetProperty("title", out var titleElement)
                || titleElement.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var headline = titleElement.GetString()?.Trim();
            var permalink = post.TryGetProperty("permalink", out var permalinkElement)
                ? permalinkElement.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(headline)
                || string.IsNullOrWhiteSpace(permalink)
                || !permalink.StartsWith("/r/ccfc/", StringComparison.Ordinal))
            {
                continue;
            }

            DateTimeOffset? publishedAt = null;
            if (post.TryGetProperty("created_utc", out var created)
                && created.TryGetDouble(out var unixSeconds)
                && unixSeconds is >= 0 and <= 253402300799)
            {
                publishedAt = DateTimeOffset.FromUnixTimeSeconds((long)unixSeconds);
            }

            if (!Uri.TryCreate(source.HomepageUrl, UriKind.Absolute, out var homepageUri)
                || !Uri.TryCreate(homepageUri, permalink, out var postUrl)
                || postUrl.Scheme != Uri.UriSchemeHttps)
            {
                continue;
            }

            var item = new FeedItem(
                headline,
                postUrl.ToString(),
                source.Name,
                publishedAt,
                SourceId: source.Id,
                LegalRating: source.LegalRating,
                AttributionText: source.AttributionText);
            items.Add(item);
        }

        return items;
    }

    private static string? ChildValue(XElement element, string localName) =>
        element.Elements().FirstOrDefault(child => child.Name.LocalName == localName)?.Value;

    private sealed record FetchResult(
        List<FeedItem> Items,
        FeedCacheEntry CacheEntry,
        bool Succeeded,
        string Status,
        int ItemsReturned,
        int CoventryMatches,
        int TransferMatches,
        string? Message);
}
