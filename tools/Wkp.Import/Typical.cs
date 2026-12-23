namespace Wkp.Import;

/// <summary>The keys of the store for what is typical.</summary>
internal static class Quantity
{
    public const string TemperatureMax = "temperature_max";
    public const string TemperatureMin = "temperature_min";
    public const string RainDayShare = "rain_day_share";
    public const string RainAmount = "rain_amount";
    public const string SunshineHours = "sunshine_hours";
}

/// <summary>The years that count: the last ten that are complete, or older ones where these have gaps.</summary>
internal sealed record Years(int Last)
{
    /// <summary>What is older says little about the climate of today.</summary>
    public int First => 1991;

    public int FirstRecent => Last - 9;
    public int Count => Last - First + 1;
}

/// <summary>What is typical at a station, from January to December.</summary>
/// <param name="Count">How many years the month with the fewest of them has.</param>
internal sealed record Typical(string Quantity, float[] Months, int FromYear, int UntilYear, int Count);

internal sealed record Station(string Id, string? Name, double Lat, double Lon, float? Elevation, IReadOnlyList<Typical> Typical);

/// <summary>The values of the single months of one quantity at one station.</summary>
internal sealed class Series(Years years)
{
    private const int MinRecentYears = 8;
    private const int MinOlderYears = 10;

    private readonly float[] _values = Enumerable.Repeat(float.NaN, years.Count * 12).ToArray();

    /// <param name="month">1 to 12.</param>
    public void Set(int year, int month, float value)
    {
        if (year >= years.First && year <= years.Last)
        {
            _values[(year - years.First) * 12 + month - 1] = value;
        }
    }

    /// <returns>Null when there are too few years to say what is typical.</returns>
    public Typical? Average(string quantity) =>
        Average(quantity, years.FirstRecent, MinRecentYears) ?? Average(quantity, years.First, MinOlderYears);

    private Typical? Average(string quantity, int from, int minimum)
    {
        var (sums, counts) = (new double[12], new int[12]);
        var (first, last) = (int.MaxValue, 0);
        for (var year = from; year <= years.Last; year++)
        {
            for (var month = 0; month < 12; month++)
            {
                var value = _values[(year - years.First) * 12 + month];
                if (!float.IsNaN(value))
                {
                    sums[month] += value;
                    counts[month]++;
                    (first, last) = (Math.Min(first, year), Math.Max(last, year));
                }
            }
        }

        if (counts.Min() < minimum)
        {
            return null;
        }

        // The recent years are a fixed period, whatever gaps they have. Of the older ones only those with values count.
        var isRecent = from == years.FirstRecent;
        return new(quantity, [.. sums.Zip(counts, (sum, count) => (float)(sum / count))], isRecent ? from : first, isRecent ? years.Last : last, counts.Min());
    }
}
