using System.IO.Compression;
using System.Net;
using System.Text;

namespace Wkp.Import.Tests;

/// <summary>The formats of the sources, with invented values.</summary>
public sealed class SourceFormatTests
{
    private static readonly Years Years = new(2025);

    [Fact]
    public async Task Dwd_becomes_typical_months()
    {
        const string Values = "/climate_environment/CDC/observations_global/CLIMAT/monthly/qc";
        var files = new Dictionary<string, byte[]>
        {
            ["/climate_environment/CDC/help/stations_list_CLIMAT_data.txt"] = Encoding.Latin1.GetBytes(
                "WMO-Station ID; StationName; Latitude; Longitude; Height; Country\n01001; Ä-Dorf ; 48.5; 16.25; 201; X\n01002; Nowhere; ; ; ; X\n01003; Flat; 1; 2; ; X\n"),
        };
        foreach (var folder in new[] { "air_temperature_mean_of_daily_max", "air_temperature_mean_of_daily_min", "precipitation_total", "precipGE1mm_days", "sunshine_duration" })
        {
            files[$"{Values}/{folder}/historical/"] = Encoding.UTF8.GetBytes(folder == "air_temperature_mean_of_daily_min"
                ? ""
                : """<a href="01001_195101_201712.txt">x</a><a href="01001_195101_202412.txt">x</a><a href="01002_195101_202412.txt">x</a>""");
            files[$"{Values}/{folder}/recent/"] = Encoding.UTF8.GetBytes(folder == "air_temperature_mean_of_daily_min" ? "" : """<a href="01001.txt">x</a>""");
            files[$"{Values}/{folder}/historical/01001_195101_202412.txt"] = Table(Enumerable.Range(2016, 9), "31");
            // Knows better about 2024 and has 2025 as well.
            files[$"{Values}/{folder}/recent/01001.txt"] = Table([2024, 2025], "62");
        }

        using var web = new Web(new Files(files));
        var station = Assert.Single(await new DwdClimat(web, Years).Read());
        Assert.Equal(("01001", "Ä-Dorf", 48.5, 16.25, 201f), (station.Id, station.Name, station.Lat, station.Lon, station.Elevation));
        var typical = station.Typical.ToDictionary(t => t.Quantity);
        Assert.Equal([Quantity.RainAmount, Quantity.RainDayShare, Quantity.SunshineHours, Quantity.TemperatureMax], typical.Keys.Order(StringComparer.Ordinal));
        // Eight years with 31 and two with 62, and January has 31 days.
        Assert.Equal(37.2f, typical[Quantity.TemperatureMax].Months[0], 0.001f);
        Assert.Equal(37.2f, typical[Quantity.RainAmount].Months[0], 0.001f);
        Assert.Equal(1.2f, typical[Quantity.SunshineHours].Months[0], 0.001f);
        Assert.Equal(1.2f, typical[Quantity.RainDayShare].Months[0], 0.001f);
        Assert.Equal((2016, 2025, 10), (typical[Quantity.TemperatureMax].FromYear, typical[Quantity.TemperatureMax].UntilYear, typical[Quantity.TemperatureMax].Count));

        static byte[] Table(IEnumerable<int> years, string value) => Encoding.Latin1.GetBytes(
            "Jahr;Jan;Feb;...\n" + string.Concat(years.Select(y => $"{y};{string.Join(';', Enumerable.Repeat(value, 12))}\n")));
    }

    [Fact]
    public void Dwd_leaves_out_what_is_missing()
    {
        var series = new Series(Years);
        foreach (var year in Enumerable.Range(2016, 10))
        {
            DwdClimat.Fill(series, $"{year};5;;-99.9;5;5;5;5;5;5;5;5;5", (value, _) => value);
        }

        Assert.Null(series.Average("q"));
        foreach (var year in Enumerable.Range(2016, 10))
        {
            DwdClimat.Fill(series, $"{year};;7;-7;;;;;;;;;", (value, _) => value);
        }

        Assert.Equal([5, 7, -7, 5], series.Average("q")!.Months[..4]);
        Assert.Null(DwdClimat.Stations("head\n01003; Flat; 1; 2; ; X")["01003"].Elevation);
    }

    private const string StationsOfGhcn = """
        XX000000001  48.5000   16.2500  201.0    SOMEWHERE                      GSN     11035
        XX000000002  -8.5000 -116.2500 -999.9    LOW

        """;

    [Fact]
    public void Ghcn_stations_have_columns_of_a_fixed_width()
    {
        var stations = GhcnDaily.Stations(StationsOfGhcn);
        Assert.Equal(("SOMEWHERE", 48.5, 16.25, 201f), (stations["XX000000001"].Name, stations["XX000000001"].Lat, stations["XX000000001"].Lon, stations["XX000000001"].Elevation));
        Assert.Equal(("LOW", -8.5, -116.25, null), (stations["XX000000002"].Name, stations["XX000000002"].Lat, stations["XX000000002"].Lon, stations["XX000000002"].Elevation));
    }

    [Fact]
    public async Task Ghcn_days_become_typical_months()
    {
        var files = new Dictionary<string, byte[]> { ["/ghcnd-stations.txt"] = Encoding.UTF8.GetBytes(StationsOfGhcn) };
        foreach (var year in Enumerable.Range(Years.First, Years.Count))
        {
            var lines = new StringBuilder();
            for (var day = new DateOnly(year, 1, 1); day.Year == year && year >= 2016; day = day.AddDays(1))
            {
                // Every second day has rain: 2 mm, and the others less than what makes a day with rain.
                lines.Append($"XX000000001,{day:yyyyMMdd},TMAX,215,,,N,\nXX000000001,{day:yyyyMMdd},TMAX,9999,,X,N,\nXX000000001,{day:yyyyMMdd},PRCP,{(day.Day % 2 == 0 ? 20 : 9)},,,N,\n");
                lines.Append($"XX000000001,{day:yyyyMMdd},TSUN,300,,,N,\nXX000000001,{day:yyyyMMdd},SNOW,5,,,N,\nXX999999999,{day:yyyyMMdd},TMAX,1,,,N,\n");
                // A month with too many gaps.
                if (day.Month != 3 || day.Day < 27)
                {
                    lines.Append($"XX000000001,{day:yyyyMMdd},TMIN,-15,,,N,\n");
                }
            }

            files[$"/csv.gz/by_year/{year}.csv.gz"] = Zip(lines.ToString());
        }

        using var web = new Web(new Files(files));
        var station = Assert.Single(await new GhcnDaily(web, Years).Read());
        var typical = station.Typical.ToDictionary(t => t.Quantity);
        Assert.False(typical.ContainsKey(Quantity.TemperatureMin));
        Assert.Equal(21.5f, typical[Quantity.TemperatureMax].Months[0]);
        Assert.Equal(5, typical[Quantity.SunshineHours].Months[0]);
        // January: 15 days with 2 mm and 16 with 0.9 mm.
        Assert.Equal(44.4f, typical[Quantity.RainAmount].Months[0], 0.01f);
        Assert.Equal(15 / 31f, typical[Quantity.RainDayShare].Months[0], 0.0001f);
        Assert.Equal((2016, 2025, 10), (typical[Quantity.RainAmount].FromYear, typical[Quantity.RainAmount].UntilYear, typical[Quantity.RainAmount].Count));
    }

    [Fact]
    public async Task Tries_again_when_the_line_breaks_but_not_when_a_file_is_missing()
    {
        var broken = new Files(new() { ["/a"] = [1, 2] }) { Failures = 2 };
        using var web = new Web(broken) { Delay = TimeSpan.Zero };
        Assert.Equal([1, 2], await web.Bytes("https://source.example/a"));
        Assert.Equal(3, broken.Asked);

        (broken.Asked, broken.Failures) = (0, 0);
        await Assert.ThrowsAsync<IOException>(() => web.Bytes("https://source.example/b"));
        Assert.Equal(1, broken.Asked);

        (broken.Asked, broken.Failures) = (0, 100);
        await Assert.ThrowsAsync<IOException>(() => web.Bytes("https://source.example/a"));
        Assert.Equal(4, broken.Asked);
    }

    private static byte[] Zip(string text)
    {
        using var file = new MemoryStream();
        using (var zip = new GZipStream(file, CompressionLevel.Fastest))
        {
            zip.Write(Encoding.ASCII.GetBytes(text));
        }

        return file.ToArray();
    }

    /// <summary>A server with these files.</summary>
    private sealed class Files(Dictionary<string, byte[]> files) : HttpMessageHandler
    {
        private int _asked;

        public int Failures { get; set; }

        public int Asked { get => _asked; set => _asked = value; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Interlocked.Increment(ref _asked) <= Failures
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : files.TryGetValue(request.RequestUri!.AbsolutePath, out var file)
                    ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(file) }
                    : new(HttpStatusCode.NotFound));
    }
}
