using CreaseIQ.Domain;
namespace CreaseIQ.Application;

public record MatchSummary(long Id, string LastUpdated, bool Importable);
public record CachedMatch(long Id, string LastUpdated, Scorecard Scorecard);
public record SyncResult(int Examined, int Imported, int Skipped, int Removed);
public interface IPlayCricketClient
{
    Task<IReadOnlyList<MatchSummary>> ResultsAsync(int siteId, int season, CancellationToken ct);
    Task<Scorecard> ScorecardAsync(long matchId, int siteId, IReadOnlySet<string> allowedPlayers, CancellationToken ct);
}
public interface IScorecardStore
{
    Task<IReadOnlyList<CachedMatch>> ReadAsync(int siteId, int season, CancellationToken ct);
    Task PutAsync(int siteId, int season, CachedMatch match, CancellationToken ct);
    Task DeleteAsync(int siteId, int season, long matchId, CancellationToken ct);
}

public sealed class SyncService(IPlayCricketClient client, IScorecardStore store)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    public async Task<SyncResult> SyncAsync(int siteId, int season, IReadOnlySet<string> allowedPlayers, CancellationToken ct)
    {
        if (siteId <= 0 || season is < 1900 or > 2100 || allowedPlayers.Count == 0)
            throw new ArgumentException("Configure a valid club ID, season and authorised player IDs.");
        await gate.WaitAsync(ct);
        try
        {
            var scopeFingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join(",", allowedPlayers.OrderBy(id => id, StringComparer.Ordinal)))));
            var existing = (await store.ReadAsync(siteId, season, ct)).ToDictionary(x => x.Id);
            var results = (await client.ResultsAsync(siteId, season, ct)).GroupBy(x => x.Id).Select(g => g.Last()).ToArray();
            int imported = 0, skipped = 0, removed = 0;
            foreach (var result in results)
            {
                ct.ThrowIfCancellationRequested();
                if (!result.Importable)
                {
                    if (existing.ContainsKey(result.Id)) { await store.DeleteAsync(siteId, season, result.Id, ct); removed++; }
                    continue;
                }
                var cacheVersion = result.LastUpdated + "|" + scopeFingerprint;
                if (existing.TryGetValue(result.Id, out var old) && result.LastUpdated.Length > 0 &&
                    old.LastUpdated == cacheVersion &&
                    old.Scorecard.Players.All(p => allowedPlayers.Contains(p.PlayerId)))
                { skipped++; continue; }
                var scorecard = await client.ScorecardAsync(result.Id, siteId, allowedPlayers, ct);
                await store.PutAsync(siteId, season, new CachedMatch(result.Id, cacheVersion, scorecard), ct);
                imported++;
            }
            return new SyncResult(results.Length, imported, skipped, removed);
        }
        finally { gate.Release(); }
    }
}
