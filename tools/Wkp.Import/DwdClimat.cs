using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Wkp.Import;

/// <summary>Monthly values of stations all over the world, with one file for each quantity, station and period.</summary>
internal sealed partial class DwdClimat(Web web, Years years)
{
    public const string Key = "dwd-climat";

    private const string Root = "https://opendata.dwd.de/climate_environment/CDC";
    private const string Values = Root + "/observations_global/CLIMAT/monthly/qc";
    private const int Parallel = 8;

    /// <summary>Whatever is below stands for a missing value.</summary>
    private const float Missing = -90;

    /// <summary>The folder of each quantity, and how a value of a month with so many days becomes one of the store.</summary>
    private static readonly (string Quantity, string Folder, Func<float, int, float> Convert)[] Folders =
    [
        (Quantity.TemperatureMax, "air_temperature_mean_of_daily_max", (value, _) => value),
        (Quantity.TemperatureMin, "air_temperature_mean_of_daily_min", (value, _) => value),
        (Quantity.RainAmount, "precipitation_total", (value, _) => value),
        (Quantity.RainDayShare, "precipGE1mm_days", (value, days) => value / days),
        (Quantity.SunshineHours, "sunshine_duration", (value, days) => value / days),
    ];

    public async Task<IReadOnlyList<Station>> Read()
    {
        var stations = Stations(Encoding.Latin1.GetString(await web.Bytes($"{Root}/help/stations_list_CLIMAT_data.txt")));
        var found = new ConcurrentDictionary<string, ConcurrentBag<Typical>>();
        foreach (var (quantity, folder, convert) in Folders)
        {
            var historical = Files(Encoding.UTF8.GetString(await web.Bytes($"{Values}/{folder}/historical/")));
            var recent = Files(Encoding.UTF8.GetString(await web.Bytes($"{Values}/{folder}/recent/")));
            await System.Threading.Tasks.Parallel.ForEachAsync(
                historical.Keys.Union(recent.Keys).Where(stations.ContainsKey), new ParallelOptions { MaxDegreeOfParallelism = Parallel }, async (station, _) =>
                {
                    var series = new Series(years);
                    // The recent file comes last: it knows better where both have a value.
                    foreach (var file in new[] { ("historical", historical.GetValueOrDefault(station)), ("recent", recent.GetValueOrDefault(station)) })
                    {
                        if (file is (var part, { } name))
                        {
                            Fill(series, Encoding.Latin1.GetString(await web.Bytes($"{Values}/{folder}/{part}/{name}")), convert);
                        }
                    }

                    if (series.Average(quantity) is { } typical)
                    {
                        found.GetOrAdd(station, _ => []).Add(typical);
                    }
                });
            Console.WriteLine($"  {quantity}: {historical.Count} stations");
        }

        return [.. found.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => stations[f.Key] with { Typical = [.. f.Value] })];
    }

    /// <summary>Those that have a position, by their identifier.</summary>
    internal static Dictionary<string, Station> Stations(string list)
    {
        var stations = new Dictionary<string, Station>();
        foreach (var line in list.Split('\n').Skip(1))
        {
            var fields = line.Split(';', StringSplitOptions.TrimEntries);
            if (fields.Length > 4 && Number(fields[2]) is { } lat && Number(fields[3]) is { } lon)
            {
                stations[fields[0]] = new(fields[0], fields[1].Length > 0 ? fields[1] : null, lat, lon, Number(fields[4]) is { } metres and > -900 ? metres : null, []);
            }
        }

        return stations;
    }

    /// <summary>The newest file of each station, such as <c>01001_195101_201712.txt</c> or <c>01001.txt</c>.</summary>
    internal static Dictionary<string, string> Files(string page) => FileName().Matches(page)
        .GroupBy(m => m.Groups["station"].Value)
        .ToDictionary(g => g.Key, g => g.MaxBy(m => m.Groups["until"].Value, StringComparer.Ordinal)!.Groups["file"].Value);

    /// <param name="table">A line for each year: the year and twelve values, of which any may be empty.</param>
    internal static void Fill(Series series, string table, Func<float, int, float> convert)
    {
        foreach (var line in table.Split('\n'))
        {
            var fields = line.Split(';', StringSplitOptions.TrimEntries);
            if (!int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var year) || year is < 1 or > 9999)
            {
                continue;
            }

            for (var month = 1; month <= 12 && month < fields.Length; month++)
            {
                if (Number(fields[month]) is { } value and > Missing)
                {
                    series.Set(year, month, convert(value, DateTime.DaysInMonth(year, month)));
                }
            }
        }
    }

    private static float? Number(string text) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    [GeneratedRegex("""href="(?<file>(?<station>\d+)(_\d+_(?<until>\d+))?\.txt)""")]
    private static partial Regex FileName();
}
