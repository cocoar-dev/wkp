using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Wkp.Import;

/// <summary>Daily values of stations all over the world, with one file for each year.</summary>
internal sealed class GhcnDaily(Web web, Years years)
{
    public const string Key = "ghcn-daily";

    private const string Root = "https://noaa-ghcn-pds.s3.amazonaws.com";
    private const int Parallel = 4;

    /// <summary>A month counts when so much of its days have a value.</summary>
    private const double MinShareOfDays = 0.9;

    /// <summary>A day with rain has at least 1 mm. The values are tenths of it.</summary>
    private const int RainDay = 10;

    private static readonly string[] Quantities = [Quantity.TemperatureMax, Quantity.TemperatureMin, Quantity.SunshineHours, Quantity.RainAmount, Quantity.RainDayShare];

    public async Task<IReadOnlyList<Station>> Read()
    {
        var stations = Stations(Encoding.UTF8.GetString(await web.Bytes($"{Root}/ghcnd-stations.txt")));
        var series = new Dictionary<string, Series?[]>();
        await System.Threading.Tasks.Parallel.ForEachAsync(
            Enumerable.Range(years.First, years.Count), new ParallelOptions { MaxDegreeOfParallelism = Parallel }, async (year, _) =>
            {
                var found = await web.Read($"{Root}/csv.gz/by_year/{year}.csv.gz", async stream =>
                {
                    using var text = new StreamReader(new GZipStream(stream, CompressionMode.Decompress), Encoding.ASCII, false, 1 << 16);
                    return await Task.Run(() => ReadYear(text, year));
                });
                lock (series)
                {
                    foreach (var (station, sums) in found)
                    {
                        if (!series.TryGetValue(station, out var own))
                        {
                            series[station] = own = new Series?[Quantities.Length];
                        }

                        sums.Fill(own, year, years);
                    }
                }

                Console.WriteLine($"  {year}: {found.Count} stations");
            });

        return [.. series.Where(s => stations.ContainsKey(s.Key)).OrderBy(s => s.Key, StringComparer.Ordinal)
            .Select(s => stations[s.Key] with { Typical = [.. s.Value.Select((one, i) => one?.Average(Quantities[i])).OfType<Typical>()] })
            .Where(s => s.Typical.Count > 0)];
    }

    /// <summary>Columns of a fixed width: identifier, latitude, longitude, elevation, state and name.</summary>
    internal static Dictionary<string, Station> Stations(string list)
    {
        var stations = new Dictionary<string, Station>();
        foreach (var line in list.Split('\n').Where(l => l.Length > 41))
        {
            var elevation = float.Parse(line.AsSpan(31, 6), CultureInfo.InvariantCulture);
            var name = line[41..Math.Min(line.Length, 71)].Trim();
            stations[line[..11]] = new(
                line[..11], name.Length > 0 ? name : null, double.Parse(line.AsSpan(12, 8), CultureInfo.InvariantCulture),
                double.Parse(line.AsSpan(21, 9), CultureInfo.InvariantCulture), elevation > -900 ? elevation : null, []);
        }

        return stations;
    }

    /// <summary>
    /// Lines such as <c>US1MNDK0233,20250101,PRCP,0,T,,N,0700</c>: station, day, element, value, how it was measured, why it failed
    /// a check, and more. What failed a check does not count.
    /// </summary>
    internal static Dictionary<string, YearOfStation> ReadYear(TextReader text, int year)
    {
        var stations = new Dictionary<string, YearOfStation>();
        var lookup = stations.GetAlternateLookup<ReadOnlySpan<char>>();
        Span<Range> fields = stackalloc Range[7];
        while (text.ReadLine() is { } line)
        {
            var span = line.AsSpan();
            if (span.Split(fields, ',') < 7)
            {
                continue;
            }

            var element = span[fields[2]] switch { "TMAX" => 0, "TMIN" => 1, "TSUN" => 2, "PRCP" => 3, _ => -1 };
            var day = span[fields[1]];
            if (element < 0 || !span[fields[5]].Trim().IsEmpty || day.Length != 8
                || !int.TryParse(day[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var of) || of != year
                || !int.TryParse(day[4..6], NumberStyles.None, CultureInfo.InvariantCulture, out var month) || month is < 1 or > 12
                || !int.TryParse(span[fields[3]], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
            {
                continue;
            }

            if (!lookup.TryGetValue(span[fields[0]], out var station))
            {
                lookup[span[fields[0]]] = station = new();
            }

            station.Add(element, month - 1, value);
        }

        return stations;
    }

    /// <summary>The days of one year at one station, added up by month.</summary>
    internal sealed class YearOfStation
    {
        private readonly int[] _sums = new int[4 * 12];
        private readonly byte[] _days = new byte[4 * 12];
        private readonly byte[] _rainDays = new byte[12];

        public void Add(int element, int month, int value)
        {
            _sums[element * 12 + month] += value;
            _days[element * 12 + month]++;
            if (element == 3 && value >= RainDay)
            {
                _rainDays[month]++;
            }
        }

        /// <param name="series">In the order of <see cref="Quantities"/>.</param>
        public void Fill(Series?[] series, int year, Years years)
        {
            for (var element = 0; element < 4; element++)
            {
                for (var month = 0; month < 12; month++)
                {
                    var days = _days[element * 12 + month];
                    var length = DateTime.DaysInMonth(year, month + 1);
                    if (days < MinShareOfDays * length)
                    {
                        continue;
                    }

                    var average = (float)_sums[element * 12 + month] / days;
                    (series[element] ??= new(years)).Set(year, month + 1, element switch
                    {
                        0 or 1 => average / 10,
                        // Minutes of sunshine.
                        2 => average / 60,
                        _ => average / 10 * length,
                    });
                    if (element == 3)
                    {
                        (series[4] ??= new(years)).Set(year, month + 1, (float)_rainDays[month] / days);
                    }
                }
            }
        }
    }
}
