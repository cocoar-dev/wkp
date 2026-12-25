namespace Wkp.Platform.Store;

/// <summary>Something that stations measure on each day. The store has it as whole numbers.</summary>
/// <param name="Key">Its name in the database.</param>
/// <param name="Field">Its name in answers.</param>
/// <param name="Parts">How many of the numbers in the store make one degree, millimetre or centimetre.</param>
/// <param name="Min">In numbers of the store. What is below is no possible value.</param>
/// <param name="Max">What is above is no possible value.</param>
/// <param name="Deviation">What was measured on a day does not change. A delivery that is further away on average is remarkable.</param>
public sealed record DayQuantity(string Key, string Field, int Parts, short Min, short Max, short Deviation)
{
    public static readonly DayQuantity TemperatureMax = new("temperature_max", "temperatureMax", 10, -900, 600, 10);
    public static readonly DayQuantity TemperatureMin = new("temperature_min", "temperatureMin", 10, -950, 500, 10);
    public static readonly DayQuantity RainAmount = new("rain_amount", "rainAmount", 10, 0, 20_000, 20);
    public static readonly DayQuantity SnowDepth = new("snow_depth", "snowDepth", 1, 0, 2_000, 5);

    public static IReadOnlyList<DayQuantity> All { get; } = [TemperatureMax, TemperatureMin, RainAmount, SnowDepth];
}
