using System.Globalization;
using System.Text.Json;
using CreaseIQ.Application;
using CreaseIQ.Domain;

namespace CreaseIQ.Infrastructure;

public sealed class PlayCricketOptions
{
    public string ApiToken { get; set; } = "";
    public int SiteId { get; set; }
    public int Season { get; set; } = DateTime.UtcNow.Year;
    public string[] PlayerIds { get; set; } = [];
    public bool EnableNightlySync { get; set; }
}

// Never log the request URI; ECB authenticates with a query-string token.
public sealed class PlayCricketClient(HttpClient http, PlayCricketOptions options) : IPlayCricketClient
{
    private async Task<JsonDocument> FetchAsync(string path, string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.ApiToken)) throw new InvalidOperationException("Play-Cricket token is not configured.");
        if (path is not ("result_summary.json" or "match_detail.json")) throw new ArgumentException("Unsupported endpoint.");
        try
        {
            var url = $"https://www.play-cricket.com/api/v2/{path}?{query}&api_token={Uri.EscapeDataString(options.ApiToken)}";
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Play-Cricket returned HTTP {(int)response.StatusCode}.");
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            return await JsonDocument.ParseAsync(body, cancellationToken: ct);
        }
        catch (HttpRequestException) { throw new InvalidOperationException("Play-Cricket network request failed."); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new InvalidOperationException("Play-Cricket request timed out."); }
        catch (JsonException) { throw new InvalidOperationException("Play-Cricket returned invalid JSON."); }
    }
    public async Task<IReadOnlyList<MatchSummary>> ResultsAsync(int siteId, int season, CancellationToken ct)
    {
        using var j = await FetchAsync("result_summary.json", $"site_id={siteId}&season={season}", ct);
        return PlayCricketParser.Results(j.RootElement);
    }
    public async Task<Scorecard> ScorecardAsync(long matchId, int siteId, IReadOnlySet<string> allowedPlayers, CancellationToken ct)
    {
        // Sequential throttling; not intended for live scoring.
        await Task.Delay(TimeSpan.FromMilliseconds(750), ct);
        using var j = await FetchAsync("match_detail.json", $"match_id={matchId}", ct);
        return PlayCricketParser.Scorecard(j.RootElement, matchId, siteId, allowedPlayers);
    }
}
public static class PlayCricketParser
{
    private static string Text(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var p)) return "";
        return p.ValueKind switch { JsonValueKind.String => p.GetString() ?? "", JsonValueKind.Number => p.GetRawText(), JsonValueKind.True => "true", JsonValueKind.False => "false", _ => "" };
    }
    private static JsonElement[] Array(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Array ? p.EnumerateArray().ToArray() : [];
    private static JsonElement[] RequiredArray(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Array ? p.EnumerateArray().ToArray()
            : throw new InvalidOperationException($"Missing expected {name} array.");
    private static int? Number(JsonElement e, string name) => int.TryParse(Text(e, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0 ? n : null;
    private static long Id(JsonElement e) => long.TryParse(Text(e, "id"), out var id) && id > 0 ? id : throw new InvalidOperationException("Missing match ID.");
    private static bool Eq(string a,string b) => a.Equals(b,StringComparison.OrdinalIgnoreCase);
    public static IReadOnlyList<MatchSummary> Results(JsonElement root) => RequiredArray(root, "result_summary")
        .Select(e => new MatchSummary(Id(e), Text(e,"last_updated"),
            !Eq(Text(e,"status"),"Deleted") && Eq(Text(e,"published"),"Yes") &&
            Text(e,"result").Length > 0 && !Text(e,"result_description").Contains("in progress", StringComparison.OrdinalIgnoreCase)
            && !Eq(Text(e,"result"),"14") && !Text(e,"result_description").Contains("cancelled", StringComparison.OrdinalIgnoreCase))).ToArray();
    private static bool? Dismissed(string how)
    {
        var code=how.Trim().ToLowerInvariant();
        if (code is "no" or "not out" or "retired hurt" or "rh" or "retired not out") return false;
        // Unknown dismissal codes are deliberately not guessed.
        if (code is "b" or "ct" or "c" or "lbw" or "ro" or "st" or "hw" or "hit wicket" or "run out" or "retired out" or "to" or "ob" or "caught" or "bowled" or "c&b" or "ct&b") return true;
        return null;
    }
    public static Scorecard Scorecard(JsonElement root, long expectedId, int siteId, IReadOnlySet<string> allowed)
    {
        var e=RequiredArray(root,"match_details").Single();
        if (Id(e)!=expectedId) throw new InvalidOperationException("Scorecard match ID did not match request.");
        string club=siteId.ToString(CultureInfo.InvariantCulture);
        bool home=Text(e,"home_club_id")==club, away=Text(e,"away_club_id")==club;
        if (!home&&!away) throw new InvalidOperationException("Scorecard is not for configured club.");
        if (!DateOnly.TryParseExact(Text(e,"match_date"), "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new InvalidOperationException("Invalid match date.");
        if (Eq(Text(e,"status"),"Deleted") || !Eq(Text(e,"published"),"Yes")) throw new InvalidOperationException("Scorecard no longer published.");
        string homeTeam = Text(e,"home_team_id"), awayTeam = Text(e,"away_team_id");
        var teams=new HashSet<string>(); if(home) teams.Add(homeTeam); if(away) teams.Add(awayTeam);
        var players=new Dictionary<string, (string Name,List<Batting> Bat,List<Bowling> Bowl)>();
        void Add(string id,string name) { if (allowed.Contains(id) && !players.ContainsKey(id)) players[id]=(name,[],[]); }
        foreach(var team in Array(e,"players"))
        {
            if(home) foreach(var p in Array(team,"home_team")) Add(Text(p,"player_id"),Text(p,"player_name"));
            if(away) foreach(var p in Array(team,"away_team")) Add(Text(p,"player_id"),Text(p,"player_name"));
        }
        foreach(var innings in Array(e,"innings"))
        {
            var battingTeam = Text(innings,"team_batting_id");
            if (teams.Contains(battingTeam))
                foreach(var b in Array(innings,"bat"))
                {
                    var id=Text(b,"batsman_id");
                    if(!allowed.Contains(id))continue;
                    Add(id,Text(b,"batsman_name"));
                    var how=Text(b,"how_out").Trim();
                    if (Eq(how,"dnb")||Eq(how,"did not bat")||Eq(how,"absent")||Eq(how,"absent hurt")) continue;
                    if(Number(b,"runs") is int runs) players[id].Bat.Add(new(runs,Number(b,"balls"),Number(b,"fours"),Number(b,"sixes"),Dismissed(how)));
                }
            if ((home && battingTeam == awayTeam) || (away && battingTeam == homeTeam))
                foreach(var b in Array(innings,"bowl"))
                {
                    var id=Text(b,"bowler_id");
                    if(!allowed.Contains(id))continue;
                    Add(id,Text(b,"bowler_name"));
                    if(Number(b,"runs") is int runs && Number(b,"wickets") is int wickets)
                        players[id].Bowl.Add(new(CricketMath.ParseOvers(Text(b,"overs")),Number(b,"maidens"),runs,wickets,Number(b,"wides"),Number(b,"no_balls")));
                }
        }
        return new Scorecard(expectedId,date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
            Text(e,home?"away_club_name":"home_club_name"),players.Select(x=>new PlayerMatch(x.Key,x.Value.Name,x.Value.Bat.ToArray(),x.Value.Bowl.ToArray())).ToArray());
    }
}
