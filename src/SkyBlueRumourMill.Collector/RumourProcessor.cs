using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SkyBlueRumourMill.Collector;

public sealed class RumourProcessor
{
    private static readonly Regex FeePattern = new(@"[£€$]\s?\d+(?:\.\d+)?\s?(?:m|million|k|thousand)?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TokenPattern = new(@"[a-z0-9]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly string[] CoventryTerms = ["Coventry City", "Sky Blues", "CCFC"];
    private static readonly string[] TransferTerms =
    [
        "transfer", "rumour", "rumor", "gossip", "linked", "link", "interested",
        "interest", "target", "loan", "signing", "sign", "signs", "signed", "bid",
        "offer", "talks", "deal", "move", "swoop", "race", "battle", "monitoring",
        "keeping tabs", "watched", "scouted", "contract", "release clause",
        "departure", "exit", "leave", "leaves", "leaving", "sold", "sale", "wanted",
        "chase", "pursuit", "approach", "enquiry", "enquiries", "inquiry",
        "inquiries", "medical", "agreed", "agree", "fee"
    ];
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "at", "for", "from", "has", "have", "in", "is", "of", "on", "the", "to", "with"
    };

    public Rumour Create(FeedItem item, DateTimeOffset firstSeenAtUtc)
    {
        var type = ClassifyType(item.Headline);
        var credibility = ClassifyCredibility(item);
        if (credibility == "confirmed")
        {
            type = type switch
            {
                "incoming" => "confirmedSigning",
                "outgoing" => "confirmedDeparture",
                _ => type
            };
        }

        var (score, explanation) = ScoreOutrageousness(item.Headline, type, credibility);
        var tags = new List<string> { "Coventry City", "Transfer news" };
        if (item.SearchTerm is not null)
        {
            tags.Add(item.SearchTerm);
        }

        tags.AddRange(TokenPattern.Matches(item.Headline)
            .Select(match => match.Value.ToLowerInvariant())
            .Where(token => token.Length > 3 && !StopWords.Contains(token))
            .Distinct(StringComparer.Ordinal)
            .Take(6));

        return new Rumour
        {
            Id = CreateId(item.Url),
            Headline = item.Headline.Trim(),
            Summary = string.Empty,
            SourceName = item.SourceName,
            Url = item.Url,
            SourceId = item.SourceId,
            LegalRating = item.LegalRating,
            Sources =
            [
                new RumourSource(
                    item.SourceId,
                    item.SourceName,
                    item.Url,
                    item.PublishedAtUtc,
                    item.LegalRating,
                    item.AttributionText)
            ],
            PublishedAtUtc = item.PublishedAtUtc,
            FirstSeenAtUtc = firstSeenAtUtc,
            PlayerName = null,
            CurrentClub = null,
            LinkedClub = type is "incoming" or "loanIn" or "confirmedSigning" ? "Coventry City" : null,
            Type = type,
            ReportedFee = FeePattern.Match(item.Headline) is { Success: true } match ? match.Value : null,
            Credibility = credibility,
            OutrageousnessScore = score,
            OutrageousnessExplanation = explanation,
            Tags = tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        };
    }

    public List<Rumour> MergeAndArchive(
        IEnumerable<Rumour> existing,
        IEnumerable<FeedItem> incoming,
        DateTimeOffset now)
    {
        var candidates = existing
            .Where(IsRelevantRumour)
            .Concat(incoming
                .Where(item => IsRelevantHeadline(item))
                .Select(item => Create(item, now)))
            .OrderByDescending(rumour => rumour.PublishedAtUtc ?? rumour.FirstSeenAtUtc)
            .ToList();
        var unique = new List<Rumour>();

        foreach (var candidate in candidates)
        {
            var duplicateIndex = unique.FindIndex(existingRumour =>
                CanonicalUrl(existingRumour.Url) == CanonicalUrl(candidate.Url)
                || HeadlinesAreSimilar(existingRumour.Headline, candidate.Headline));
            if (duplicateIndex < 0)
            {
                unique.Add(candidate);
                continue;
            }

            var prior = unique[duplicateIndex];
            var preferred = candidate.PublishedAtUtc >= prior.PublishedAtUtc ? candidate : prior;
            unique[duplicateIndex] = preferred with
            {
                FirstSeenAtUtc = prior.FirstSeenAtUtc < candidate.FirstSeenAtUtc
                    ? prior.FirstSeenAtUtc
                    : candidate.FirstSeenAtUtc,
                Sources = MergeSources(prior, candidate)
            };
        }

        return unique
            .Where(rumour => (rumour.PublishedAtUtc ?? rumour.FirstSeenAtUtc) >= now.AddDays(-90))
            .OrderByDescending(rumour => rumour.PublishedAtUtc ?? rumour.FirstSeenAtUtc)
            .ToList();
    }

    public static string ClassifyType(string headline)
    {
        var text = headline.ToLowerInvariant();
        if (ContainsAny(text, "manager", "head coach", "assistant coach", "coach"))
        {
            return "managerCoach";
        }
        if (ContainsAny(text, "contract", "new deal", "extends deal", "extension"))
        {
            return "contract";
        }
        if (text.Contains("loan", StringComparison.Ordinal))
        {
            return ContainsAny(text, "leave", "joins", "join", "to ", "loaned out")
                && !ContainsAny(text, "loan to coventry", "loan move to coventry")
                ? "loanOut"
                : "loanIn";
        }
        if (ContainsAny(text, "departure", "leaves", "leaving", "exit", "depart", "sold", "sale"))
        {
            return "outgoing";
        }
        if (ContainsAny(text, "transfer", "signing", "signs", "linked", "target", "interested", "bid", "talks", "joins"))
        {
            return "incoming";
        }
        return "other";
    }

    public static bool IsRelevantHeadline(
        string headline,
        IReadOnlyCollection<string>? knownCoventryNames = null) =>
        (ContainsAny(headline, CoventryTerms)
            || knownCoventryNames?.Any(name => ContainsWholeTerm(headline, name)) == true)
        && IsTransferHeadline(headline);

    public static bool IsRelevantHeadline(
        FeedItem item,
        IReadOnlyCollection<string>? knownCoventryNames = null) =>
        IsRelevantHeadline(item.Headline, knownCoventryNames)
        || item.CoventryContextVerified && IsTransferHeadline(item.Headline)
        || item.SourceId == "reddit-ccfc" && IsTransferHeadline(item.Headline);

    public static bool MentionsCoventry(
        string headline,
        IReadOnlyCollection<string>? knownCoventryNames = null) =>
        ContainsAny(headline, CoventryTerms)
        || knownCoventryNames?.Any(name => ContainsWholeTerm(headline, name)) == true;

    public static bool IsTransferHeadline(string headline)
    {
        if (ContainsAny(headline, "subscription", "subscribe", "get even more", "winter sale", "for £1"))
        {
            return false;
        }

        if (ContainsWholeTerm(headline, "loan watch")
            && !ContainsAny(
                headline,
                "transfer", "linked", "target", "interested", "sign", "move", "bid",
                "offer", "talks", "deal", "swoop", "race", "battle", "approach",
                "enquiry", "inquiry", "loaned out", "joins"))
        {
            return false;
        }

        var hasIntentSignal = TransferTerms
            .Where(term => term != "transfer")
            .Any(term => ContainsWholeTerm(headline, term));
        var hasTransferCoveragePhrase = ContainsAny(
            headline,
            "transfer rumour", "transfer rumor", "transfer gossip", "transfer talk");

        return hasIntentSignal
            || hasTransferCoveragePhrase
            || ContainsAny(headline, "in the mix", "set for", "race to sign", "sources say", "understood");
    }

    public static string ClassifyCredibility(FeedItem item)
    {
        var headline = item.Headline.ToLowerInvariant();
        var domain = Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) ? uri.Host.ToLowerInvariant() : string.Empty;
        var officialSource = domain.EndsWith("coventrycity.com", StringComparison.Ordinal)
            || domain.EndsWith("ccfc.co.uk", StringComparison.Ordinal);
        if (officialSource && ContainsAny(headline, "confirmed", "announce", "signing", "signs", "has signed", "joins"))
        {
            return "confirmed";
        }
        if (ContainsAny(headline, "gossip", "wild rumour", "unfounded", "made-up"))
        {
            return "pureGossip";
        }
        if (ContainsAny(item.SourceName, "BBC", "Sky Sports", "The Athletic", "The Guardian", "CoventryLive", "Coventry Telegraph", "Reuters", "Associated Press"))
        {
            return "reputableReport";
        }
        if (ContainsAny(item.SourceName, "Football League World", "Football Insider", "Football365", "TEAMtalk", "talkSPORT", "90min"))
        {
            return "plausibleRumour";
        }
        return "weakRumour";
    }

    public static (int Score, string Explanation) ScoreOutrageousness(string headline, string type, string credibility)
    {
        if (credibility == "confirmed")
        {
            return (1, "Score 1/10: officially confirmed news is scored low; this is not an unverified rumour.");
        }

        var text = headline.ToLowerInvariant();
        var score = 3;
        var reasons = new List<string>();
        if (ContainsAny(text, "record", "world-class", "ballon d'or", "premier league star", "superstar",
            "shock", "sensational", "stunning", "wild", "surprise", "bizarre", "outlandish"))
        {
            score += 3;
            reasons.Add("headline uses sensational or blockbuster language");
        }
        if (ContainsAny(text, "free transfer", "swap deal", "£0", "no fee"))
        {
            score += 2;
            reasons.Add("headline suggests an unusually convenient deal");
        }
        if (FeePattern.IsMatch(headline))
        {
            score++;
            reasons.Add("headline names a specific transfer fee");
        }
        if (ContainsAny(text, "fight", "battle", "race", "swoop", "bid war"))
        {
            score++;
            reasons.Add("headline frames the move as a competitive race or swoop");
        }
        if (ContainsAny(text, "opinion", "must consider", "should eye"))
        {
            score++;
            reasons.Add("headline is explicitly speculative or opinion-led");
        }
        if (ContainsAny(text, "saudi", "la liga", "champions league", "premier league"))
        {
            score += 1;
            reasons.Add("headline links the move to a major league or destination");
        }
        if (type is "outgoing" or "loanOut")
        {
            score++;
            reasons.Add("headline suggests a departure");
        }

        score = Math.Clamp(score, 1, 10);
        var explanation = reasons.Count == 0
            ? $"Score {score}/10: a modest baseline because the headline contains no obvious sensational signals."
            : $"Score {score}/10: {string.Join("; ", reasons)}. This reflects headline language, not whether the report is true.";
        return (score, explanation);
    }

    public static string CanonicalUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return value.Trim();
        }

        var ignoredParameters = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "fbclid", "gclid", "mc_cid", "mc_eid"
        };
        var query = string.Join("&", uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => !ignoredParameters.Contains(Uri.UnescapeDataString(part.Split('=', 2)[0]))
                && !Uri.UnescapeDataString(part.Split('=', 2)[0]).StartsWith("utm_", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal));
        var builder = new UriBuilder(uri)
        {
            Host = uri.Host.ToLowerInvariant(),
            Fragment = string.Empty,
            Query = query
        };
        if (builder.Path.Length > 1)
        {
            builder.Path = builder.Path.TrimEnd('/');
        }
        return builder.Uri.ToString().TrimEnd('/');
    }

    public static bool HeadlinesAreSimilar(string first, string second)
    {
        var firstTokens = NormalizeTokens(first);
        var secondTokens = NormalizeTokens(second);
        if (firstTokens.Count == 0 || secondTokens.Count == 0)
        {
            return false;
        }

        var intersection = firstTokens.Intersect(secondTokens, StringComparer.Ordinal).Count();
        var union = firstTokens.Union(secondTokens, StringComparer.Ordinal).Count();
        return union > 0 && (double)intersection / union >= 0.78;
    }

    private static HashSet<string> NormalizeTokens(string value) =>
        TokenPattern.Matches(value.ToLowerInvariant())
            .Select(match => match.Value)
            .Where(token => token.Length > 2 && !StopWords.Contains(token))
            .ToHashSet(StringComparer.Ordinal);

    private static List<RumourSource> MergeSources(Rumour first, Rumour second)
    {
        var sources = GetSources(first)
            .Concat(GetSources(second))
            .GroupBy(source => CanonicalUrl(source.Url), StringComparer.Ordinal)
            .Select(group => group
                .OrderByDescending(source => source.PublishedAtUtc)
                .First())
            .OrderByDescending(source => source.PublishedAtUtc)
            .ToList();
        return sources;
    }

    private static IEnumerable<RumourSource> GetSources(Rumour rumour) =>
        rumour.Sources.Count > 0
            ? rumour.Sources
            : [
                new RumourSource(
                    rumour.SourceId,
                    rumour.SourceName,
                    rumour.Url,
                    rumour.PublishedAtUtc,
                    rumour.LegalRating,
                    rumour.SourceName)
            ];

    private static bool IsRelevantRumour(Rumour rumour) =>
        IsRelevantHeadline(rumour.Headline)
        || rumour.Tags.Contains("Coventry City", StringComparer.OrdinalIgnoreCase)
            && IsTransferHeadline(rumour.Headline);

    private static string CreateId(string url)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalUrl(url)));
        return Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }

    private static bool ContainsAny(string value, params string[] terms) =>
        terms.Any(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));

    private static bool ContainsWholeTerm(string value, string term) =>
        !string.IsNullOrWhiteSpace(term)
        && Regex.IsMatch(
            value,
            $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(term)}(?![\p{{L}}\p{{N}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
