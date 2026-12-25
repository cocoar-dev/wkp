using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Wkp.Import;

/// <summary>What a station measured on the days of a year. The first element is for 1 January.</summary>
/// <param name="Values">The maximum and the minimum temperature and the rain in tenths, and the depth of the snow in centimetres.</param>
internal sealed record DaysOfYear(string Station, int Year, short[][] Values)
{
    /// <summary>A day without a value. All years are in memory at once, and a number that can be null takes twice the room.</summary>
    public const short Unknown = short.MinValue;
}

/// <summary>The single days of the last years, from the same files as <see cref="GhcnDaily"/>.</summary>
/// <param name="today">There are no values of days that have not come.</param>
internal sealed class GhcnDays(Web web, DateOnly today)
{
    public const string Key = "ghcn-days";

    /// <summary>Complete ones. The running year comes on top.</summary>
    private const int Years = 10;

    private const int Snow = 3;
    private const int Minimum = 1;

    /// <summary>Tenths of a degree. Snow does not lie through many nights that are warmer.</summary>
    private const int WarmNight = 50;

    /// <summary>What is missing, and the last two years: stations deliver late, and the source corrects values.</summary>
    public static IReadOnlyList<int> Wanted(int running, IReadOnlySet<int> known) =>
        [.. Enumerable.Range(running - Years, Years + 1).Where(year => year >= running - 1 || !known.Contains(year))];

    public async Task<(IReadOnlyList<Station> Stations, IReadOnlyList<DaysOfYear> Days)> Read(IReadOnlyList<int> years)
    {
        var stations = GhcnDaily.Stations(Encoding.UTF8.GetString(await web.Bytes($"{GhcnDaily.Root}/ghcnd-stations.txt")));
        var days = new List<DaysOfYear>();
        await Parallel.ForEachAsync(years, new ParallelOptions { MaxDegreeOfParallelism = GhcnDaily.Parallel }, async (year, _) =>
        {
            var found = await web.Read($"{GhcnDaily.Root}/csv.gz/by_year/{year}.csv.gz", async stream =>
            {
                using var text = new StreamReader(new GZipStream(stream, CompressionMode.Decompress), Encoding.ASCII, false, 1 << 16);
                return await Task.Run(() => ReadYear(text, year, today));
            });
            lock (days)
            {
                days.AddRange(found.Where(d => stations.ContainsKey(d.Station)));
            }

            Console.WriteLine($"  {year}: {found.Count} stations");
        });
        var usable = days.GroupBy(d => d.Station).SelectMany(WithoutWarmSnow).Where(d => d.Values.Any(v => v.Length > 0))
            .OrderBy(d => d.Station, StringComparer.Ordinal).ThenBy(d => d.Year).ToList();
        return ([.. usable.Select(d => d.Station).Distinct().Select(id => stations[id])], usable);
    }

    /// <summary>The lines are described at <see cref="GhcnDaily.ReadYear"/>.</summary>
    internal static List<DaysOfYear> ReadYear(TextReader text, int year, DateOnly today)
    {
        var stations = new Dictionary<string, short[][]>();
        var lookup = stations.GetAlternateLookup<ReadOnlySpan<char>>();
        var last = Math.Min(new DateOnly(year, 12, 31).DayNumber, today.DayNumber) - new DateOnly(year, 1, 1).DayNumber;
        Span<Range> fields = stackalloc Range[7];
        while (text.ReadLine() is { } line)
        {
            var span = line.AsSpan();
            if (span.Split(fields, ',') < 7)
            {
                continue;
            }

            var element = span[fields[2]] switch { "TMAX" => 0, "TMIN" => Minimum, "PRCP" => 2, "SNWD" => Snow, _ => -1 };
            if (element < 0 || !span[fields[5]].Trim().IsEmpty
                || !DateOnly.TryParseExact(span[fields[1]], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) || day.Year != year
                || day.DayOfYear - 1 > last || !int.TryParse(span[fields[3]], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
            {
                continue;
            }

            if (element == Snow)
            {
                // Millimetres. Whatever lies is not nothing.
                value = value > 0 ? Math.Max(1, (int)Math.Round(value / 10.0, MidpointRounding.AwayFromZero)) : value;
            }

            if (value is <= DaysOfYear.Unknown or > short.MaxValue)
            {
                continue;
            }

            if (!lookup.TryGetValue(span[fields[0]], out var values))
            {
                lookup[span[fields[0]]] = values = [Empty(), Empty(), Empty(), Empty()];
            }

            values[element][day.DayOfYear - 1] = (short)value;
        }

        return [.. stations.Select(s => new DaysOfYear(s.Key, year, [.. s.Value.Select(UntilLast)]))];
    }

    /// <summary>A station that reports snow mostly after warm nights means something else by it.</summary>
    internal static IEnumerable<DaysOfYear> WithoutWarmSnow(IEnumerable<DaysOfYear> station)
    {
        var years = station.ToList();
        var nights = years.SelectMany(y => y.Values[Minimum].Where((night, day) => night != DaysOfYear.Unknown && y.Values[Snow].ElementAtOrDefault(day) > 0)).ToList();
        return nights.Count(night => night > WarmNight) * 2 > nights.Count ? years.Select(y => y with { Values = [.. y.Values.Take(Snow), []] }) : years;
    }

    private static short[] Empty() => [.. Enumerable.Repeat(DaysOfYear.Unknown, 366)];

    private static short[] UntilLast(short[] values) => values[..(Array.FindLastIndex(values, v => v != DaysOfYear.Unknown) + 1)];
}
