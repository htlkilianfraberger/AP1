using AP1.Components;
using AP1.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpClient();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<ApiResultCache>();
var openF1BaseUrl = builder.Configuration["OpenF1:BaseUrl"] ?? "http://localhost:8000/v1/";
var openF1Uri = new Uri(openF1BaseUrl.EndsWith('/') ? openF1BaseUrl : openF1BaseUrl + "/");
var jolpicaUri = new Uri(openF1Uri.GetLeftPart(UriPartial.Authority) + "/ergast/f1/");

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddHttpClient<RaceCalendarService>(client => client.BaseAddress = openF1Uri);
builder.Services.AddHttpClient<JolpicaArchiveService>(client =>
{
    client.BaseAddress = jolpicaUri;
    client.Timeout = TimeSpan.FromSeconds(90);
});
builder.Services.AddHttpClient<RaceWeekendService>(client =>
{
    client.BaseAddress = openF1Uri;
    client.Timeout = TimeSpan.FromSeconds(60);
});
builder.Services.AddHttpClient<RaceReplayService>(client =>
{
    client.BaseAddress = openF1Uri;
    client.Timeout = TimeSpan.FromSeconds(120);
});

builder.Services.AddHttpClient<OpenF1Service>(client =>
{
    client.BaseAddress = openF1Uri;
    client.Timeout = TimeSpan.FromSeconds(60);
});

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

// Blazor Server uses SignalR for its interactive circuit. Explicitly enable
// WebSockets so the circuit can upgrade when the app runs behind Docker port
// publishing or another HTTP proxy; without a live circuit, @onchange handlers
// render as static HTML and the selected season never updates.
app.UseWebSockets();

app.UseStatusCodePagesWithReExecute(
    "/not-found",
    createScopeForStatusCodePages: true);

app.UseAntiforgery();

app.MapStaticAssets();
app.MapGet("/rennkalender/export", async (RaceCalendarService raceCalendarService, CancellationToken cancellationToken) =>
{
    var calendar = await raceCalendarService.CreateCurrentSeasonCalendarAsync(cancellationToken);
    var fileName = $"f1-rennkalender-{DateTime.UtcNow.Year}.ics";

    return Results.File(calendar, "text/calendar; charset=utf-8", fileName);
});

app.MapGet("/rennkalender/export/{year:int}", async (int year, RaceWeekendService service) =>
{
    if (!(await service.GetSeasonsAsync()).Contains(year)) return Results.NotFound();
    var races = await service.GetSeasonAsync(year);
    return Results.File(RaceCalendarService.CreateArchiveCalendar(year, races), "text/calendar; charset=utf-8", $"f1-rennkalender-{year}.ics");
});

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
