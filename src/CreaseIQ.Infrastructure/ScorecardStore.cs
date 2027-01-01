using System.Text.Json;
using CreaseIQ.Application;
using CreaseIQ.Domain;
using Microsoft.EntityFrameworkCore;

namespace CreaseIQ.Infrastructure;
public sealed class CachedScorecard
{
    public int SiteId {get;set;}
    public int Season {get;set;}
    public long MatchId {get;set;}
    public string LastUpdated {get;set;}="";
    public string Payload {get;set;}="";
}
public sealed class PlayerRefreshStamp
{
    public int SiteId { get; set; }
    public string PlayerId { get; set; } = "";
    public DateTimeOffset LastSuccessfulRefreshUtc { get; set; }
}
public sealed class CricketDb(DbContextOptions<CricketDb> options) : DbContext(options)
{
    public DbSet<CachedScorecard> Scorecards => Set<CachedScorecard>();
    public DbSet<PlayerRefreshStamp> PlayerRefreshStamps => Set<PlayerRefreshStamp>();
    protected override void OnModelCreating(ModelBuilder model)
    {
        var entity=model.Entity<CachedScorecard>();
        entity.HasKey(x=>new{x.SiteId,x.Season,x.MatchId});
        entity.Property(x=>x.Payload).HasColumnType("jsonb");
        var stamps = model.Entity<PlayerRefreshStamp>();
        stamps.ToTable("PlayerRefreshStamps");
        stamps.HasKey(x => new { x.SiteId, x.PlayerId });
        stamps.Property(x => x.LastSuccessfulRefreshUtc).HasColumnType("timestamp with time zone");
    }
}
public sealed class ScorecardStore(IDbContextFactory<CricketDb> factory) : IScorecardStore
{
    public async Task<IReadOnlyList<CachedMatch>> ReadAsync(int siteId,int season,CancellationToken ct)
    {
        await using var db=await factory.CreateDbContextAsync(ct);
        var rows=await db.Scorecards.AsNoTracking().Where(x=>x.SiteId==siteId && x.Season==season).ToListAsync(ct);
        return rows.Select(x=>new CachedMatch(x.MatchId,x.LastUpdated,JsonSerializer.Deserialize<Scorecard>(x.Payload) ?? throw new InvalidOperationException("Invalid cached scorecard."))).ToArray();
    }
    public async Task PutAsync(int siteId,int season,CachedMatch match,CancellationToken ct)
    {
        await using var db=await factory.CreateDbContextAsync(ct);
        var row=await db.Scorecards.FindAsync(new object[]{siteId,season,match.Id},ct);
        if(row is null){row=new(){SiteId=siteId,Season=season,MatchId=match.Id};db.Add(row);}
        row.LastUpdated=match.LastUpdated;row.Payload=JsonSerializer.Serialize(match.Scorecard);
        await db.SaveChangesAsync(ct);
    }
    public async Task DeleteAsync(int siteId,int season,long matchId,CancellationToken ct)
    {
        await using var db=await factory.CreateDbContextAsync(ct);
        await db.Scorecards.Where(x=>x.SiteId==siteId && x.Season==season && x.MatchId==matchId).ExecuteDeleteAsync(ct);
    }
}


public sealed class PlayerRefreshStore(IDbContextFactory<CricketDb> factory) : IPlayerRefreshStore
{
    public async Task<IReadOnlyList<PlayerRefreshCheckpoint>> ReadAsync(int siteId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.PlayerRefreshStamps.AsNoTracking().Where(x => x.SiteId == siteId)
            .Select(x => new PlayerRefreshCheckpoint(x.PlayerId, x.LastSuccessfulRefreshUtc)).ToListAsync(ct);
    }

    public async Task MarkSucceededAsync(int siteId, IReadOnlySet<string> playerIds, DateTimeOffset succeededAtUtc, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        // All covered player checkpoints are committed together.
        var existing = await db.PlayerRefreshStamps.Where(x => x.SiteId == siteId).ToDictionaryAsync(x => x.PlayerId, ct);
        foreach (var id in playerIds)
        {
            if (!existing.TryGetValue(id, out var stamp))
            {
                stamp = new PlayerRefreshStamp { SiteId = siteId, PlayerId = id };
                db.PlayerRefreshStamps.Add(stamp);
            }
            stamp.LastSuccessfulRefreshUtc = succeededAtUtc.ToUniversalTime();
        }
        await db.SaveChangesAsync(ct);
    }
}
