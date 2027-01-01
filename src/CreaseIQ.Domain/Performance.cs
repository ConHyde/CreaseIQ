namespace CreaseIQ.Domain;

public record Batting(int Runs, int? Balls, int? Fours, int? Sixes, bool? Dismissed);
public record Bowling(int? LegalBalls, int? Maidens, int Runs, int Wickets, int? Wides, int? NoBalls);
public record PlayerMatch(string PlayerId, string Name, Batting[] Batting, Bowling[] Bowling);
public record Scorecard(long MatchId, string Date, string Opponent, PlayerMatch[] Players);
public record MatchPerformance(long MatchId, string Date, string Opponent, int Runs, int Wickets,
    int RunsConceded, int? LegalBalls);
public record PlayerStats(string PlayerId, string Name, int Matches, int Innings, int Runs, int? NotOuts,
    decimal? BattingAverage, decimal? BattingStrikeRate, int? Fours, int? Sixes, int? HighestScore,
    int Fifties, int Hundreds, int BowlingInnings, int Wickets, int RunsConceded, int? LegalBalls,
    string? Overs, decimal? BowlingAverage, decimal? Economy, decimal? BowlingStrikeRate,
    int? Maidens, int? Wides, int? NoBalls, string? BestBowling, int FiveWicketHauls,
    MatchPerformance[] RecentMatches);

public static class CricketMath
{
    // "8.4" is eight overs and four legal balls, not 8.4 decimal overs.
    public static int? ParseOvers(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var pieces = value.Trim().Split('.');
        if (pieces.Length > 2 || !int.TryParse(pieces[0], out int overs) || overs < 0) return null;
        int balls = 0;
        if (pieces.Length == 2 && (pieces[1].Length != 1 || !int.TryParse(pieces[1], out balls) || balls is < 0 or > 5)) return null;
        return checked(overs * 6 + balls);
    }
    public static string FormatOvers(int balls) => $"{balls / 6}.{balls % 6}";
    private static int? Total(IEnumerable<int?> values)
    {
        var a = values.ToArray();
        return a.Any(x => x is null) ? null : a.Sum(x => x.GetValueOrDefault());
    }
    private static decimal? Ratio(decimal numerator, int? denominator, int multiplier = 1) =>
        denominator is > 0 ? Math.Round(numerator * multiplier / denominator.Value, 2) : null;

    public static PlayerStats? Calculate(string playerId, IEnumerable<Scorecard> cards)
    {
        var matches = cards.GroupBy(c => c.MatchId).Select(g => g.Last())
            .Select(c => (Card: c, Player: c.Players.SingleOrDefault(p => p.PlayerId == playerId)))
            .Where(x => x.Player is not null).ToArray();
        if (matches.Length == 0) return null;
        var batting = matches.SelectMany(x => x.Player!.Batting).ToArray();
        var bowling = matches.SelectMany(x => x.Player!.Bowling).ToArray();
        int runs = batting.Sum(x => x.Runs), wickets = bowling.Sum(x => x.Wickets), conceded = bowling.Sum(x => x.Runs);
        int? dismissals = batting.Any(x => x.Dismissed is null) ? null : batting.Count(x => x.Dismissed == true);
        int? legalBalls = Total(bowling.Select(x => x.LegalBalls));
        var best = bowling.OrderByDescending(x => x.Wickets).ThenBy(x => x.Runs).FirstOrDefault();
        var recent = matches.OrderByDescending(x => x.Card.Date).ThenByDescending(x => x.Card.MatchId).Take(10)
            .Select(x => new MatchPerformance(x.Card.MatchId, x.Card.Date, x.Card.Opponent,
                x.Player!.Batting.Sum(b => b.Runs), x.Player.Bowling.Sum(b => b.Wickets),
                x.Player.Bowling.Sum(b => b.Runs), Total(x.Player.Bowling.Select(b => b.LegalBalls)))).ToArray();
        return new PlayerStats(playerId, matches.OrderByDescending(x => x.Card.Date).First().Player!.Name,
            matches.Length, batting.Length, runs, dismissals is null ? null : batting.Length - dismissals,
            Ratio(runs, dismissals), Ratio(runs, Total(batting.Select(x => x.Balls)), 100),
            Total(batting.Select(x => x.Fours)), Total(batting.Select(x => x.Sixes)),
            batting.Length == 0 ? null : batting.Max(x => x.Runs), batting.Count(x => x.Runs is >= 50 and < 100),
            batting.Count(x => x.Runs >= 100), bowling.Length, wickets, conceded, legalBalls,
            legalBalls is null ? null : FormatOvers(legalBalls.Value), Ratio(conceded, wickets),
            Ratio(conceded, legalBalls, 6), legalBalls is null ? null : Ratio(legalBalls.Value, wickets),
            Total(bowling.Select(x => x.Maidens)), Total(bowling.Select(x => x.Wides)),
            Total(bowling.Select(x => x.NoBalls)), best is null ? null : $"{best.Wickets}/{best.Runs}",
            bowling.Count(x => x.Wickets >= 5), recent);
    }
}
