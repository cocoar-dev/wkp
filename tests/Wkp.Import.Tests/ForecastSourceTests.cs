using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Wkp.Import.Tests;

/// <summary>From the files of the sources to days, with invented values.</summary>
public sealed class ForecastSourceTests
{
    private const string Folder = "/weather/local_forecasts/mos/MOSMIX_L/all_stations/kml/";
    private static readonly DateTimeOffset Issued = new(2026, 7, 1, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Days_are_those_of_the_place()
    {
        var all = new Window(new(2026, 1, 1), new(2027, 1, 1));
        var vienna = new LocalDays("Europe/Vienna", new(2026, 10, 24, 23, 0, 0), 2);
        Assert.Equal((new(2026, 10, 25), 25, 24), (vienna.First, vienna.Overlap(0, all), vienna.Overlap(1, all)));
        // The clocks skip midnight.
        var santiago = new LocalDays("America/Santiago", new(2026, 9, 5, 12, 0, 0), 3);
        Assert.Equal([24, 23, 24], Enumerable.Range(0, 3).Select(d => santiago.Overlap(d, all)));
        Assert.Equal(new(2026, 7, 2), new LocalDays("Pacific/Auckland", new(2026, 7, 1, 12, 0, 0), 1).First);
    }

    [Fact]
    public async Task Mosmix_becomes_days()
    {
        var times = Enumerable.Range(1, 240).Select(h => Issued.UtcDateTime.AddHours(h)).ToList();
        var secondWeek = new DateTime(2026, 7, 6, 22, 0, 0);
        string Element(string name, Func<DateTime, double?> value) =>
            $"""<dwd:Forecast dwd:elementName="{name}"><dwd:value>  {string.Join("   ", times.Select(t => value(t)?.ToString("0.00", CultureInfo.InvariantCulture) ?? "-"))} </dwd:value></dwd:Forecast>""";
        string Place(string id, string coordinates, params string[] elements) => $"""
            <kml:Placemark><kml:name>{id}</kml:name><kml:description>TOWN {id}</kml:description><kml:ExtendedData>{string.Concat(elements)}</kml:ExtendedData>
            <kml:Point><kml:coordinates>{coordinates}</kml:coordinates></kml:Point></kml:Placemark>
            """;
        var kml = $"""
            <?xml version="1.0" encoding="ISO-8859-1"?>
            <kml:kml xmlns:dwd="https://opendata.dwd.de/weather/lib/pointforecast_dwd_extension_V1_0.xsd" xmlns:kml="http://www.opengis.net/kml/2.2"><kml:Document>
            <kml:ExtendedData><dwd:ProductDefinition><dwd:ForecastTimeSteps>{string.Concat(times.Select(t => $"<dwd:TimeStep>{t:yyyy-MM-ddTHH:mm:ss}.000Z</dwd:TimeStep>"))}</dwd:ForecastTimeSteps></dwd:ProductDefinition></kml:ExtendedData>
            {Place("A", "16.25,48.5,201.0",
                Element("TTT", t => 283.15 + t.Hour),
                // Half days: the one of the day belongs to it, and the one of the night to two days.
                Element("TX", t => t.Hour == 18 ? 313.15 : null),
                Element("TN", t => t.Hour == 6 ? 200 : null),
                Element("RR1c", t => t <= secondWeek ? 0.1 : null),
                Element("RR3c", t => t.Hour % 3 == 0 ? 0.5 : null),
                Element("Rd10", t => t.Hour switch { 6 => 90, 18 => 40, _ => null }),
                Element("FX1", t => t is { Day: 3, Hour: 12 } ? 20 : 10),
                Element("ww", t => t is { Day: 2, Hour: 8 or 9 or 10 } ? 61 : t is { Day: 3, Hour: 1 } ? 95 : 2),
                Element("Neff", t => t.Day == 4 ? 100 : 10),
                Element("PPPP", _ => 101300))}
            {Place("B", "16.25,48.5,201.0", Element("TTT", _ => null))}
            </kml:Document></kml:kml>
            """;
        var files = new Dictionary<string, byte[]>
        {
            [Folder] = Encoding.ASCII.GetBytes("""<a href="MOSMIX_L_2026063021.kmz">x</a><a href="MOSMIX_L_2026070103.kmz">x</a><a href="MOSMIX_L_LATEST.kmz">x</a>"""),
            [$"{Folder}MOSMIX_L_2026070103.kmz"] = Zip(kml),
        };
        using var web = new Web(new Files(files));
        var source = new DwdMosmix(web);
        Assert.Equal(Issued, await source.Newest());
        var point = Assert.Single(await source.Read(Issued));
        Assert.Equal(("A", "TOWN A", 48.5, 16.25, 201f, new DateOnly(2026, 7, 1)), (point.Id, point.Name, point.Lat, point.Lon, point.Elevation, point.FirstDay));

        // The first day has begun, so nobody knows its minimum or all of its rain. The last one ends too early for everything.
        Assert.Equal([null, .. Repeat(10, 9), null], Rounded(point.TemperatureMin));
        Assert.Equal([.. Repeat(40, 10), null], Rounded(point.TemperatureMax));
        Assert.Equal([null, .. Repeat(2.4, 5), .. Repeat(4, 4), null], Rounded(point.RainAmount));
        Assert.Equal([null, 10, 20, .. Repeat(10, 7), null], Rounded(point.GustMax));
        Assert.Equal(Repeat(0.4, 9), Rounded(point.RainProbability)[1..10]);
        // The thunderstorm of the third is in the night.
        Assert.Equal(["clear", "rain", "clear", "cloudy", "clear"], point.Condition[..5]);
    }

    [Theory]
    [InlineData("thunderstorm", 100, 1, 95, 61, 61, 61)]
    [InlineData("rain", 100, 1, 61, 80, 51, 1)]
    [InlineData("snow", 100, 71, 73, 85, 61)]
    [InlineData("sleet", 100, 61, 61, 71)]
    [InlineData("sleet", 100, 68, 69, 61, 61)]
    [InlineData("fog", 100, 45, 45, 1, 1)]
    [InlineData("cloudy", 80, 61, 61, 1)]
    [InlineData("partly_cloudy", 50, 1)]
    [InlineData("clear", 10, 1)]
    public void Codes_of_the_hours_become_the_weather_of_the_day(string expected, float cover, params int[] codes) => Assert.Equal(expected, DwdMosmix.Of(codes, cover));

    [Fact]
    public async Task Ecmwf_becomes_days()
    {
        var run = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);
        var files = new Dictionary<string, byte[]>();
        foreach (var step in new[] { 0 }.Concat(Enumerable.Range(1, 48).Select(i => i * 3)).Concat(Enumerable.Range(25, 20).Select(i => i * 6)))
        {
            var hours = step > 144 ? 6 : 3;
            Put($"oper/20260701000000-{step}h-oper-fc", step == 0
                ? [("z", "0", 980.665f), ("lsm", "0", 0)]
                :
                [
                    ($"mx2t{hours}", $"{step}", 273.15f + step / 10f), ($"mn2t{hours}", $"{step}", 263.15f + step / 10f), (step is > 90 and <= 144 ? "10fg3" : "10fg", $"{step}", step / 10f),
                    ("tp", $"{step}", step / 10_000f), ("sf", $"{step}", step / 20_000f), ("tcc", $"{step}", 1), ("msl", $"{step}", 100_000),
                ]);
        }

        Put("enfo/20260701000000-240h-enfo-ep", [.. Enumerable.Range(0, 19).Select(i => ("tpg1", $"{i * 12}-{i * 12 + 24}", (float)i)), ("tpg5", "0-24", 99f)]);
        Put("enfo/20260701000000-360h-enfo-ep", [.. Enumerable.Range(19, 10).Select(i => ("tpg1", $"{i * 12}-{i * 12 + 24}", (float)i))]);
        using var web = new Web(new Files(files));
        var source = new EcmwfOpenData(web, new Clock(new(2026, 7, 1, 13, 0, 0, TimeSpan.Zero)));
        // The run of 12 o'clock is not there yet.
        Assert.Equal(run, await source.Newest());
        var points = await source.Read(run);
        var vienna = points.Single(p => p is { Lat: 48, Lon: 16 });
        Assert.Equal(("48.00,16.00", "grid_cell", 100, new DateOnly(2026, 7, 1)), (vienna.Id, vienna.Kind, MathF.Round(vienna.Elevation!.Value), vienna.FirstDay));
        // The day ends at 22 o'clock UTC, so the last step of the first one is 21.
        Assert.Equal([2.1, 4.5, 6.9], Rounded(vienna.TemperatureMax)[..3]);
        Assert.Equal([-9.7, -7.6], Rounded(vienna.TemperatureMin)[..2]);
        Assert.Equal([2.1, 4.5], Rounded(vienna.GustMax)[..2]);
        // Six hours apart from the seventh day on, so that one takes three hours more.
        Assert.Equal([2.1, .. Repeat(2.4, 5), 2.7, .. Repeat(2.4, 4)], Rounded(vienna.RainAmount));
        Assert.Equal(["0", "0.02", "0.04"], vienna.RainProbability[..3].Select(p => p?.ToString("0.##", CultureInfo.InvariantCulture)));
        Assert.All(vienna.Condition, c => Assert.Equal("sleet", c));
        Assert.All(vienna.TemperatureMax, v => Assert.NotNull(v));
        // Here the first day is almost over, and ten more follow.
        var auckland = points.Single(p => p is { Lat: -37, Lon: 175 });
        Assert.Equal(new(2026, 7, 1), auckland.FirstDay);
        Assert.Null(auckland.TemperatureMin[0]);
        Assert.All(auckland.TemperatureMin[1..], v => Assert.NotNull(v));

        // A server that sends whole files would give wrong values.
        using var whole = new Web(new Files(files) { KnowsRanges = false });
        await Assert.ThrowsAsync<InvalidDataException>(() => new EcmwfOpenData(whole, TimeProvider.System).Read(run));

        void Put(string name, params (string Param, string Step, float Value)[] fields)
        {
            var index = new StringBuilder();
            using var data = new MemoryStream();
            foreach (var (param, step, value) in fields)
            {
                var message = Packer.Constant(value);
                index.Append(CultureInfo.InvariantCulture, $$"""{"param": "{{param}}", "levtype": "sfc", "step": "{{step}}", "_offset": {{data.Length}}, "_length": {{message.Length}}}""").Append('\n');
                data.Write(message);
            }

            files[$"/ecmwf-open-data/20260701/00z/ifs/0p25/{name}.index"] = Encoding.UTF8.GetBytes(index.ToString());
            files[$"/ecmwf-open-data/20260701/00z/ifs/0p25/{name}.grib2"] = data.ToArray();
        }
    }

    [Fact]
    public void Every_place_has_a_cell_nearby()
    {
        var land = new float[Grib.Rows * Grib.Columns];
        const int Island = 201 * Grib.Columns + 301;
        land[Island] = 1;
        var cells = EcmwfOpenData.Cells(land).ToHashSet();
        Assert.Superset(new HashSet<int> { Island, Island - 1, Island + 1, Island - Grib.Columns, Island + Grib.Columns }, cells);
        Assert.DoesNotContain(203 * Grib.Columns + 301, cells);
        Assert.DoesNotContain(cells, c => c / Grib.Columns > 600);
    }

    private static IEnumerable<double?> Repeat(double value, int count) => Enumerable.Repeat((double?)value, count);

    private static double?[] Rounded(float?[] values) => [.. values.Select(v => v is { } known ? Math.Round((double)known, 1) : (double?)null)];

    private static byte[] Zip(string text)
    {
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
        {
            using var entry = zip.CreateEntry("forecast.kml").Open();
            entry.Write(Encoding.Latin1.GetBytes(text));
        }

        return file.ToArray();
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
