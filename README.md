# CreaseIQ

Mobile-first cricket development. This is the initial **single-club development foundation**, not a deployed commercial product.

## What's included

- **Domain:** cricket-specific season statistics, nullable incomplete scorecard metrics, deduplication, legal-ball arithmetic.
- **Application:** sequential season synchronisation, changed-scorecard detection and repository interfaces.
- **Infrastructure:** official Play-Cricket v2 results and match-detail client; PostgreSQL cache with a unique club/season/match key.
- **API:** ASP.NET Core / Hot Chocolate GraphQL, development-key protection, manual and optional once-per-24-hours synchronisation.
- **Mobile:** .NET MAUI Android/iOS native player-statistics page with the navy/blue design and GraphQL transport. The local development access key is stored using MAUI SecureStorage, not the Play-Cricket token.
- **web-preview:** original fully interactive simulated player, coach and club administrator experiences. It is **not** connected to this backend.
- **CI:** GitHub Actions builds backend and executes synthetic scorecard checks. Mobile build requires appropriate local workloads and iOS requires a Mac.

The initial API is deliberately disabled outside Development. It is not multi-tenant or production-authenticated. Coach/player account linking, role/relationship access controls, live coach reviews and subscriptions remain future work in the native application.

## Authorisation and privacy

The ECB provides club/league access for authorised exports; its startup guidance suggests letting individual clubs use their own tokens. Confirm your club's permission and permitted processing before enabling imports. Do not assume an authorisation to export is a commercial licence. Import only approved club players by their Play-Cricket ID. No scraping or anonymous endpoint is used. Standard six-ball overs are assumed; non-standard cricket formats are not supported. A single-club import only reflects matches visible to that club, not a complete career across other clubs.

**Never commit a token, development key, database password, scorecard export or personal data.** The API's outbound Play-Cricket credentials are read only from server configuration. HTTPS is enforced, redirects are blocked, HTTP client logging is disabled, and network failures are reported without URLs. Do not configure tracing or a proxy that records query strings. Do not expose the development backend or shared development key publicly.

Official references:
- https://play-cricket.ecb.co.uk/hc/en-us/articles/360000133525-Result-Summary-API
- https://play-cricket.ecb.co.uk/hc/en-us/articles/360000141669-Match-Detail-API
- https://play-cricket.ecb.co.uk/hc/en-us/articles/24640412683037-Play-Cricket-API-Access-for-commercial-non-profit-projects
- https://play-cricket.ecb.co.uk/hc/en-us/articles/115004270145-Do-You-Have-an-API-to-Access-Play-Cricket-Data

## Local setup (Windows PowerShell 7)

Install .NET 10 SDK, Git, and Docker Desktop. For the mobile project install the MAUI workload using Visual Studio or `dotnet workload install maui`. On macOS install Xcode compatible with your MAUI workload.

1. Copy `.env.example` to `.env`, edit it locally and set a random PostgreSQL password. Then run:

   ```powershell
   docker compose up -d
   dotnet restore CreaseIQ.Backend.slnx
   dotnet build CreaseIQ.Backend.slnx
   dotnet run --project tests/CreaseIQ.Tests
   ```

2. Configure the API using user secrets. The script below reads the token and database password without putting them in your command history. **Enter only your authorised token, site ID and IDs of authorised players.** Run from repository root (use PowerShell 7; `Read-Host -MaskInput` is not supported by Windows PowerShell 5).

   ```powershell
   $project = "src/CreaseIQ.Api"
   $token = Read-Host "Authorised Play-Cricket API token" -MaskInput
   $dbPassword = Read-Host "Postgres password from your .env (simple random alphanumeric)" -MaskInput
   $site = [int](Read-Host "Play-Cricket club site ID")
   $season = [int](Read-Host "Season (e.g. 2026)")
   $player = Read-Host "Authorised Play-Cricket player ID"
   $apiKey = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
   @{
     PlayCricket = @{
       ApiToken = $token
       SiteId = $site
       Season = $season
       PlayerIds = @($player)
       EnableNightlySync = $false
     }
     Api = @{ AccessKey = $apiKey }
     ConnectionStrings = @{ Cricket = "Host=localhost;Port=5432;Database=creaseiq;Username=creaseiq;Password=$dbPassword" }
   } | ConvertTo-Json -Depth 5 -Compress | dotnet user-secrets set --project $project
   Remove-Variable token,dbPassword
   ```

   The generated `$apiKey` is the **CreaseIQ development key**, not the Play-Cricket token. Use the same PowerShell session for the import and query below. Keep the key private; regenerate it if disclosed. To add authorised players, update the secret entries `PlayCricket:PlayerIds:1` etc.; prefer re-running the configuration for a complete current list. For removal, also purge old imported cached data according to your retention policy; removed IDs cannot be queried through the API, but may still be in old database rows until properly purged.

3. Start the development API in a second terminal:

   ```powershell
   dotnet dev-certs https --trust
   $env:ASPNETCORE_ENVIRONMENT = "Development"
   dotnet run --project src/CreaseIQ.Api --urls "https://localhost:7241"
   ```

   The development startup uses EF Core EnsureCreated; for production introduce versioned migrations, host authentication and encrypted per-club credential storage.

4. Import the selected season from the first PowerShell session.

   ```powershell
   $headers = @{ "X-CreaseIQ-Key" = $apiKey }
   Invoke-RestMethod -Uri "https://localhost:7241/sync" -Method Post -Headers $headers
   ```

   This fetches the authorised club's season result summaries, then obtains published match detail scorecards as needed. Imports are sequential. A subsequent sync with the same last_updated and same player selection will skip cached detail.

   **Daily refresh limit:** A successful import records a UTC timestamp for every covered authorised player in PostgreSQL. For 24 hours after that timestamp, player and club sync requests use the local cache without contacting Play-Cricket. An unsuccessful or cancelled import does not advance the checkpoint; retrying is permitted. The same coordinator handles nightly, manual, and player-triggered imports and coalesces concurrent requests within the single development API instance. Changing the configured season does not reset a player's cooldown. A newly authorised player without a checkpoint can trigger a club import, which also covers the other configured players. Missing match statistics are not a failure if the source successfully returns an empty result. Cached queries remain available without triggering a sync. This is one logical import, not one HTTP call: a successful import may require results summary plus scorecard detail requests.

   Player-specific endpoint (development only):

   ```powershell
   Invoke-RestMethod -Uri "https://localhost:7241/players/$player/sync" -Method Post -Headers $headers
   ```

   Successful and cached responses both include `refreshed`, `lastSuccessfulRefreshUtc`, `nextRefreshUtc` and an `import` summary (null when cached). Unauthorised player IDs return 404. Failed requests return 502 and do not consume the allowance. The mobile statistics page has separate cached-read and refresh buttons. The checkpoint table is created non-destructively at development startup; production will require a migration, authenticated account/player linking, and a distributed lock before scaling to multiple API instances. SDK/server failures may leave a partial import; rerun to complete it. To force-refresh all scorecards after a same-date correction, clear the development cache for the selected site/season in PostgreSQL after backing up any data you need; future releases should provide an explicit refresh flag and robust reconciliations for upstream removals. This version handles explicit deleted/unpublished statuses returned by the source; it does not infer deletion from absent result records.

5. Query one authorised player.

   ```powershell
   $body = @{
     query = 'query ($id: String!) { playerStats(playerId: $id) { name matches runs wickets battingAverage battingStrikeRate overs economy bowlingAverage bestBowling recentMatches { date opponent runs wickets } } }'
     variables = @{id = $player}
   } | ConvertTo-Json -Depth 5
   Invoke-RestMethod -Uri "https://localhost:7241/graphql" -Method Post -Headers $headers -ContentType "application/json" -Body $body
   ```

   Null metrics indicate undefined or missing source data, not zero. A player not in the approved list cannot be queried. The shared development key is for local development only, not per-player authorisation.

## Native mobile

Open `CreaseIQ.slnx` in Visual Studio with the MAUI workload installed (or build the Android project directly: `dotnet build src/CreaseIQ.Mobile -f net10.0-android`). The native screen accepts the development API's reachable **HTTPS** base URL, authorised player ID, and separate CreaseIQ development key. An Android/iOS simulator cannot ordinarily reach the host's localhost directly. Use a trusted development HTTPS endpoint reachable from the device on a private network, with a certificate trusted by the device. Do not disable certificate validation. The app never receives the Play-Cricket API token. The iOS project is only built on macOS in this scaffold.

Open `web-preview/index.html` for the original simulated interface; use a local static server to exercise its iframe preview and local browser persistence. It remains a separate prototype, not production MAUI UI.

## Validation status

Synthetic checks are provided and CI will execute them on first push. The development environment used to create this scaffold did not have the .NET SDK, NuGet restore, PostgreSQL runtime, mobile workloads or authorised live data, so compilation, simulator builds, database migration behavior and live API responses are **not yet verified**. Test with the authorised token locally and fix any schema variances before releasing. The initial source is not production-ready; fielding statistics, multi-tenant identity and safeguarding, staff permissions, live coaching features, payments and full MAUI parity are still needed.

## GitHub workflow

Clone the repository and work on a feature branch:

```powershell
git clone https://github.com/ConHyde/CreaseIQ.git
cd CreaseIQ
git switch -c feature/player-statistics
```

Inspect `git status` and `git diff --cached` before committing to ensure no personal data or credentials are included. Backend CI runs on pushes and pull requests.
