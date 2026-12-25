using System.ComponentModel;
using System.Reflection;
using System.Security.Claims;
using Wkp.Platform.Climate;
using Wkp.Platform.Forecasts;
using Wkp.Platform.History;
using Wkp.Platform.Hosting;
using Wkp.Platform.Identity;
using Wkp.Platform.Places;
using Wkp.Platform.Store;

namespace Wkp.Platform.Api;

/// <param name="Id">Tells apart people of the same name.</param>
/// <param name="SignIn"><c>oidc</c>, or <c>development</c> where everybody at this computer is signed in.</param>
/// <param name="Passkeys">Whether this person can set up a passkey here, for <c>/auth/passkeys</c>.</param>
/// <param name="Map">Where the user interface gets its map from.</param>
/// <param name="AgentAddress">Where agents connect to, if the settings name it.</param>
public sealed record MeAnswer(string Id, string Name, IReadOnlyList<string> Permissions, string SignIn, bool Passkeys, MapSettings Map, string? AgentAddress);

/// <summary>The section <c>Map</c> of the configuration: where the browser gets the map from.</summary>
/// <param name="TilesUrl">A TileJSON with vector tiles in the schema of OpenMapTiles. It names its attribution, and its tiles are on the same host.</param>
/// <param name="GlyphsUrl">The letters of its names, with <c>{fontstack}</c> and <c>{range}</c>. Needs Noto Sans in regular and bold.</param>
public sealed record MapSettings(
    string TilesUrl = "https://tiles.openfreemap.org/planet",
    string GlyphsUrl = "https://tiles.openfreemap.org/fonts/{fontstack}/{range}.pbf");

/// <summary>What the answers of the service refer to.</summary>
public sealed record ReferenceAnswer(IReadOnlyList<SourceInfo> Sources, TraitSteps Traits);

/// <summary>The endpoints of <c>/api/v1</c>. Each one names the permission it needs.</summary>
internal static class WeatherEndpoints
{
    private const string Elevation = "Metres above sea level. Without it a station at another height may be used.";
    private const string Languages = "The language of the texts: 'en' or 'de'.";

    public static void MapWeather(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1");
        api.MapGet("/me", (ClaimsPrincipal user, Permissions permissions, AuthSettings auth, MapSettings map) =>
            new MeAnswer(
                user.Identifier(), user.Actor(), permissions.Of(user), auth.HasProvider ? "oidc" : "development",
                auth.OwnPage && user.Identity?.AuthenticationType == IdentitySetup.Provider, map, auth.Agents.Address))
            .RequireAuthorization();

        var read = api.MapGroup("").RequireAuthorization(Permissions.Read).LimitQuestions();
        read.MapGet("/reference", async (Sources sources, CancellationToken cancellationToken) =>
            new ReferenceAnswer([.. (await sources.Read(cancellationToken)).Select(s => s.Source)], Traits.Steps));

        read.MapGet("/sources", (ClaimsPrincipal user, Permissions permissions, SourceHistory history, CancellationToken cancellationToken) =>
            history.Read(permissions.Has(user, Permissions.Edit), cancellationToken));
        read.MapGet("/places", ([Description("A part of the name.")] string q, PlaceFinder places, CancellationToken cancellationToken) =>
            places.Find(q, cancellationToken)).AddEndpointFilter(PlainQuery);

        read.MapGet("/weather", (
            double lat, double lon, [Description(Elevation)] double? elevation,
            [Description("The first day at the place, such as 2027-05-01.")] DateOnly from,
            [Description("The last day. A period has at most 62 days.")] DateOnly until,
            [Description(Languages)] string? lang, PlaceWeather weather, CancellationToken cancellationToken) =>
            weather.Answer(new(lat, lon, elevation, from, until), Spoken(lang), cancellationToken)).AddEndpointFilter(PlainQuery);

        read.MapPost("/weather/query", (WeatherQuery query, ClaimsPrincipal user, WeatherQuestions questions, CancellationToken cancellationToken) =>
            questions.Answer(query, Spoken(query.Lang), user, cancellationToken)).LimitEachQuestion();

        read.MapGet("/climate", (
            double lat, double lon, [Description(Elevation)] double? elevation, [Description(Languages)] string? lang, TypicalWeather typical, CancellationToken cancellationToken) =>
            typical.Year(lat, lon, elevation, Spoken(lang), cancellationToken)).AddEndpointFilter(PlainQuery);

        read.MapGet("/history", (
            double lat, double lon, [Description(Elevation)] double? elevation,
            [Description("The first day in every year, as month and day, such as 02-01.")] string from,
            [Description("The last day, such as 02-29. Before the first one it is in the next year. At most 92 days.")] string until,
            [Description("Whether to have the values of every single day.")] bool? days,
            [Description(Languages)] string? lang, PastWeather past, CancellationToken cancellationToken) =>
            past.Answer(lat, lon, elevation, from, until, days ?? false, Spoken(lang), cancellationToken)).AddEndpointFilter(PlainQuery);

        read.MapGet("/climate/search", (
            [Description("The month, from 1 to 12.")] int month,
            [Description("The center of the area, together with 'lon' and 'radiusKm'. Without an area the search is for the whole world.")] double? lat,
            double? lon, double? radiusKm,
            [Description("Another way to name the area: west,south,east,north in degrees. West may be greater than east, across the date line.")] string? bbox,
            [Description("Degrees Celsius. All limits belong to the allowed values.")] double? minTemperatureMax, double? maxTemperatureMax,
            double? minTemperatureMin, double? maxTemperatureMin,
            [Description("The share of days with at least 1 mm of rain, from 0 to 1.")] double? minRainDayShare, double? maxRainDayShare,
            [Description("Millimetres per month.")] double? minRainAmount, double? maxRainAmount,
            [Description("Hours per day.")] double? minSunshineHours, double? maxSunshineHours,
            [Description("Hours from sunrise to sunset.")] double? minDayLength, double? maxDayLength,
            [Description("One or more traits, separated by commas, such as 'warm,hot'. '/reference' lists them.")] string? temperature, string? sun, string? rain, bool? heavyRain,
            [Description("'distance' or the name of a value, with '-' before it for the greatest first.")] string? sort,
            [Description("How many results at most, up to 50.")] int? limit,
            [Description("Whether to say where all the stations are, such as for a map.")] bool? positions,
            [Description(Languages)] string? lang, ClimateSearch search, CancellationToken cancellationToken) =>
            search.Find(new(month)
            {
                Lat = lat,
                Lon = lon,
                RadiusKm = radiusKm,
                Bbox = bbox,
                Temperature = temperature,
                Sun = sun,
                Rain = rain,
                HeavyRain = heavyRain,
                Sort = sort,
                Limit = limit,
                Positions = positions ?? false,
                TemperatureMax = new(minTemperatureMax, maxTemperatureMax),
                TemperatureMin = new(minTemperatureMin, maxTemperatureMin),
                RainDayShare = new(minRainDayShare, maxRainDayShare),
                RainAmount = new(minRainAmount, maxRainAmount),
                SunshineHours = new(minSunshineHours, maxSunshineHours),
                DayLength = new(minDayLength, maxDayLength),
            }, Spoken(lang), cancellationToken)).AddEndpointFilter(PlainQuery);
    }

    private static Language Spoken(string? lang) => lang switch
    {
        null or "en" => Language.En,
        "de" => Language.De,
        _ => throw ProblemException.Invalid("'lang' must be 'en' or 'de'."),
    };

    /// <summary>
    /// A misspelled name would silently ask another question. And a comma would count as a separator of thousands: <c>4,8</c> would
    /// silently become 48, a place far away.
    /// </summary>
    internal static ValueTask<object?> PlainQuery(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var known = context.HttpContext.GetEndpoint()!.Metadata.GetRequiredMetadata<MethodInfo>().GetParameters()
            .Where(p => p.ParameterType != typeof(CancellationToken) && (p.ParameterType.IsValueType || p.ParameterType == typeof(string)))
            .ToDictionary(p => p.Name!, p => p.ParameterType != typeof(string), StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in context.HttpContext.Request.Query)
        {
            if (!known.TryGetValue(name, out var isNumber))
            {
                throw ProblemException.Invalid($"The question has a parameter that is unknown here. There are: {string.Join(", ", known.Keys)}.");
            }

            if (isNumber && value.ToString().Contains(','))
            {
                throw ProblemException.Invalid($"'{name}' must be one value, with a point for the decimals.");
            }
        }

        return next(context);
    }
}
