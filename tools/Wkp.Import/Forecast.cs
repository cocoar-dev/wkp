namespace Wkp.Import;

/// <summary>The keys of the store for the weather of a day.</summary>
internal static class Condition
{
    public const string Clear = "clear";
    public const string PartlyCloudy = "partly_cloudy";
    public const string Cloudy = "cloudy";
    public const string Fog = "fog";
    public const string Rain = "rain";
    public const string Sleet = "sleet";
    public const string Snow = "snow";
    public const string Thunderstorm = "thunderstorm";

    /// <param name="cover">The average share of the sky with clouds, from 0 to 1.</param>
    public static string Of(float cover) => cover < 0.25f ? Clear : cover < 0.7f ? PartlyCloudy : Cloudy;
}

/// <summary>The forecast for a point, with one value for each day. Null is what the source does not say.</summary>
/// <param name="TemperatureMax">Degrees Celsius.</param>
/// <param name="RainProbability">The share from 0 to 1 for at least 1 mm.</param>
/// <param name="RainAmount">Millimetres, snow as water.</param>
/// <param name="GustMax">Metres per second.</param>
internal sealed record ForecastPoint(
    string Id, string Kind, string? Name, double Lat, double Lon, float? Elevation, DateOnly FirstDay,
    string?[] Condition, float?[] TemperatureMax, float?[] TemperatureMin, float?[] RainProbability, float?[] RainAmount, float?[] GustMax)
{
    public bool IsEmpty => Condition.All(c => c is null)
        && new[] { TemperatureMax, TemperatureMin, RainProbability, RainAmount, GustMax }.All(values => values.All(v => v is null));
}

/// <summary>A source of forecasts.</summary>
internal interface IForecastSource
{
    /// <summary>When the source computed the newest forecast that it has completely.</summary>
    Task<DateTimeOffset> Newest();

    Task<IReadOnlyList<ForecastPoint>> Read(DateTimeOffset issued);
}
