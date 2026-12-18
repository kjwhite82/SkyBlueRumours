# Sky Blue Rumour Mill

A free, static website for Coventry City transfer links. It publishes only source metadata that has passed the configured legal-use checks, links readers to the publisher, and labels every link as an unverified rumour. It is an independent fan project and is not affiliated with Coventry City Football Club.

## What it does

- Shows a daily count, the day's most outrageous headline, and newest rumours first.
- Searches stories and filters by type, date, and confirmation status; stories can be sorted by date, credibility, or outrageousness.
- Attempts collection every 30 minutes using best-effort GitHub Actions scheduling and shows when saved data is stale.
- Keeps the last good rumours when a collection is empty; if there is no live data yet, it shows unmistakably fictional demo cards.
- Includes light/dark themes, responsive layouts, keyboard-friendly controls, and a small offline-capable PWA shell.
- Keeps the prior 90 days of first-seen stories. The sample stories are fictional and clearly marked.

## Architecture

- `src/SkyBlueRumourMill.Collector`: package-free .NET 8 console application. Reads enabled RSS/Atom feeds in `collector/sources.json`, parses headline/link/date metadata, filters Coventry transfer gossip, deduplicates and groups reports, applies attribution, and generates static JSON.
- `site`: plain HTML, CSS, JavaScript, sample data, and PWA assets. It has no runtime API or secret requirements.
- `tests/SkyBlueRumourMill.Tests`: package-free automated test harness for feed parsing, deduplication, classification, scoring, and JSON output.
- `.github/workflows/ci.yml`: builds and tests pushes and pull requests.
- `.github/workflows/daily-collection.yml`: runs every 30 minutes or on manual dispatch, collects, commits changed data/cache/diagnostics, and deploys the site in the same workflow run.
- `.github/workflows/source-discovery.yml`: runs daily at 07:00 UTC or on manual dispatch, validates reviewed RSS candidates and source health, logs decisions, and commits approved changes.

### Rumour sources

See [`docs/sources.md`](docs/sources.md) for the feed inventory, endpoint checks, RSS classification, terms/robots evidence, and discovery scores. [`collector/sources.json`](collector/sources.json) is the runtime registry. It now has **12 enabled RSS-CAUTION feeds**: The72, Sport Witness, CoventryLive, BBC Sport, The Guardian, TEAMtalk, Football365, talkSPORT, Google News, Bing News, and two Coventry fan YouTube Atom feeds. You confirmed written permission for automated collection and public-site metadata display from the publishers whose terms or robots rules otherwise restricted this use; those confirmations are user-provided and the documents are not stored in the repository. All sources are metadata-only: headline, source, date and prominent link. No article text, feed excerpts or images are used. Sky Blues Talk remains disabled because its public RSS endpoint returns HTTP 403.

The `rssClassification` field is the fetch policy: RSS-NO is never fetched, while RSS-OK and RSS-CAUTION may be enabled. `legalRating` is retained as audit information and does not exclude a source. Set `enabled: false` for an immediate per-source kill switch. Recheck the terms and robots evidence in [`docs/sources.md`](docs/sources.md) before adding or re-enabling a feed.

**Daily discovery limitation:** the workflow checks human-reviewed feed candidates in `collector/discovery-candidates.json` and source health from the collection diagnostics. No licensed general web-search API is configured; it does not crawl search pages or use Google/Bing News RSS as a web-wide discovery mechanism. The two configured aggregator feeds are individual, user-authorized collection sources. Add a newly researched candidate with its RSS URL and evidence to the candidate file; the daily validator will test it, reject duplicates/broken/stale/irrelevant feeds, and add eligible candidates (maximum three per run). CI uses fixtures and never contacts the network.

## Run locally on Windows

Install the .NET 8 SDK. From the repository root, preview the included sample stories:

```powershell
dotnet run --project src\SkyBlueRumourMill.Collector\SkyBlueRumourMill.Collector.csproj -- preview
```

Open **http://localhost:5088**. Press Ctrl+C in the terminal to stop the server. This is the exact local preview command; it serves the `site` folder without a separate web-server install.

Build and run the automated tests:

```powershell
dotnet build SkyBlueRumourMill.sln --configuration Release
dotnet run --project tests\SkyBlueRumourMill.Tests\SkyBlueRumourMill.Tests.csproj --configuration Release
```

Run the collector manually from the repository root:

```powershell
dotnet run --project src\SkyBlueRumourMill.Collector\SkyBlueRumourMill.Collector.csproj -- collect --sources collector\sources.json
```

It reads enabled sources from `collector\sources.json`, updates `site\data\rumours.json`, `site\data\feed-cache.json`, and `collector\source-diagnostics.json`. Empty runs preserve the last good data; with no saved live stories, it writes visibly fictional fallback examples. Each enabled feed is fetched at most once per 30-minute interval; HTTP 429 and `Retry-After` trigger cooldowns. Optional paths include `--sources`, `--output`, `--cache`, `--diagnostics`, and `--samples`.

Run daily candidate validation manually:

```powershell
dotnet run --project src\SkyBlueRumourMill.Collector\SkyBlueRumourMill.Collector.csproj -- discover-sources --sources collector\sources.json --candidates collector\discovery-candidates.json --diagnostics collector\source-discovery-report.json --docs docs\sources.md --cache site\data\feed-cache.json
```

This validates only reviewed candidates; it does not search the web automatically. It never follows blocked endpoints or tries alternate routes. To add a source, enter its exact feed URL, RSS classification, attribution, metadata-only fields and checked evidence in `collector/discovery-candidates.json`; do not add an endpoint that returned a block or requires bypassing access controls.

## Publish for free with GitHub Pages

GitHub Pages is the recommended host: it serves this static site free for public repositories and needs no card or hosting secret.

GitHub Pages project-site paths preserve the repository-name capitalization. This repository is served at `https://kjwhite82.github.io/SkyBlueRumours/` (the lowercase `/skybluerumours/` path returns 404). In general, a public project repository named `OWNER/REPOSITORY` is served at `https://OWNER.github.io/REPOSITORY/`. A user or organization site repository named `OWNER.github.io` is served at `https://OWNER.github.io/`.

After pushing the project to the repository's `main` branch:

1. Open **Settings → Pages**. Under **Build and deployment**, set **Source** to **GitHub Actions**.
2. Open **Settings → Actions → General → Workflow permissions**. Select **Read and write permissions** so the collection job can commit updated JSON. The workflow grants `contents: write` only to that job; it does not request permission to create pull requests.
3. Open **Actions**, enable workflows if prompted, select **Daily collection and GitHub Pages deployment**, and choose **Run workflow**. It collects, commits changed data/cache files, and deploys the `site` folder in that same run. Check both jobs and the URL under **Settings → Pages**.
4. Select **Daily source discovery and health check → Run workflow** to validate manually reviewed candidates. Approved configuration changes are committed; the next collection run checks out the updated `main` branch.
5. Collection is scheduled with `*/30 * * * *`; source review/health reporting runs daily at 07:00 UTC. GitHub scheduled workflows are best-effort: they can be delayed or occasionally dropped, so 30 minutes is not exact.

Each page load reads `data/rumours.json` relative to the project-site URL (`/SkyBlueRumours/`); CSS, JavaScript and data use the same subpath-safe relative base. The page has a `noindex` meta tag and the project contains a `robots.txt` disallow file. GitHub Pages project sites cannot control the host-root `/robots.txt`, so the meta tag is the effective crawler directive. Rumours are unverified entertainment, not confirmed news.

GitHub Pages hosting itself needs no Azure resource, API key, card, or paid service. A source may require an authorized API credential or paid access before it can be enabled. GitHub Pages availability and usage limits are governed by GitHub's current plan/terms.

## Add or disable a rumour source

1. Prefer a publisher's public RSS/Atom endpoint. Review its terms, `robots.txt`, attribution, update cadence and metadata fields; record the exact evidence and check date in `docs/sources.md`.
2. Set `rssClassification` to `rss-ok` or `rss-caution`. Caution feeds must use only headline, source, date and original link—no excerpt or image. Do not include RSS-NO feeds.
3. Keep `enabled: true` only while the endpoint remains accessible without bypassing a login, paywall, CAPTCHA or bot block. Set `enabled: false` to disable it immediately. `legalRating` is retained as information, not an eligibility gate.
4. Add saved feed fixtures and offline tests when changing parsing/filter behavior. CI must not make live network requests.
5. Label every item **unverified rumour** and link prominently to the original. Never copy article bodies or private-life gossip.

## Classification and scoring

- Rumour types are assigned from headline wording: incoming, outgoing, loan in/out, contract, manager/coach, confirmed signing/departure, or other. Missing player/club/fee details remain blank rather than being guessed.
- Only a Coventry City/CCFC official-domain feed with an announcement-style headline is marked confirmed. BBC, Sky Sports, The Athletic, CoventryLive, Reuters, and Associated Press labels are treated as reputable reports. Unrated publishers are weak rumours; explicit gossip-style headlines are pure gossip. These are heuristics, not independent fact checks.
- Outrageousness is a playful 1–10 estimate based on headline wording, deal language, destination/league references, and departure status. Confirmed items score 1. Every score includes an explanation and is not a credibility or truth rating.
- No article-body summaries are generated. Headlines, publisher labels, dates, and links are retained only when permitted by the source configuration.
- Duplicate URLs are canonicalized (tracking parameters removed); similar normalized headlines are grouped into one card while distinct publisher links are retained. First-seen dates are retained for duplicates, and entries older than 90 days are pruned unless source-specific retention is stricter.

## Known limitations

- All twelve enabled feeds are RSS-CAUTION and metadata-only. Several rely on user-confirmed written permission; disable them if that permission is withdrawn or their access conditions change. YouTube feeds may contain stale or non-transfer video titles and are filtered by the same relevance rules.
- Player names/current clubs/fees are not inferred from article text. They are populated only when dependable metadata is available; current version intentionally avoids reading full publisher articles.
- Credibility and rumour type use transparent keyword/source heuristics. A human should check the linked article, and official status should be independently verified.
- The outrageousness measure is subjective and intentionally for entertainment.
- GitHub Actions scheduled runs can be delayed by GitHub. A network error is logged and does not stop other sources; unapproved historical entries are removed rather than silently republished. Legal-term changes require human re-review before enabling a source.
