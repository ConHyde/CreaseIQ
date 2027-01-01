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
Console.WriteLine("All fixture checks passed.");
sealed class FakeClient(Scorecard card):IPlayCricketClient
{
    public string Version="initial";public int Fetches;
    public Task<IReadOnlyList<MatchSummary>> ResultsAsync(int site,int season,CancellationToken ct)=>Task.FromResult<IReadOnlyList<MatchSummary>>([new(101,Version,true)]);
    public Task<Scorecard> ScorecardAsync(long match,int site,IReadOnlySet<string> ids,CancellationToken ct){Fetches++;return Task.FromResult(card);}
}
sealed class FakeStore:IScorecardStore
{
    public Dictionary<long,CachedMatch> Rows=new();
    public Task<IReadOnlyList<CachedMatch>> ReadAsync(int site,int season,CancellationToken ct)=>Task.FromResult<IReadOnlyList<CachedMatch>>(Rows.Values.ToArray());
    public Task PutAsync(int site,int season,CachedMatch match,CancellationToken ct){Rows[match.Id]=match;return Task.CompletedTask;}
    public Task DeleteAsync(int site,int season,long match,CancellationToken ct){Rows.Remove(match);return Task.CompletedTask;}
}
