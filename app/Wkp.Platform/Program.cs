using Wkp.Platform.Agents;
using Wkp.Platform.Api;
using Wkp.Platform.Climate;
using Wkp.Platform.Editing;
using Wkp.Platform.Forecasts;
using Wkp.Platform.History;
using Wkp.Platform.Hosting;
using Wkp.Platform.Identity;
using Wkp.Platform.Importing;
using Wkp.Platform.Places;
using Wkp.Platform.Store;

if (args is ["publish", ..])
{
    return await PublishCommand.Run(args[1..], Console.Out);
}

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.AddServerHeader = false;
    kestrel.Limits.MaxRequestBodySize = 1_000_000;
});

var settings = builder.Services.AddSettings();
var map = settings.GetConfig<MapSettings>()!;
builder.AddIdentity(settings.GetConfig<AuthSettings>()!);

builder.Services.AddLog()
    .AddStore()
    .AddPlaces()
    .AddSingleton<TypicalWeather>()
    .AddSingleton<PlaceWeather>().AddSingleton<ClimateSearch>().AddSingleton<PastWeather>()
    .AddSingleton<WeatherQuestions>()
    .AddSingleton<EntryReader>()
    .AddSingleton<EntryEditor>()
    .AddSingleton<ValueInspection>()
    .AddSingleton<Turns>()
    .AddSingleton<DatabaseState>()
    .AddSingleton<DatabaseProbe>()
    .AddHostedService<DatabaseStartup>()
    .AddHostedService<ForecastArrival>()
    .AddHostedService<HistoryArrival>();

builder.Services.ConfigureHttpJsonOptions(json => ApiJson.Configure(json.SerializerOptions));
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
builder.Services.AddExceptionHandler<ApiErrors>();
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = context =>
    context.ProblemDetails.Extensions.TryAdd("code", context.HttpContext.Response.StatusCode switch
    {
        StatusCodes.Status401Unauthorized => "unauthenticated",
        StatusCodes.Status403Forbidden => "forbidden",
        StatusCodes.Status404NotFound => "not_found",
        _ => "invalid",
    }));
builder.Services.AddOpenApi();
builder.Services.AddAgents();

var app = builder.Build();

// Refuses to start with an address that would send its secret unprotected.
_ = app.Services.GetRequiredService<PlaceCatalog>();

app.UseRequestLog();
app.UseSecurityHeaders(map);
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseDefaultFiles();
app.UseStaticFiles(WebDefaults.Files);
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseChangeHeader();
app.Use((http, next) => (http.Request.Path.StartsWithSegments("/api") || http.Request.Path.StartsWithSegments(AgentEndpoint.Path))
    && !http.RequestServices.GetRequiredService<DatabaseState>().IsReady
    ? throw ProblemException.Unavailable("The database is not ready yet.")
    : next(http));
app.UseLoadLimit();

app.MapHealth();
app.MapIdentity();
app.MapWeather();
app.MapEntries();
app.MapDeliveries();
app.MapAgents();
app.MapOpenApi("/api/{documentName}/openapi.json").RequireAuthorization(Permissions.Read);
app.MapUserInterface();

app.Run();

// What ended the service has set it.
return Environment.ExitCode;
