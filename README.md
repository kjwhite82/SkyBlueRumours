# Sky Blue Rumour Mill

A free, static website for Coventry City transfer links. It publishes only source metadata that has passed the configured legal-use checks, links readers to the publisher, and labels every link as an unverified rumour. It is an independent fan project and is not affiliated with Coventry City Football Club.

## What it does

- Shows a daily count, the day's most outrageous headline, and newest rumours first.
- Searches stories and filters by type, date, and confirmation status; stories can be sorted by date, credibility, or outrageousness.
- Shows a friendly warning when the daily collection is more than 30 hours old.
- Includes light/dark themes, responsive layouts, keyboard-friendly controls, and a small offline-capable PWA shell.
- Keeps the prior 90 days of first-seen stories. The sample stories are fictional and clearly marked.

## Architecture

- `src/SkyBlueRumourMill.Collector`: package-free .NET 8 console application. Reads `collector/sources.json`, skips disabled or uncleared sources, parses allowed metadata, deduplicates and groups matching headlines, applies source attribution, and generates static JSON. It never fetches RED sources.
- `site`: plain HTML, CSS, JavaScript, sample data, and PWA assets. It has no runtime API or secret requirements.
- `tests/SkyBlueRumourMill.Tests`: package-free automated test harness for feed parsing, deduplication, classification, scoring, and JSON output.
- `.github/workflows/ci.yml`: builds and tests pushes and pull requests.
- `.github/workflows/daily-collection.yml`: runs daily at 06:00 UTC, or on manual dispatch. It collects, commits changed JSON/cache files, and deploys the static site to GitHub Pages. A push made with `GITHUB_TOKEN` does not trigger another workflow run.

### Rumour sources

See [`docs/sources.md`](docs/sources.md) for checked feed/API endpoints, legal ratings, terms and robots evidence, and source scores. [`collector/sources.json`](collector/sources.json) is the runtime registry: `enabled: false` is the immediate kill switch, and both `automationAllowed` and `robotsAllowed` must be true before a source can be fetched.

**Current status:** no GREEN source was found. All four AMBER candidates are disabled: BBC Sport because selecting metadata from its feed was not cleared; Reddit until an authorized app, permitted use, and deletion safeguards are confirmed; Bluesky because the public search endpoint returned HTTP 403; and X because access requires a developer token and paid reads, and compliant display permission is unresolved. The collector no longer queries legacy Google News or other RED sources. No credentials or paid API calls are configured.

**Rejected RED sources:** Google News RSS is restricted to personal, non-commercial feed readers; Coventry Live, TEAMtalk, Football League World and Transfermarkt prohibit or do not authorize automated extraction/republication; Sky Blues Talk returned 403 and grants no downstream rights to user posts; and the All Things Sky Blue and Sky Blue Fans TV YouTube Atom feeds are disallowed by YouTube’s robots rules. The full evidence and additional AMBER/manual-only leads are in [`docs/sources.md`](docs/sources.md).

AMBER may be enabled only after a human rechecks the linked terms and resolves the registry's documented restrictions. Store credentials in GitHub Actions secrets (never in JSON); keep the AMBER source's metadata-only fields, attribution, rate limit, cache and retention rules. The collector fetches each enabled source at most once per run, respects its minimum interval, logs endpoint failures and continues with other sources. It does not automatically interpret legal terms; recheck them before enabling and update `lastChecked` and `automationAllowed` only after review. CI uses saved fixtures and makes no network requests.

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

It reads `collector\sources.json` and updates `site\data\rumours.json` and `site\data\feed-cache.json`. Optional paths can be supplied as `--sources path`, `--output path` and `--cache path`. With the current disabled registry, it makes no source requests and removes old data gathered through unapproved sources. An enabled source may require network access or an authorized secret as documented in its registry entry.

## Publish for free with GitHub Pages

GitHub Pages is the recommended host: it serves this static site free for public repositories and needs no card or hosting secret.

GitHub Pages project-site paths preserve the repository-name capitalization. This repository is served at `https://kjwhite82.github.io/SkyBlueRumours/` (the lowercase `/skybluerumours/` path returns 404). In general, a public project repository named `OWNER/REPOSITORY` is served at `https://OWNER.github.io/REPOSITORY/`. A user or organization site repository named `OWNER.github.io` is served at `https://OWNER.github.io/`.

After pushing the project to the repository's `main` branch:

1. Open **Settings → Pages**. Under **Build and deployment**, set **Source** to **GitHub Actions**.
2. Open **Settings → Actions → General → Workflow permissions**. Select **Read and write permissions** so the collection job can commit updated JSON. The workflow grants `contents: write` only to that job; it does not request permission to create pull requests.
3. Open **Actions**, enable workflows if prompted, select **Daily collection and GitHub Pages deployment**, and choose **Run workflow**. The workflow collects from eligible enabled sources, commits changed data/cache files, and deploys the `site` folder. Check the deployment URL under **Settings → Pages** or in the workflow run's `github-pages` environment.
4. The workflow also runs daily at 06:00 UTC. Its `GITHUB_TOKEN` data commit does not trigger another workflow run, preventing a push loop. CI runs separately for pushes to `main` and pull requests.

Each page load reads the latest published JSON but does not start a collector run. The current source registry has no cleared, enabled sources, so collection succeeds without outbound source-feed requests and publishes an empty live-rumour list until an eligible source is enabled.

GitHub Pages hosting itself needs no Azure resource, API key, card, or paid service. A source may require an authorized API credential or paid access before it can be enabled. GitHub Pages availability and usage limits are governed by GitHub's current plan/terms.

## Add or disable a rumour source

1. Review current terms, feed/API conditions, robots rules, attribution, rate limits, display/deletion obligations, and commercial-use limits. A public endpoint or permissive robots file is not a reuse licence. Record evidence and a check date in `docs/sources.md`.
2. Add the source to `collector/sources.json` with its exact endpoint, `legalRating`, `termsUrl`, `lastChecked`, `allowedFields`, restrictions, attribution, credential environment variable (if needed), cache and retention policy.
3. Keep `enabled: false` until use is cleared. For AMBER, document the resolved restrictions and set `automationAllowed: true` only after review; then `enabled: true` activates it. Setting `enabled: false` disables it immediately. RED sources are rejected by validation and must never be enabled.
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
