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
        var updatedFeeds = new Dictionary<string, FeedCacheEntry>(StringComparer.Ordinal);
        var items = new List<FeedItem>();
        var successes = 0;
        var failures = 0;
        var now = DateTimeOffset.UtcNow;

        foreach (var source in registry.Sources.Where(source => source.Enabled))
        {
            if (!source.AutomationAllowed)
            {
                Console.Error.WriteLine($"SKIPPED {source.Name}: automated access is not cleared.");
                failures++;
                continue;
            }

            if (!source.RobotsAllowed)
            {
                Console.Error.WriteLine($"SKIPPED {source.Name}: robots/access permission is not cleared.");
                failures++;
                continue;
            }

            if (source.LegalRating == "amber" && string.IsNullOrWhiteSpace(source.Restrictions))
            {
                Console.Error.WriteLine($"SKIPPED {source.Name}: AMBER restrictions are not documented.");
                failures++;
                continue;
            }

            var cached = cache.Feeds.GetValueOrDefault(source.Id);
            if (cached?.LastFetchedAtUtc is { } lastFetched
                && source.MinimumFetchIntervalHours > 0
                && lastFetched > now.AddHours(-source.MinimumFetchIntervalHours))
            {
                Console.WriteLine($"SKIPPED {source.Name}: fetched within the last {source.MinimumFetchIntervalHours} hour(s).");
                updatedFeeds[source.Id] = cached;
                if (source.CacheItems)
                {
                    items.AddRange(cached.Items);
                }
                continue;
            }

            var result = await FetchAsync(source, cached, cancellationToken);
            if (result.CacheEntry is not null)
            {
                updatedFeeds[source.Id] = result.CacheEntry;
            }

            items.AddRange(result.Items);
            if (result.Succeeded)
            {
                successes++;
            }
            else
            {
                failures++;
            }
        }

        await JsonDataStore.WriteAsync(cachePath, new FeedCache { Feeds = updatedFeeds }, cancellationToken);
        return new FeedCollectionResult { Items = items, SuccessfulFeeds = successes, FailedFeeds = failures };
    }

    public static List<FeedItem> ParseFeed(string xml, FeedDescriptor feed)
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

            if (!RumourProcessor.IsRelevantHeadline(headline))
            {
                continue;
            }

            parsed.Add(new FeedItem(
                headline,
                uri.ToString(),
                feed.Name,
                publishedAt,
                feed.SearchTerm,
                feed.SourceId,
                feed.LegalRating,
                feed.AttributionText));
        }

        return parsed;
    }

    private async Task<FetchResult> FetchAsync(
        SourceDefinition source,
        FeedCacheEntry? cached,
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
            if (source.Type is "rss" or "atom" && source.CacheItems)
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
            if (response.StatusCode == HttpStatusCode.NotModified && cached is not null && source.CacheItems)
            {
                Console.WriteLine($"OK {source.Name}: 304 not modified; using {cached.Items.Count} cached item(s).");
                return new FetchResult(cached.Items, cached with { LastFetchedAtUtc = DateTimeOffset.UtcNow }, true);
            }

            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var items = source.Type switch
            {
                "rss" or "atom" => ParseFeed(body, new FeedDescriptor(
                    source.Name,
                    source.EndpointUrl,
                    SourceId: source.Id,
                    LegalRating: source.LegalRating,
                    AttributionText: source.AttributionText)),
                "api" when source.Id == "reddit-ccfc" => ParseReddit(body, source),
                _ => throw new InvalidDataException($"unsupported source type '{source.Type}'")
            };
            var storedItems = source.CacheItems ? items : [];
            var updatedCache = new FeedCacheEntry(
                source.CacheItems ? response.Headers.ETag?.ToString() : null,
                source.CacheItems ? response.Content.Headers.LastModified : null,
                storedItems,
                DateTimeOffset.UtcNow);
            if (items.Count == 0)
            {
                Console.Error.WriteLine($"NO MATCHES {source.Name}: response contained no current Coventry City transfer headlines.");
            }
            else
            {
                Console.WriteLine($"OK {source.Name}: {items.Count} Coventry City transfer item(s).");
            }
            return new FetchResult(items, updatedCache, true);
        }
        catch (Exception exception) when (exception is HttpRequestException
            or TaskCanceledException
            or XmlException
            or JsonException
            or InvalidOperationException
            or InvalidDataException
            or UriFormatException)
        {
            Console.Error.WriteLine($"FAILED {source.Name}: {exception.Message}");
            var cacheEntry = new FeedCacheEntry(
                cached?.ETag,
                cached?.LastModified,
                source.CacheItems ? cached?.Items ?? [] : [],
                DateTimeOffset.UtcNow);
            return new FetchResult(source.CacheItems ? cacheEntry.Items : [], cacheEntry, false);
        }
    }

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
            if (RumourProcessor.IsRelevantHeadline(item))
            {
                items.Add(item);
            }
        }

        return items;
    }

    private static string? ChildValue(XElement element, string localName) =>
        element.Elements().FirstOrDefault(child => child.Name.LocalName == localName)?.Value;

    private sealed record FetchResult(
        List<FeedItem> Items,
        FeedCacheEntry? CacheEntry,
        bool Succeeded);
}
