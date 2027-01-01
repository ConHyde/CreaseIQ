using System.Security.Cryptography;
using System.Text;
using CreaseIQ.Application;
using CreaseIQ.Domain;
using CreaseIQ.Infrastructure;
using Microsoft.EntityFrameworkCore;
using HotChocolate;

var builder=WebApplication.CreateBuilder(args);
var options=builder.Configuration.GetSection("PlayCricket").Get<PlayCricketOptions>() ?? new();
var accessKey=builder.Configuration["Api:AccessKey"];
if(string.IsNullOrWhiteSpace(accessKey)||accessKey.Length<32) throw new InvalidOperationException("Set Api:AccessKey (at least 32 random characters) through user secrets.");
var conn=builder.Configuration.GetConnectionString("Cricket") ?? throw new InvalidOperationException("Configure ConnectionStrings:Cricket.");
builder.Services.AddSingleton(options);
builder.Services.AddDbContextFactory<CricketDb>(o=>o.UseNpgsql(conn));
builder.Services.AddSingleton<IScorecardStore,ScorecardStore>();
builder.Services.AddHttpClient<IPlayCricketClient,PlayCricketClient>(http=>http.Timeout=TimeSpan.FromSeconds(45))
    .ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler{AllowAutoRedirect=false})
    .RemoveAllLoggers();
builder.Services.AddSingleton<SyncService>();
builder.Services.AddHostedService<NightlySync>();
builder.Services.AddGraphQLServer().AddQueryType<Query>();
var app=builder.Build();
// Development bootstrap only; use proper migrations and identity before production.
if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("This single-club development API is not production-ready.");
await using (var scope=app.Services.CreateAsyncScope())
{
    var factory=scope.ServiceProvider.GetRequiredService<IDbContextFactory<CricketDb>>();
    await using var db=await factory.CreateDbContextAsync();
    await db.Database.EnsureCreatedAsync();
}
app.Use(async (context,next)=>{
    if(context.Request.Path=="/health"){await next();return;}
    var supplied=context.Request.Headers["X-CreaseIQ-Key"].ToString();
    if(!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied),Encoding.UTF8.GetBytes(accessKey)))
    {context.Response.StatusCode=401;return;}
    await next();
});
app.MapGet("/health",()=>Results.Ok(new{status="ready"}));
app.MapPost("/sync",async (SyncService sync,PlayCricketOptions settings,CancellationToken ct)=>{
    try{return Results.Ok(await sync.SyncAsync(settings.SiteId,settings.Season,settings.PlayerIds.ToHashSet(StringComparer.Ordinal),ct));}
    catch(Exception) when (!ct.IsCancellationRequested){return Results.Problem("Sync failed. Check club authorisation, settings and upstream availability.",statusCode:502);}
});
app.MapGraphQL();
await app.RunAsync();

public sealed class Query
{
    public async Task<PlayerStats?> GetPlayerStats(string playerId,[Service] IScorecardStore store,[Service] PlayCricketOptions settings,CancellationToken ct)
    {
        if(!settings.PlayerIds.Contains(playerId,StringComparer.Ordinal)) return null;
        var cards=await store.ReadAsync(settings.SiteId,settings.Season,ct);
        return CricketMath.Calculate(playerId,cards.Select(c=>c.Scorecard));
    }
    public string[] GetConfiguredPlayerIds([Service] PlayCricketOptions settings)=>settings.PlayerIds;
}
public sealed class NightlySync(SyncService sync,PlayCricketOptions settings,ILogger<NightlySync> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if(!settings.EnableNightlySync)return;
        using var timer=new PeriodicTimer(TimeSpan.FromHours(24));
        do
        {
            try{var result=await sync.SyncAsync(settings.SiteId,settings.Season,settings.PlayerIds.ToHashSet(StringComparer.Ordinal),ct);logger.LogInformation("Imported {Count} scorecards.",result.Imported);}
            catch(Exception) when(!ct.IsCancellationRequested){logger.LogWarning("Nightly sync unsuccessful; check authorised configuration and service availability.");}
        }while(await timer.WaitForNextTickAsync(ct));
    }
}
