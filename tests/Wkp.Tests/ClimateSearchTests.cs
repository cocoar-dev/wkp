using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using Wkp.Platform.Climate;
using Wkp.Platform.Forecasts;
using Wkp.Platform.History;

namespace Wkp.Tests;

/// <summary>Where the weather is as somebody wants it, and the same questions from agents.</summary>
public sealed class ClimateSearchTests(DatabaseServer server) : IAsyncLifetime
{
    private readonly Platform _platform = new(server);

    public async ValueTask InitializeAsync()
    {
        await _platform.InitializeAsync();
        static Row[] Station(string name, double lat, double lon, float max, float? share, float? sun = null, double? elevation = 200) =>
        [
            new("temperature_max", max, name, lat, lon, elevation) { Months = [.. Enumerable.Range(1, 12).Select(m => m == 9 ? max : -50)] },
            .. share is { } known ? [new Row("rain_day_share", known, name, lat, lon, elevation), new Row("rain_amount", known * 400, name, lat, lon, elevation)] : (Row[])[],
            .. sun is { } hours ? [new Row("sunshine_hours", hours, name, lat, lon, elevation)] : (Row[])[],
        ];
        await _platform.Publish("dwd-climat", [
            .. Station("warm", 45, 16, 26, 0.2f, 8),
            .. Station("limit", 44, 16, 25, 0.25f),
            // In the same valley as the first one, and on the mountain above it.
            .. Station("neighbour", 45.1, 16, 27, 0.1f),
            .. Station("mountain", 45.05, 16, 25.5f, 0.1f, elevation: 1200),
            .. Station("wet", 46, 16, 26, 0.5f, 3),
            .. Station("cold", 47, 16, 14.9f, null, 5),
            .. Station("unknown", 43, 16, 30, null),
            .. Station("far", -17, 179.5, 29, 0.05f),
            .. Station("beyond the date line", -17, -179.5, 31, 0.05f),
        ]);
    }

    public ValueTask DisposeAsync() => _platform.DisposeAsync();

    private const string Around = "&lat=48&lon=16&radiusKm=1500";

    private async Task<ClimateSearchAnswer> Find(string query) =>
        (await _platform.Reader.GetFromJsonAsync<ClimateSearchAnswer>($"/api/v1/climate/search?month=9{query}", PlatformTests.Json))!;

    private async Task<IEnumerable<string>> Names(string query) => (await Find(query)).Results.Select(Name);

    /// <summary>As the delivery of the test calls it.</summary>
    private static string Name(ClimateResult result) => result.Station["Station ".Length..];

    [Fact]
    public async Task Finds_stations_that_meet_everything()
    {
        var answer = await Find($"{Around}&minTemperatureMax=25&maxRainDayShare=0.25");
        Assert.Equal(["neighbour", "mountain", "limit"], answer.Results.Select(Name));
        // The one in the same valley is only counted, and the one without values of rain could fit.
        Assert.Equal((4, 1), (answer.Stations, answer.Unknown));
        var first = answer.Results[0];
        Assert.Equal((1, 27, 0.1, 40, null), (first.Nearby, first.Values.TemperatureMax, first.Values.RainDayShare, first.Values.RainAmount, first.Values.SunshineHours));
        Assert.Equal((45.1, 16, 200, "dwd-climat"), (first.Lat, first.Lon, first.Elevation, first.Source));
        Assert.Equal("Warm, rarely rain, often heavy.", first.Values.Text);
        Assert.InRange(first.DistanceKm!.Value, 320, 324);
        Assert.Equal((10, true), (first.Years["temperatureMax"].Years, first.Years["temperatureMax"].Recent));
        Assert.Equal(["typical_only", "stations_only", "stations_without_values"], answer.Notes.Select(n => n.Code));
        Assert.Contains(": 1. Missing: the days with rain.", answer.Notes[2].Text);
        Assert.Equal("dwd-climat", Assert.Single(answer.Sources).Key);

        Assert.Null(answer.Positions);
        var positions = (await Find($"{Around}&minTemperatureMax=25&maxRainDayShare=0.25&limit=1&positions=true")).Positions!;
        Assert.Equal((4, 1), (positions.Fitting.Count, positions.Unknown.Count));
        Assert.Contains(positions.Fitting, spot => spot[0] == first.Lat && spot[1] == first.Lon);

        Assert.Contains("Es fehlen: die Regentage.", (await Find($"{Around}&minTemperatureMax=25&maxRainDayShare=0.25&lang=de")).Notes[2].Text);
    }

    [Theory]
    [InlineData("&minSunshineHours=4", "warm,cold")]
    [InlineData("&sun=much,very_much", "warm")]
    [InlineData("&temperature=cool,mild", "cold")]
    [InlineData("&rain=frequent&temperature=warm", "wet")]
    [InlineData("&maxRainAmount=20", "far,beyond the date line")]
    [InlineData("&minRainDayShare=0.3&maxDayLength=13", "wet")]
    [InlineData("&minDayLength=13", "")]
    [InlineData("&heavyRain=true&maxTemperatureMax=26", "wet,warm,mountain,limit")]
    [InlineData("&heavyRain=false", "")]
    [InlineData("&maxTemperatureMin=5", "")]
    public async Task Each_criterion_counts(string query, string expected) =>
        Assert.Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries).Order(), (await Names(query)).Order());

    [Theory]
    [InlineData("&bbox=179,-20,-179,-10", "beyond the date line,far")]
    [InlineData("&bbox=170,-20,180,-10", "far")]
    [InlineData("&bbox=0,46.5,20,60", "cold")]
    [InlineData("&lat=-17&lon=180&radiusKm=60&sort=temperatureMax", "far,beyond the date line")]
    [InlineData("&lat=47&lon=16&radiusKm=1", "cold")]
    public async Task Searches_in_an_area(string query, string expected) => Assert.Equal(expected.Split(','), await Names(query));

    [Fact]
    public async Task Sorts_and_says_when_there_is_more()
    {
        var answer = await Find("&limit=2");
        Assert.Equal(["beyond the date line", "unknown"], answer.Results.Select(Name));
        Assert.Equal(9, answer.Stations);
        Assert.Null(answer.Results[0].DistanceKm);
        Assert.Contains("more_results", answer.Notes.Select(n => n.Code));
        // Stations without the value come last.
        Assert.Equal(["wet", "cold", "warm"], (await Names("&sort=sunshineHours")).Take(3));
        Assert.Equal(["warm", "cold", "wet"], (await Names("&sort=-sunshineHours")).Take(3));
        Assert.Equal("cold", (await Names($"{Around}&sort=dayLength")).Last());
    }

    [Fact]
    public async Task Says_that_nothing_fits_and_that_years_are_old()
    {
        var nothing = await Find("&minTemperatureMax=50");
        Assert.Equal((0, 0, "no_results"), (nothing.Stations, nothing.Unknown, Assert.Single(nothing.Notes).Code));
        Assert.Empty(nothing.Sources);
        await _platform.Publish("ghcn-daily", new Row("temperature_max", 45, "old", 10, 10) { From = 1995, Until = 2010 },
            new Row("temperature_max", 45, "too few", 11, 11) { From = 1995, Until = 2010, Years = 9 });
        var old = await Find("&minTemperatureMax=40");
        Assert.False(Assert.Single(old.Results).Years["temperatureMax"].Recent);
        Assert.Contains("older_years", old.Notes.Select(n => n.Code));
    }

    [Theory]
    [InlineData("month=13")]
    [InlineData("month=9&lat=48.123")]
    [InlineData("month=9&lat=48.123&lon=16&radiusKm=0")]
    [InlineData("month=9&lat=48.123&lon=16&radiusKm=10&bbox=1,2,3,4")]
    [InlineData("month=9&bbox=1,48.123,3")]
    [InlineData("month=9&bbox=1,48.123,3,4")]
    [InlineData("month=9&minTemperatureMax=48.123&maxTemperatureMax=2")]
    [InlineData("month=9&minTemperatureMax=NaN")]
    [InlineData("month=9&minTemperatureMax=48,123")]
    [InlineData("month=9&temperature=48.123")]
    [InlineData("month=9&sort=distance")]
    [InlineData("month=9&sort=48.123")]
    [InlineData("month=9&limit=51")]
    [InlineData("month=9&maxTemperature=48.123")]
    [InlineData("")]
    public async Task Refuses_what_it_does_not_understand_without_repeating_it(string query)
    {
        var refused = await _platform.Reader.GetAsync($"/api/v1/climate/search?{query}");
        var text = await refused.Content.ReadAsStringAsync();
        Assert.Equal((HttpStatusCode.BadRequest, "invalid"), (refused.StatusCode, JsonDocument.Parse(text).RootElement.GetProperty("code").GetString()));
        Assert.DoesNotMatch("48[.,]123", text + _platform.Host.Log.All);
    }

    [Fact]
    public async Task A_misspelled_name_is_no_other_question() =>
        Assert.Equal(HttpStatusCode.BadRequest, (await _platform.Reader.GetAsync("/api/v1/climate?lat=48&lon=16&elevaton=200")).StatusCode);

    [Fact]
    public async Task Agents_get_the_same_answers()
    {
        await _platform.Forecast("dwd-mosmix", 2, new ForecastRow("town", 20, 45, 16) { Gust = ForecastRow.Unknown });
        await using var agent = await _platform.Host.Agent(_platform.Reader);
        var tools = await agent.ListToolsAsync();
        Assert.Equal(["find_climate", "get_climate", "get_coverage", "get_history", "get_weather"], tools.Select(t => t.Name).Order());
        Assert.All(tools, t => Assert.True(t.ProtocolTool.Annotations!.ReadOnlyHint));

        var (from, until) = (_platform.Today, _platform.Today.AddDays(20));
        await Same<WeatherAnswer>("get_weather", new() { ["lat"] = 45, ["lon"] = 16, ["elevation"] = 200, ["from"] = $"{from:yyyy-MM-dd}", ["until"] = $"{until:yyyy-MM-dd}" },
            $"/api/v1/weather?lat=45&lon=16&elevation=200&from={from:yyyy-MM-dd}&until={until:yyyy-MM-dd}");
        await Same<ClimateAnswer>("get_climate", new() { ["lat"] = 45, ["lon"] = 16 }, "/api/v1/climate?lat=45&lon=16");
        await Same<HistoryAnswer>("get_history", new() { ["lat"] = 45, ["lon"] = 16, ["from"] = "12-24", ["until"] = "12-26" }, "/api/v1/history?lat=45&lon=16&from=12-24&until=12-26");
        await Same<ClimateSearchAnswer>("find_climate",
            new() { ["month"] = 9, ["lat"] = 48, ["lon"] = 16, ["radiusKm"] = 1500, ["minTemperatureMax"] = 25, ["rain"] = "hardly_any,rare", ["heavyRain"] = true },
            $"/api/v1/climate/search?month=9{Around}&minTemperatureMax=25&rain=hardly_any,rare&heavyRain=true");

        Assert.Equal("'from' must be a day such as 2027-05-01.", await Refusal("get_weather", new() { ["lat"] = 1, ["lon"] = 1, ["from"] = "tomorrow", ["until"] = "2027-01-01" }));
        Assert.Contains("'month' must be from 1 to 12", await Refusal("find_climate", new() { ["month"] = 0 }));
        Assert.Contains("'month' must be of the type integer", await Refusal("find_climate", new() { ["month"] = "May" }));
        Assert.Contains("'lat' must be from -90 to 90", await Refusal("get_climate", new() { ["lat"] = 91.75, ["lon"] = 1 }));
        Assert.DoesNotContain("91.75", _platform.Host.Log.All);

        async Task Same<T>(string tool, Dictionary<string, object?> arguments, string address)
        {
            var answer = await agent.CallToolAsync(tool, arguments);
            Assert.NotEqual(true, answer.IsError);
            Assert.Equal(
                JsonSerializer.Serialize(await _platform.Reader.GetFromJsonAsync<T>(address, PlatformTests.Json), PlatformTests.Json),
                JsonSerializer.Serialize(JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(answer.StructuredContent), PlatformTests.Json), PlatformTests.Json));
            // What the answer lacks may be missing by the schema as well.
            var schema = tools.Single(t => t.Name == tool).ProtocolTool.OutputSchema!.Value;
            var given = JsonSerializer.SerializeToElement(answer.StructuredContent);
            Assert.All(schema.GetProperty("required").EnumerateArray(), name => Assert.True(given.TryGetProperty(name.GetString()!, out _), name.GetString()));
        }

        async Task<string> Refusal(string tool, Dictionary<string, object?> arguments)
        {
            var answer = await agent.CallToolAsync(tool, arguments);
            Assert.True(answer.IsError);
            return Assert.IsType<TextContentBlock>(Assert.Single(answer.Content)).Text;
        }
    }
}
