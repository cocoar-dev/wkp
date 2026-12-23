using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;

namespace Wkp.Import;

/// <summary>Forecasts for about 5,600 places of the world with values for each hour, in one zipped KML file.</summary>
internal sealed partial class DwdMosmix(Web web) : IForecastSource
{
    public const string Key = "dwd-mosmix";

    private const string Folder = "https://opendata.dwd.de/weather/local_forecasts/mos/MOSMIX_L/all_stations/kml";
    private const int Days = 11;
    private const float Zero = 273.15f;
    private const string Kml = "http://www.opengis.net/kml/2.2";

    /// <summary>Hours with rain or snow that make it the weather of the day.</summary>
    private const int WetHours = 3;

    /// <summary>What is used, with the hours that a value is for. The others are for the moment and stand for the hour before.</summary>
    private static readonly Dictionary<string, int> Elements = new()
    {
        ["TTT"] = 1,
        ["TX"] = 12,
        ["TN"] = 12,
        ["RR1c"] = 1,
        ["RR3c"] = 3,
        ["RR6c"] = 6,
        ["Rd10"] = 24,
        ["FX1"] = 1,
        ["FX3"] = 3,
        ["ww"] = 1,
        ["Neff"] = 1,
        ["N"] = 1,
    };

    public async Task<DateTimeOffset> Newest() => Newest(System.Text.Encoding.ASCII.GetString(await web.Bytes($"{Folder}/")));

    internal static DateTimeOffset Newest(string page) => FileName().Matches(page).Select(m => Time(m.Groups["time"].Value)).DefaultIfEmpty().Max() is var time && time != default
        ? time
        : throw new InvalidDataException("The source has no forecast.");

    public Task<IReadOnlyList<ForecastPoint>> Read(DateTimeOffset issued) =>
        web.Read($"{Folder}/MOSMIX_L_{issued:yyyyMMddHH}.kmz", async stream =>
        {
            // The directory of a zip file is at its end.
            using var file = new MemoryStream();
            await stream.CopyToAsync(file);
            using var zip = new ZipArchive(file);
            await using var kml = await zip.Entries.Single().OpenAsync();
            return Read(kml, issued.UtcDateTime);
        });

    internal static IReadOnlyList<ForecastPoint> Read(Stream kml, DateTime issued)
    {
        using var xml = XmlReader.Create(kml, new() { IgnoreWhitespace = true, IgnoreComments = true });
        var times = new List<DateTime>();
        var points = new List<ForecastPoint>();
        var zones = new Dictionary<string, Zone>();
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            if (xml.LocalName == "TimeStep")
            {
                times.Add(DateTime.Parse(xml.ReadString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal));
            }
            else if (xml.LocalName == "Placemark" && xml.NamespaceURI == Kml)
            {
                using var place = xml.ReadSubtree();
                if (Place(place, times, issued, zones) is { IsEmpty: false } point)
                {
                    points.Add(point);
                }
            }
        }

        return points;
    }

    private static ForecastPoint? Place(XmlReader xml, List<DateTime> times, DateTime issued, Dictionary<string, Zone> zones)
    {
        var (id, name, position) = ("", (string?)null, Array.Empty<string>());
        var values = new Dictionary<string, float?[]>();
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            switch (xml.LocalName)
            {
                case "name":
                    id = xml.ReadString();
                    break;
                case "description":
                    name = xml.ReadString();
                    break;
                case "coordinates":
                    position = xml.ReadString().Split(',');
                    break;
                case "Forecast" when Element(xml) is { } element && Elements.ContainsKey(element):
                    xml.ReadToDescendant("value", xml.NamespaceURI);
                    values[element] = Values(xml.ReadString(), times.Count);
                    break;
            }
        }

        if (position.Length < 3)
        {
            return null;
        }

        var (lon, lat, elevation) = (Number(position[0]), Number(position[1]), (float)Number(position[2]));
        var key = LocalDays.ZoneOf(lat, lon);
        if (!zones.TryGetValue(key, out var zone))
        {
            zones[key] = zone = new(new(key, issued, Days), times);
        }

        return zone.Point(id, string.IsNullOrEmpty(name) ? null : name, lat, lon, elevation, element => values.GetValueOrDefault(element));
    }

    private static string? Element(XmlReader xml)
    {
        while (xml.MoveToNextAttribute())
        {
            if (xml.LocalName == "elementName")
            {
                var element = xml.Value;
                xml.MoveToElement();
                return element;
            }
        }

        return null;
    }

    private static float?[] Values(string text, int count)
    {
        var values = new float?[count];
        var i = 0;
        foreach (var part in text.AsSpan().SplitAny(" \n\r\t"))
        {
            var one = text.AsSpan()[part];
            if (one.IsEmpty)
            {
                continue;
            }

            if (i == count)
            {
                throw new InvalidDataException("A place has more values than there are times.");
            }

            values[i++] = one is "-" ? null : float.Parse(one, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        return i == count ? values : throw new InvalidDataException("A place has fewer values than there are times.");
    }

    private static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static DateTimeOffset Time(string text) => DateTimeOffset.ParseExact(text, "yyyyMMddHH", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    [GeneratedRegex("""href="MOSMIX_L_(?<time>\d{10})\.kmz""")]
    private static partial Regex FileName();

    /// <summary>All places of a time zone have the same days.</summary>
    private sealed class Zone(LocalDays days, List<DateTime> times)
    {
        private readonly Dictionary<(int, Needs), DayPlan> _plans = [];
        private readonly int[] _probability = days.Best(Windows(times, Elements["Rd10"]));

        public ForecastPoint Point(string id, string? name, double lat, double lon, float elevation, Func<string, float?[]?> values) => new(
            id, "forecast_place", name, lat, lon, elevation, days.First,
            Conditions(values("ww"), values("Neff") ?? values("N")),
            Extreme(values("TTT"), values("TX"), Needs.Afternoon, Math.Max),
            Extreme(values("TTT"), values("TN"), Needs.Day, Math.Min),
            [.. _probability.Select((i, day) => i < 0 ? null : Probability(values("Rd10"), day, i))],
            First(["RR1c", "RR3c", "RR6c"], values, (a, b) => a + b),
            First(["FX1", "FX3"], values, Math.Max));

        private static List<Window> Windows(List<DateTime> times, int hours) => [.. times.Select(t => new Window(t.AddHours(-hours), t))];

        /// <summary>Places have this value at different hours, so the best window of all may be empty.</summary>
        private float? Probability(float?[]? values, int day, int best)
        {
            if (values is null)
            {
                return null;
            }

            for (var distance = 0; distance < 24; distance++)
            {
                foreach (var i in new[] { best - distance, best + distance })
                {
                    if (i >= 0 && i < values.Length && values[i] is { } percent && days.Overlap(day, new(times[i].AddHours(-24), times[i])) >= LocalDays.MostOfADay)
                    {
                        return percent / 100;
                    }
                }
            }

            return null;
        }

        private DayPlan Plan(int hours, Needs needs) =>
            _plans.TryGetValue((hours, needs), out var plan) ? plan : _plans[(hours, needs)] = days.Plan(Windows(times, hours), needs);

        /// <summary>From the values of each hour. The extremes of half a day know what is between two hours, where the half is within the day.</summary>
        private float?[] Extreme(float?[]? hourly, float?[]? halves, Needs needs, Func<float, float, float> extreme)
        {
            if (hourly is null)
            {
                return new float?[days.Count];
            }

            var result = Plan(1, needs).Fold(hourly, extreme);
            for (var i = 0; halves is not null && i < halves.Length; i++)
            {
                for (var day = 0; halves[i] is { } half && day < days.Count; day++)
                {
                    if (result[day] is { } known && days.Contains(day, new(times[i].AddHours(-12), times[i])))
                    {
                        result[day] = extreme(known, half);
                    }
                }
            }

            return [.. result.Select(kelvin => kelvin - Zero)];
        }

        /// <summary>For each day the finest element that knows enough of it.</summary>
        private float?[] First(string[] elements, Func<string, float?[]?> values, Func<float, float, float> together)
        {
            var result = new float?[days.Count];
            foreach (var element in elements)
            {
                if (values(element) is { } known)
                {
                    var more = Plan(Elements[element], Needs.Day).Fold(known, together);
                    result = [.. result.Zip(more, (a, b) => a ?? b)];
                }
            }

            return result;
        }

        private string?[] Conditions(float?[]? codes, float?[]? cover)
        {
            if (codes is null || cover is null)
            {
                return new string?[days.Count];
            }

            var plan = Plan(1, Needs.Daytime);
            var enough = plan.Enough(i => codes[i] is not null && cover[i] is not null);
            var hours = Enumerable.Range(0, codes.Length).Where(i => plan.DayOf[i] >= 0 && codes[i] is not null && cover[i] is not null).ToLookup(i => plan.DayOf[i]);
            return [.. enough.Select((known, day) => known ? Of([.. hours[day].Select(i => (int)codes[i]!)], hours[day].Average(i => cover[i]!.Value)) : null)];
        }
    }

    /// <param name="codes">The weather of the hours of a day, in the codes of the WMO for the present weather (table 4677).</param>
    /// <param name="cover">Percent of the sky.</param>
    internal static string Of(int[] codes, float cover)
    {
        if (codes.Any(c => c is >= 95 and <= 99))
        {
            return Condition.Thunderstorm;
        }

        var sleet = codes.Count(c => c is 56 or 57 or 66 or 67 or 68 or 69 or 83 or 84);
        var snow = codes.Count(c => c is (>= 70 and <= 79) or 85 or 86);
        var wet = codes.Count(c => c is >= 50 and <= 94);
        return wet >= WetHours ? sleet * 2 >= wet || (snow > 0 && snow < wet - snow && snow * 3 >= wet) ? Condition.Sleet : snow * 2 >= wet ? Condition.Snow : Condition.Rain
            : codes.Count(c => c is >= 40 and <= 49) * 2 >= codes.Length ? Condition.Fog
            : Condition.Of(cover / 100);
    }
}
