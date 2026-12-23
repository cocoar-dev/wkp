namespace Wkp.Platform.Store;

/// <summary>A value of the typical weather of a month.</summary>
/// <param name="Key">Its name in the database.</param>
/// <param name="Field">Its name in answers.</param>
/// <param name="Min">What is below is no possible value.</param>
/// <param name="Max">What is above is no possible value.</param>
/// <param name="Digits">How many decimals an answer has.</param>
/// <param name="Deviation">A new delivery that is further away from the published one on average is remarkable.</param>
public sealed record Quantity(string Key, string Field, float Min, float Max, int Digits, float Deviation)
{
    public static readonly Quantity TemperatureMax = new("temperature_max", "temperatureMax", -90, 60, 1, 3);
    public static readonly Quantity TemperatureMin = new("temperature_min", "temperatureMin", -95, 50, 1, 3);
    public static readonly Quantity RainDayShare = new("rain_day_share", "rainDayShare", 0, 1, 2, 0.15f);
    public static readonly Quantity RainAmount = new("rain_amount", "rainAmount", 0, 5000, 0, 50);
    public static readonly Quantity SunshineHours = new("sunshine_hours", "sunshineHours", 0, 24, 1, 2);

    public static IReadOnlyList<Quantity> All { get; } = [TemperatureMax, TemperatureMin, RainDayShare, RainAmount, SunshineHours];

    public double Round(double value) => Math.Round(value, Digits);
}
