using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Server;
using Wkp.Platform.Api;
using Wkp.Platform.Climate;
using Wkp.Platform.Forecasts;
using Wkp.Platform.History;
using Wkp.Platform.Store;

namespace Wkp.Platform.Agents;

/// <param name="Modification">How the values differ from what the source publishes.</param>
/// <param name="IssuedAt">When the source computed its forecast.</param>
/// <param name="Overdue">Whether a newer delivery should have come.</param>
public sealed record KnownSource(
    string Name, SourceKind Kind, string License, string LicenseUrl, string? Attribution, string? Modification, string? Release, DateTimeOffset? IssuedAt, DateTimeOffset? RetrievedAt,
    bool Overdue);

public sealed record Coverage(IReadOnlyList<KnownSource> Sources, IReadOnlyList<string> Notes);

/// <summary>The tools for agents. They ask the same as the HTTP API and only word the answer for a model.</summary>
internal sealed class AgentTools(Sources sources, PlaceWeather weather, TypicalWeather typical, PastWeather past, ClimateSearch search)
{
    public const string NoData = "The store has no weather data yet. It cannot say anything about the weather anywhere.";

    public const string NotKnown =
        "The store knows no names of places, no warnings, no values of single hours, no temperature of the sea, and nothing about past days except what stations measured in the last ten years.";

    [McpServerTool(Name = "get_coverage", Title = "Get the coverage", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Lists the sources of the weather data with their licenses, whether they forecast days, tell what is typical for a month or measured single days, and how old their data are.")]
    public async Task<Coverage> Coverage(CancellationToken cancellationToken = default)
    {
        var states = await sources.Read(cancellationToken);
        return new(
            [.. states.Select(s => new KnownSource(
                s.Source.Name, s.Source.Kind, s.Source.License, s.Source.LicenseUrl, s.Source.Attribution, s.Source.Modification,
                s.Delivery?.Release, s.Delivery?.IssuedAt, s.Delivery?.RetrievedAt, s.Overdue))],
            states.Any(s => s.Delivery is not null) ? [NotKnown] : [NoData]);
    }

    private const string Height = "Metres above sea level. Give it whenever you know it: without it a station on a mountain can speak for the valley.";

    [McpServerTool(Name = "get_weather", Title = "Get the weather", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("""
        The weather at a place for up to 62 days. 'forecast' has a value for each day, for today and the nine days after it. 'typical' has the averages of the last
        ten years for the days beyond, which say nothing about a single day. Never present them as a forecast.
        """)]
    public Task<WeatherAnswer> Weather(
        [Description("Latitude in degrees.")] double lat, [Description("Longitude in degrees.")] double lon,
        [Description("The first day at the place, such as 2027-05-01.")] string from, [Description("The last day, such as 2027-05-08.")] string until,
        [Description(Height)] double? elevation = null, CancellationToken cancellationToken = default) =>
        weather.Answer(new(lat, lon, elevation, Day(nameof(from), from), Day(nameof(until), until)), Language.En, cancellationToken);

    [McpServerTool(Name = "get_climate", Title = "Get the typical year", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("What is typical at a place in each of the twelve months, such as to find the best time for it. Averages of the last ten years and no forecast.")]
    public Task<ClimateAnswer> Climate(
        [Description("Latitude in degrees.")] double lat, [Description("Longitude in degrees.")] double lon, [Description(Height)] double? elevation = null,
        CancellationToken cancellationToken = default) =>
        typical.Year(lat, lon, elevation, Language.En, cancellationToken);

    [McpServerTool(Name = "get_history", Title = "Get the last years", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("""
        What a station measured at a place on the same days in each of the last ten years, such as for 'Was February ever this warm?' or 'Does it often snow at Christmas?'.
        'years' has one row for each complete year, 'average' and 'extremes' are about them, and 'runningYear' is there to compare. Nothing before 'firstYear' is
        known: say 'in the last ten years' and never 'ever'. It is no forecast.
        """)]
    public Task<HistoryAnswer> History(
        [Description("Latitude in degrees.")] double lat, [Description("Longitude in degrees.")] double lon,
        [Description("The first day in every year, as month and day, such as 02-01.")] string from,
        [Description("The last day, such as 02-29 for the whole February. Before the first one it is in the next year. At most 92 days.")] string until,
        [Description(Height)] double? elevation = null,
        [Description("Whether to have the values of every single day. Leave it out unless a question needs them: the answer gets long.")] bool? days = null,
        CancellationToken cancellationToken = default) =>
        past.Answer(lat, lon, elevation, from, until, days ?? false, Language.En, cancellationToken);

    [McpServerTool(Name = "find_climate", Title = "Find a climate", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("""
        Finds where the weather of a month is typically as wanted. The results are weather stations, each for the area around it, and no destinations. All criteria have to
        be met, and the limits belong to the allowed values. Leave out what nobody asked for: each criterion also removes the stations that do not measure it, and
        only few of them measure sunshine.
        """)]
    public Task<ClimateSearchAnswer> Find(
        [Description("The month, from 1 to 12.")] int month,
        [Description("Latitude of the center of the area. Needs 'lon' and 'radiusKm'. Without an area the search is for the whole world.")] double? lat = null,
        [Description("Longitude of the center.")] double? lon = null, [Description("How far from the center, in kilometres.")] double? radiusKm = null,
        [Description("Another way to name the area: west,south,east,north in degrees, such as '-10,35,30,60'.")] string? bbox = null,
        [Description("The least average of the daily maximum, in degrees Celsius.")] double? minTemperatureMax = null,
        [Description("The greatest one.")] double? maxTemperatureMax = null,
        [Description("The least average of the daily minimum, in degrees Celsius.")] double? minTemperatureMin = null,
        [Description("The greatest one.")] double? maxTemperatureMin = null,
        [Description("The least share of days with at least 1 mm of rain, from 0 to 1.")] double? minRainDayShare = null,
        [Description("The greatest one, such as 0.1 for hardly any rain or 0.25 for rare rain.")] double? maxRainDayShare = null,
        [Description("The least rain in millimetres per month.")] double? minRainAmount = null, [Description("The greatest one.")] double? maxRainAmount = null,
        [Description("The least sunshine in hours per day.")] double? minSunshineHours = null, [Description("The greatest one.")] double? maxSunshineHours = null,
        [Description("The least hours from sunrise to sunset.")] double? minDayLength = null, [Description("The greatest one.")] double? maxDayLength = null,
        [Description("By words instead of numbers, separated by commas: freezing, cold, cool, mild, warm, hot, very_hot.")] string? temperature = null,
        [Description("The same for the sun: hardly_any, little, some, much, very_much.")] string? sun = null,
        [Description("The same for the days with rain: hardly_any, rare, occasional, frequent, most_days.")] string? rain = null,
        [Description("Whether the rain is often heavy when it rains.")] bool? heavyRain = null,
        [Description("'distance', which is the default with a center, or temperatureMax, temperatureMin, rainDayShare, rainAmount, sunshineHours or dayLength. A '-' before it puts the greatest first.")]
        string? sort = null,
        [Description("How many results at most, up to 50. The default is 20.")] int? limit = null, CancellationToken cancellationToken = default) =>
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
            TemperatureMax = new(minTemperatureMax, maxTemperatureMax),
            TemperatureMin = new(minTemperatureMin, maxTemperatureMin),
            RainDayShare = new(minRainDayShare, maxRainDayShare),
            RainAmount = new(minRainAmount, maxRainAmount),
            SunshineHours = new(minSunshineHours, maxSunshineHours),
            DayLength = new(minDayLength, maxDayLength),
        }, Language.En, cancellationToken);

    /// <summary>The library would only say that the tool failed.</summary>
    private static DateOnly Day(string name, string text) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
        ? day
        : throw ProblemException.Invalid($"'{name}' must be a day such as 2027-05-01.");
}
