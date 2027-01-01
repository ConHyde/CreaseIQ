using CreaseIQ.Domain;
using CreaseIQ.Infrastructure;
using CreaseIQ.Application;
using System.Text.Json;

void Check(bool test,string desc){if(!test)throw new Exception("FAIL: "+desc);Console.WriteLine("PASS: "+desc);}
Check(CricketMath.ParseOvers("8.4")==52,"8.4 overs = 52 balls");
Check(CricketMath.ParseOvers("8.6")==null,"Reject invalid balls");
Check(CricketMath.ParseOvers("")==null,"Missing balls not zero");
const string data="""
{"match_details":[{"id":101,"status":"New","published":"Yes","match_date":"28/06/2025","home_club_id":"42","away_club_id":"99","home_team_id":"8","away_team_id":"9","away_club_name":"Example CC","players":[{"home_team":[{"player_name":"Sample Player","player_id":123}]},{"away_team":[{"player_name":"Another Player","player_id":456}]}],"innings":[{"team_batting_id":"8","bat":[{"batsman_id":"123","runs":"50","balls":"40","fours":"4","sixes":"1","how_out":"no"},{"batsman_id":"456","runs":"22","how_out":"b"}],"bowl":[]},{"team_batting_id":"9","bowl":[{"bowler_id":"123","overs":"8.4","runs":"26","wickets":"3","maidens":"1","wides":"2","no_balls":"0"}]}]}]}
""";
using var doc=JsonDocument.Parse(data);
var allowed=new HashSet<string>{"123"};
var card=PlayCricketParser.Scorecard(doc.RootElement,101,42,allowed);
Check(card.Players.Length==1,"Only authorised club player retained");
var stats=CricketMath.Calculate("123",[card,card])!;
Check(stats.Matches==1&&stats.Runs==50,"Duplicate match ID excluded");
Check(stats.NotOuts==1&&stats.BattingAverage==null,"Not-out innings with no dismissals gives undefined average");
Check(stats.BattingStrikeRate==125&&stats.Overs=="8.4"&&stats.Economy==3m,"Cricket-specific calculations");
Check(stats.BowlingAverage==8.67m&&stats.BestBowling=="3/26","Bowling average & best figures");
var missing=card with { MatchId=102,Players=[new("123","Sample Player",[new(10,null,null,null,true)],[])] };
var combined=CricketMath.Calculate("123",[card,missing])!;
Check(combined.BattingAverage==60&&combined.BattingStrikeRate==null,"Missing balls invalidate season strike rate");
var fake=new FakeClient(card);var store=new FakeStore();var sync=new SyncService(fake,store);
var result=await sync.SyncAsync(42,2025,allowed,default);
Check(result.Imported==1,"Initial import");
result=await sync.SyncAsync(42,2025,allowed,default);
Check(result.Skipped==1&&fake.Fetches==1,"Unchanged scorecard not re-fetched");
fake.Version="updated";
result=await sync.SyncAsync(42,2025,allowed,default);
Check(result.Imported==1&&store.Rows.Count==1,"Changed scorecard replaced");
result=await sync.SyncAsync(42,2025,new HashSet<string>{"123","789"},default);
Check(result.Imported==1,"Authorised player set change triggers reimport");
// Exercise the public daily coordinator separately from the raw importer.
var dayClock = new TestClock(new DateTimeOffset(2027, 1, 1, 9, 0, 0, TimeSpan.Zero));
var dailyClient = new FakeClient(card);
var dailyScorecards = new FakeStore();
var checkpointStore = new FakeRefreshStore();
var daily = new DailyRefreshService(new SyncService(dailyClient, dailyScorecards), checkpointStore, dayClock);
var clubPlayers = new HashSet<string> { "123", "789" };
var first = await daily.RefreshAsync(42, 2025, clubPlayers, "123", default);
Check(first.Refreshed && dailyClient.ResultCalls == 1, "First successful player refresh calls Play-Cricket");
Check(first.NextRefreshUtc == dayClock.GetUtcNow().AddHours(24), "Cooldown begins at completion");
var cached = await daily.RefreshAsync(42, 2025, clubPlayers, "123", default);
Check(!cached.Refreshed && cached.Import is null && dailyClient.ResultCalls == 1, "Repeated player refresh uses cache");
Check(!(await daily.RefreshAsync(42, 2025, clubPlayers, "789", default)).Refreshed &&
    dailyClient.ResultCalls == 1, "Other authorised player uses same successful club import");
Check(!(await daily.RefreshAsync(42, 2025, clubPlayers, null, default)).Refreshed &&
    dailyClient.ResultCalls == 1, "Manual and nightly club refresh share player checkpoints");
var restarted = new DailyRefreshService(new SyncService(dailyClient, dailyScorecards), checkpointStore, dayClock);
Check(!(await restarted.RefreshAsync(42, 2025, clubPlayers, "123", default)).Refreshed &&
    dailyClient.ResultCalls == 1, "New coordinator instance observes persisted checkpoint");
dayClock.Advance(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(59));
Check(!(await daily.RefreshAsync(42, 2025, clubPlayers, "123", default)).Refreshed, "Still cached just before expiry");
dayClock.Advance(TimeSpan.FromMinutes(1));
dailyClient.FailNextDetail = true;
dailyClient.Version = "changed";
try { await daily.RefreshAsync(42, 2025, clubPlayers, "123", default); throw new Exception("Expected failure"); }
catch (InvalidOperationException) { }
Check((await checkpointStore.ReadAsync(42, default)).All(p => p.LastSuccessfulRefreshUtc == first.LastSuccessfulRefreshUtc), "Failed detail import does not consume daily allowance");
var retry = await daily.RefreshAsync(42, 2025, clubPlayers, "123", default);
Check(retry.Refreshed && dailyClient.ResultCalls == 3, "Failed refresh is immediately retryable");
dayClock.Advance(TimeSpan.FromHours(24));
dailyClient.Delay = true;
var concurrent = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => daily.RefreshAsync(42, 2025, clubPlayers, "123", default)));
Check(concurrent.Count(r => r.Refreshed) == 1 && dailyClient.ResultCalls == 4, "Concurrent requests coalesce to one upstream refresh");
try { await daily.RefreshAsync(42, 2025, clubPlayers, "unauthorised", default); throw new Exception("Expected authorisation failure"); }
catch (ArgumentException) { }
Check(dailyClient.ResultCalls == 4, "Unauthorised player cannot trigger refresh");
dayClock.Advance(TimeSpan.FromHours(24));
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    try { await daily.RefreshAsync(42, 2025, clubPlayers, "123", cancelled.Token); throw new Exception("Expected cancellation"); }
    catch (OperationCanceledException) { }
}
Check(dailyClient.ResultCalls == 4 && (await checkpointStore.ReadAsync(42, default)).All(p => p.LastSuccessfulRefreshUtc == concurrent.Single(r => r.Refreshed).LastSuccessfulRefreshUtc), "Cancelled operation does not advance checkpoint");
Check((await daily.RefreshAsync(42, 2025, clubPlayers, "123", default)).Refreshed, "Refresh allowed after another 24 hours");
Console.WriteLine("All fixture checks passed.");
sealed class FakeClient(Scorecard card):IPlayCricketClient
{
    public string Version="initial";public int Fetches;public int ResultCalls;public bool FailNextDetail;public bool Delay;
    public async Task<IReadOnlyList<MatchSummary>> ResultsAsync(int site,int season,CancellationToken ct)
    {
        ResultCalls++;
        if (Delay) await Task.Delay(25, ct);
        return [new(101,Version,true)];
    }
    public Task<Scorecard> ScorecardAsync(long match,int site,IReadOnlySet<string> ids,CancellationToken ct){Fetches++;if(FailNextDetail){FailNextDetail=false;throw new InvalidOperationException("Simulated upstream error");}return Task.FromResult(card);}
}
sealed class FakeStore:IScorecardStore
{
    public Dictionary<long,CachedMatch> Rows=new();
    public Task<IReadOnlyList<CachedMatch>> ReadAsync(int site,int season,CancellationToken ct)=>Task.FromResult<IReadOnlyList<CachedMatch>>(Rows.Values.ToArray());
    public Task PutAsync(int site,int season,CachedMatch match,CancellationToken ct){Rows[match.Id]=match;return Task.CompletedTask;}
    public Task DeleteAsync(int site,int season,long match,CancellationToken ct){Rows.Remove(match);return Task.CompletedTask;}
}


sealed class TestClock(DateTimeOffset initial) : TimeProvider
{
    private DateTimeOffset now = initial;
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance(TimeSpan amount) => now += amount;
}
sealed class FakeRefreshStore : IPlayerRefreshStore
{
    private readonly Dictionary<(int Site, string Player),DateTimeOffset> stamps = new();
    public Task<IReadOnlyList<PlayerRefreshCheckpoint>> ReadAsync(int siteId,CancellationToken ct)
        => Task.FromResult<IReadOnlyList<PlayerRefreshCheckpoint>>(stamps.Where(x => x.Key.Site == siteId)
            .Select(x => new PlayerRefreshCheckpoint(x.Key.Player, x.Value)).ToArray());
    public Task MarkSucceededAsync(int siteId,IReadOnlySet<string> playerIds,DateTimeOffset completed,CancellationToken ct)
    {
        foreach(var id in playerIds) stamps[(siteId,id)] = completed;
        return Task.CompletedTask;
    }
}
