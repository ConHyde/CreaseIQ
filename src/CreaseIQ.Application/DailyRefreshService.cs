namespace CreaseIQ.Application;

/// <summary>UTC checkpoint of the last completed, successful refresh for a player.</summary>
public record PlayerRefreshCheckpoint(string PlayerId, DateTimeOffset LastSuccessfulRefreshUtc);
public interface IPlayerRefreshStore
{
    Task<IReadOnlyList<PlayerRefreshCheckpoint>> ReadAsync(int siteId, CancellationToken ct);
    Task MarkSucceededAsync(int siteId, IReadOnlySet<string> playerIds, DateTimeOffset succeededAtUtc, CancellationToken ct);
}
public record RefreshResult(bool Refreshed, DateTimeOffset LastSuccessfulRefreshUtc,
    DateTimeOffset NextRefreshUtc, SyncResult? Import);

/// <summary>
/// A successful club import covers its authorised players. Failed/cancelled imports never advance
/// the checkpoint. All API entry points share this singleton to coalesce concurrent refreshes.
/// </summary>
public sealed class DailyRefreshService(SyncService sync, IPlayerRefreshStore checkpoints, TimeProvider clock)
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromHours(24);
    private readonly SemaphoreSlim gate = new(1, 1);

    public async Task<RefreshResult> RefreshAsync(int siteId, int season, IReadOnlySet<string> authorisedPlayers,
        string? requestingPlayerId, CancellationToken ct)
    {
        if (siteId <= 0 || season is < 1900 or > 2100 || authorisedPlayers.Count == 0)
            throw new ArgumentException("Configure a valid club ID, season and authorised player IDs.");
        if (requestingPlayerId is not null && !authorisedPlayers.Contains(requestingPlayerId))
            throw new ArgumentException("Player is not authorised for this club.");

        await gate.WaitAsync(ct);
        try
        {
            // The check happens under the lock, so queued requests see the new checkpoint.
            var saved = (await checkpoints.ReadAsync(siteId, ct)).ToDictionary(x => x.PlayerId, x => x.LastSuccessfulRefreshUtc, StringComparer.Ordinal);
            var now = clock.GetUtcNow();
            var requested = requestingPlayerId is null ? authorisedPlayers : new HashSet<string>(StringComparer.Ordinal) { requestingPlayerId };
            var fresh = requested.All(id => saved.TryGetValue(id, out var completedAt) && now < completedAt + Cooldown);
            if (fresh)
            {
                // A club-level caller is eligible again when the first requested player becomes stale.
                var oldest = requested.Min(id => saved[id]);
                return new RefreshResult(false, oldest, oldest + Cooldown, null);
            }

            var outcome = await sync.SyncAsync(siteId, season, authorisedPlayers, ct);
            ct.ThrowIfCancellationRequested();
            var succeededAt = clock.GetUtcNow();
            // Persist only after all upstream calls and scorecard writes complete successfully.
            await checkpoints.MarkSucceededAsync(siteId, authorisedPlayers, succeededAt, ct);
            return new RefreshResult(true, succeededAt, succeededAt + Cooldown, outcome);
        }
        finally { gate.Release(); }
    }
}
