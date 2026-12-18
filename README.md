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

- `src/SkyBlueRumourMill.Collector`: package-free .NET 8 console application. Reads `collector/sources.json`, skips disabled or uncleared sources, parses allowed metadata, deduplicates and groups matching headlines, applies source attribution, and generates static JSON. It never fetches RED sources.
- `site`: plain HTML, CSS, JavaScript, sample data, and PWA assets. It has no runtime API or secret requirements.
- `tests/SkyBlueRumourMill.Tests`: package-free automated test harness for feed parsing, deduplication, classification, scoring, and JSON output.
- `.github/workflows/ci.yml`: builds and tests pushes and pull requests.
- `.github/workflows/daily-collection.yml`: runs every 30 minutes or on manual dispatch, collects, commits changed data/cache/diagnostics, and deploys the site in the same workflow run.
- `.github/workflows/source-discovery.yml`: runs daily at 07:00 UTC or on manual dispatch, validates manually reviewed source candidates, logs decisions, and commits approved changes.

### Rumour sources

See [`docs/sources.md`](docs/sources.md) for checked feed/API endpoints, legal ratings, terms and robots evidence, and source scores. [`collector/sources.json`](collector/sources.json) is the runtime registry: `enabled: false` is the immediate kill switch, and both `automationAllowed` and `robotsAllowed` must be true before a source can be fetched.

**Current status:** no source is cleared for automated public display, so there are **0 enabled sources and 0 real live rumours**. All four registered AMBER candidates remain disabled: BBC Sport because selecting metadata from its feed was not cleared; Reddit until an authorized app, permitted use, and deletion safeguards are confirmed; Bluesky because the public search endpoint returned HTTP 403; and X because access requires a developer token and paid reads, and compliant display permission is unresolved. RED sources are not enabled or fetched. The legal rating is retained as audit information; activation additionally requires explicit metadata-use approval, robots/access clearance, and the per-source `enabled` switch.

**Rejected RED sources:** Google News RSS is restricted to personal, non-commercial feed readers; Coventry Live, TEAMtalk, Football League World, Transfermarkt, and DragonFootball prohibit or do not authorize automated extraction/republication; Sky Blues Talk returned 403 and grants no downstream rights to user posts; and the All Things Sky Blue and Sky Blue Fans TV YouTube Atom feeds are disallowed by YouTube’s robots rules. The full evidence and additional AMBER/manual-only leads are in [`docs/sources.md`](docs/sources.md).

The source-discovery workflow is configured for **manual candidate review** (no search API/key was selected). It validates candidates entered in `collector/discovery-candidates.json`; it does not crawl search-engine pages or guess legal permission. Use the search phrases in that file when researching a candidate, record checked terms/evidence, and add only machine-readable endpoints with explicit public metadata permission. The daily job caps additions at three and requires RSS/Atom data, recent relevant items, unique IDs/endpoints, and explicit access/use clearance. It records checks from the 30-minute collector and disables a source only after repeated failures or prolonged irrelevant results. CI uses saved fixtures and makes no network requests.

Store credentials in GitHub Actions secrets (never in JSON); retain each source's attribution, metadata, rate-limit, cache and retention rules. A RED source with explicit restrictions must remain disabled; a rating alone does not grant permission.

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

It reads `collector\sources.json`, updates `site\data\rumours.json`, `site\data\feed-cache.json`, and `collector\source-diagnostics.json`. Empty runs preserve the last good data; with no saved live stories, it writes visibly fictional fallback examples. The current registry makes no source requests. Optional paths include `--sources`, `--output`, `--cache`, `--diagnostics`, and `--samples`.

Run daily candidate validation manually:

```powershell
dotnet run --project src\SkyBlueRumourMill.Collector\SkyBlueRumourMill.Collector.csproj -- discover-sources --sources collector\sources.json --candidates collector\discovery-candidates.json --diagnostics collector\source-discovery-report.json --docs docs\sources.md --cache site\data\feed-cache.json
```

In the current manual mode this checks only reviewed candidate entries; it does not search the web automatically. It never follows blocked endpoints or tries alternate routes.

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

1. Review current terms, feed/API conditions, robots rules, attribution, rate limits, display/deletion obligations, and commercial-use limits. A public endpoint or permissive robots file is not a reuse licence. Record evidence and a check date in `docs/sources.md`.
2. Add the source to `collector/sources.json` with its exact endpoint, `legalRating`, `termsUrl`, `lastChecked`, `allowedFields`, restrictions, attribution, credential environment variable (if needed), cache and retention policy.
3. Keep `enabled: false` until public metadata use, automation, and robots/access are cleared. `legalRating` is recorded but does not substitute for those explicit gates. Setting `enabled: false` disables fetching immediately. Sources with prohibitive RED terms must not be enabled.
4. Add saved-feed/API fixtures and offline tests before enabling a new parser. Do not put live network tests in CI. Keep API credentials in environment variables or repository secrets, not in source files.
5. Publish only permitted headline/title, source, date and canonical link; no article bodies or unapproved descriptions. Label every item **unverified rumour** and link prominently to the original.

## Classification and scoring

- Rumour types are assigned from headline wording: incoming, outgoing, loan in/out, contract, manager/coach, confirmed signing/departure, or other. Missing player/club/fee details remain blank rather than being guessed.
- Only a Coventry City/CCFC official-domain feed with an announcement-style headline is marked confirmed. BBC, Sky Sports, The Athletic, CoventryLive, Reuters, and Associated Press labels are treated as reputable reports. Unrated publishers are weak rumours; explicit gossip-style headlines are pure gossip. These are heuristics, not independent fact checks.
- Outrageousness is a playful 1–10 estimate based on headline wording, deal language, destination/league references, and departure status. Confirmed items score 1. Every score includes an explanation and is not a credibility or truth rating.
- No article-body summaries are generated. Headlines, publisher labels, dates, and links are retained only when permitted by the source configuration.
- Duplicate URLs are canonicalized (tracking parameters removed); similar normalized headlines are grouped into one card while distinct publisher links are retained. First-seen dates are retained for duplicates, and entries older than 90 days are pruned unless source-specific retention is stricter.

## Known limitations

- No sources are currently enabled because no candidate passed the legal and access gates; the generated public dataset will therefore contain no live rumours until permission or authorized access is established.
- Player names/current clubs/fees are not inferred from article text. They are populated only when dependable metadata is available; current version intentionally avoids reading full publisher articles.
- Credibility and rumour type use transparent keyword/source heuristics. A human should check the linked article, and official status should be independently verified.
- The outrageousness measure is subjective and intentionally for entertainment.
- GitHub Actions scheduled runs can be delayed by GitHub. A network error is logged and does not stop other sources; unapproved historical entries are removed rather than silently republished. Legal-term changes require human re-review before enabling a source.
