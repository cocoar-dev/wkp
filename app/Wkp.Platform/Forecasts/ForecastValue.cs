namespace Wkp.Platform.Forecasts;

/// <summary>The weather of a day in one word, the one that matters the most.</summary>
public enum Condition
{
    Clear,
    PartlyCloudy,
    Cloudy,
    Fog,
    Rain,

    /// <summary>Rain and snow, or rain that freezes.</summary>
    Sleet,
    Snow,
    Thunderstorm,
}

/// <summary>A number of the forecast of a day.</summary>
/// <param name="Key">Its column in the database.</param>
/// <param name="Field">Its name in answers.</param>
/// <param name="Min">What is below is no possible value.</param>
/// <param name="Max">What is above is no possible value.</param>
/// <param name="Digits">How many decimals an answer has.</param>
/// <param name="Deviation">A new forecast that is further away from what somebody decided on is remarkable.</param>
internal sealed record ForecastValue(string Key, string Field, float Min, float Max, int Digits, float Deviation)
{
    public const string ConditionField = "condition";

    public static readonly ForecastValue TemperatureMax = new("temperature_max", "temperatureMax", -90, 60, 1, 3);
    public static readonly ForecastValue TemperatureMin = new("temperature_min", "temperatureMin", -95, 50, 1, 3);
    public static readonly ForecastValue RainProbability = new("rain_probability", "rainProbability", 0, 1, 2, 0.4f);
    public static readonly ForecastValue RainAmount = new("rain_amount", "rainAmount", 0, 2000, 1, 20);
    public static readonly ForecastValue GustMax = new("gust_max", "gustMax", 0, 120, 1, 11);

    public static IReadOnlyList<ForecastValue> All { get; } = [TemperatureMax, TemperatureMin, RainProbability, RainAmount, GustMax];

    /// <summary>All names in answers, in their order there.</summary>
    public static IReadOnlyList<string> Fields { get; } = [ConditionField, .. All.Select(v => v.Field)];

    /// <summary>The conditions as the database has them.</summary>
    public static IReadOnlyList<string> Conditions { get; } =
        [.. Enum.GetNames<Condition>().Select(System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName)];

    public static Condition ConditionOf(string key) => (Condition)Conditions.Index().First(c => c.Item == key).Index;
}
