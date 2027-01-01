using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Storage;

namespace CreaseIQ.Mobile;
public sealed class App : Application
{
    protected override Window CreateWindow(IActivationState? activationState)=>new(new StatsPage());
}

public sealed class StatsPage : ContentPage
{
    private static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(30)};
    private static readonly HttpClient RefreshHttp=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromMinutes(10)};
    private static readonly Color Background=Color.FromArgb("#0B1424"),Panel=Color.FromArgb("#14243B"),Accent=Color.FromArgb("#70B7FF"),Text=Color.FromArgb("#F1F6FF"),Muted=Color.FromArgb("#A9B9D0");
    private readonly Entry endpoint=new(){Placeholder="https://your-development-api/"},
        playerId=new(){Placeholder="Play-Cricket player ID",Keyboard=Keyboard.Numeric},
        localKey=new(){Placeholder="CreaseIQ development access key",IsPassword=true};
    private readonly Label status=new(){Text="Configure your local development API.",TextColor=Muted};
    private readonly VerticalStackLayout metrics=new(){Spacing=12};
    private readonly Button load=new(){Text="Load cached statistics",BackgroundColor=Panel,TextColor=Text,CornerRadius=12};
    private readonly Button refresh=new(){Text="Refresh player statistics",BackgroundColor=Accent,TextColor=Background,CornerRadius=12};
    private readonly Label refreshStatus=new(){Text="Play-Cricket refreshes are available once every 24 hours after a successful import.",TextColor=Muted};
    public StatsPage()
    {
        Title="CreaseIQ"; BackgroundColor=Background;
        foreach(var field in new[]{endpoint,playerId,localKey}){field.TextColor=Text;field.PlaceholderColor=Muted;field.BackgroundColor=Panel;}
        var layout=new VerticalStackLayout{Spacing=14,Padding=new Thickness(22,28)};
        layout.Children.Add(new Label{Text="CreaseIQ",TextColor=Accent,FontSize=32,FontAttributes=FontAttributes.Bold});
        layout.Children.Add(new Label{Text="Player performance",TextColor=Text,FontSize=24,FontAttributes=FontAttributes.Bold});
        layout.Children.Add(new Label{Text="Connected statistics · development build",TextColor=Muted});
        layout.Children.Add(endpoint);layout.Children.Add(playerId);layout.Children.Add(localKey);layout.Children.Add(refresh);layout.Children.Add(load);layout.Children.Add(refreshStatus);layout.Children.Add(status);layout.Children.Add(metrics);
        Content=new ScrollView{Content=layout};
        load.Clicked+=async (_,_)=>await LoadAsync(false);
        refresh.Clicked+=async (_,_)=>await LoadAsync(true);
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        endpoint.Text=Preferences.Default.Get("ApiUrl","");
        playerId.Text=Preferences.Default.Get("PlayerId","");
        try{localKey.Text=await SecureStorage.Default.GetAsync("developmentAccessKey")??"";}catch{status.Text="Secure storage unavailable; enter the development key.";}
    }
    private async Task LoadAsync(bool requestRefresh)
    {
        if(!Uri.TryCreate(endpoint.Text,UriKind.Absolute,out var uri)||uri.Scheme!=Uri.UriSchemeHttps||string.IsNullOrWhiteSpace(playerId.Text)||string.IsNullOrWhiteSpace(localKey.Text))
        {status.Text="Enter an HTTPS API URL, player ID and development access key.";return;}
        load.IsEnabled=false;refresh.IsEnabled=false;status.Text="Loading…";metrics.Children.Clear();
        try
        {
            Preferences.Default.Set("ApiUrl",uri.ToString());Preferences.Default.Set("PlayerId",playerId.Text);
            await SecureStorage.Default.SetAsync("developmentAccessKey",localKey.Text);
            if(requestRefresh)
            {
                refreshStatus.Text="Checking daily refresh availability…";
                try
                {
                    var refreshUri=new Uri(uri.ToString().TrimEnd('/')+"/players/"+Uri.EscapeDataString(playerId.Text)+"/sync");
                    using var refreshRequest=new HttpRequestMessage(HttpMethod.Post,refreshUri);
                    refreshRequest.Headers.Add("X-CreaseIQ-Key",localKey.Text);
                    using var refreshResponse=await RefreshHttp.SendAsync(refreshRequest);
                    if(refreshResponse.IsSuccessStatusCode)
                    {
                        using var info=JsonDocument.Parse(await refreshResponse.Content.ReadAsStringAsync());
                        var root=info.RootElement;
                        var next=root.GetProperty("nextRefreshUtc").GetDateTimeOffset().ToLocalTime();
                        refreshStatus.Text=(root.GetProperty("refreshed").GetBoolean()?"Statistics refreshed. ":"Using cached statistics. ")+$"Next eligible refresh: {next:g}.";
                    }
                    else refreshStatus.Text="Refresh not completed. You can retry; showing available cached statistics.";
                }
                catch(Exception){refreshStatus.Text="Refresh not completed. You can retry; showing available cached statistics.";}
            }
            var url=new Uri(uri.ToString().TrimEnd('/')+"/graphql");
            using var request=new HttpRequestMessage(HttpMethod.Post,url);
            request.Headers.Add("X-CreaseIQ-Key",localKey.Text);
            request.Content=JsonContent.Create(new{query="query Player($id: String!){playerStats(playerId:$id){name matches runs wickets battingAverage battingStrikeRate highestScore overs bowlingAverage economy bowlingStrikeRate bestBowling recentMatches { date opponent runs wickets runsConceded }}}",variables=new{id=playerId.Text}});
            using var response=await Http.SendAsync(request);
            if(!response.IsSuccessStatusCode){status.Text=$"API returned HTTP {(int)response.StatusCode}.";return;}
            using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if(json.RootElement.TryGetProperty("errors",out _)){status.Text="GraphQL request failed. Check API settings.";return;}
            var p=json.RootElement.GetProperty("data").GetProperty("playerStats");
            if(p.ValueKind==JsonValueKind.Null){status.Text="No authorised player data yet. Run an import first.";return;}
            status.Text=p.GetProperty("name").GetString()+" • "+p.GetProperty("matches").ToString()+" matches";
            foreach(var (key,label) in new[]{("runs","Runs"),("wickets","Wickets"),("battingAverage","Batting average"),("battingStrikeRate","Batting strike rate"),("highestScore","Highest score"),("overs","Overs"),("bowlingAverage","Bowling average"),("economy","Economy"),("bowlingStrikeRate","Bowling strike rate"),("bestBowling","Best figures")})
            {
                var value=p.GetProperty(key);
                metrics.Children.Add(new Border{StrokeThickness=0,BackgroundColor=Panel,Padding=16,Content=new VerticalStackLayout{Children={new Label{Text=label,TextColor=Muted,FontSize=14},new Label{Text=value.ValueKind==JsonValueKind.Null?"—":value.ToString(),TextColor=Accent,FontSize=27,FontAttributes=FontAttributes.Bold}}}});
            }
            metrics.Children.Add(new Label{Text="Recent matches",TextColor=Text,FontSize=20,FontAttributes=FontAttributes.Bold});
            foreach(var m in p.GetProperty("recentMatches").EnumerateArray())
                metrics.Children.Add(new Label{Text=$"{m.GetProperty("date")} · {m.GetProperty("opponent")} · {m.GetProperty("runs")} runs · {m.GetProperty("wickets")}/{m.GetProperty("runsConceded")}",TextColor=Text});
        }
        catch(Exception){status.Text="Unable to load statistics. Check your API connection, key and HTTPS certificate.";}
        finally{load.IsEnabled=true;refresh.IsEnabled=true;}
    }
}
