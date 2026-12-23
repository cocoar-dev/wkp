using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Wkp.Platform.Api;
using Wkp.Platform.Forecasts;
using Wkp.Platform.Importing;

namespace Wkp.Tests;

/// <summary>From the delivery of a forecast to the answer.</summary>
public sealed class ForecastTests(DatabaseServer server) : IAsyncLifetime
{
    private const string Places = "dwd-mosmix";
    private const string Grid = "ecmwf-open-data";
    private readonly Platform _platform = new(server);

    public ValueTask InitializeAsync() => _platform.InitializeAsync();

    public ValueTask DisposeAsync() => _platform.DisposeAsync();

    private Task<WeatherAnswer> Weather(int from, int until, string more = "&elevation=200") => Weather(_platform.Today.AddDays(from), _platform.Today.AddDays(until), more);

    private async Task<WeatherAnswer> Weather(DateOnly from, DateOnly until, string more = "&elevation=200") => (await _platform.Reader.GetFromJsonAsync<WeatherAnswer>(
        $"/api/v1/weather?lat=48&lon=16&from={from:yyyy-MM-dd}&until={until:yyyy-MM-dd}{more}", PlatformTests.Json))!;

    private static IEnumerable<string> Codes(WeatherAnswer answer) => answer.Notes.Select(n => n.Code);

    [Fact]
    public async Task The_next_days_have_a_forecast_and_the_days_after_them_what_is_typical()
    {
        await _platform.Publish("dwd-climat", new Row("temperature_max", 15));
        await _platform.Forecast(Places, 3, new ForecastRow("town"));
        var answer = await Weather(5, 14);
        var today = _platform.Today;
        Assert.Equal(Enumerable.Range(5, 5).Select(today.AddDays), answer.Forecast!.Days.Select(d => d.Date));
        var day = answer.Forecast.Days[0];
        Assert.Equal((Condition.Rain, 25, 15, 0.4, 2.5, 12), (day.Condition, day.TemperatureMax, day.TemperatureMin, day.RainProbability, day.RainAmount, day.GustMax));
        Assert.True(day.Sunrise < day.Sunset);
        Assert.Equal((today.AddDays(10), today.AddDays(14), 15), (answer.Typical!.From, answer.Typical.Until, answer.Typical.Values.TemperatureMax));

        var origin = answer.Forecast.Origins["temperatureMax"];
        Assert.Equal((ForecastOriginKind.Place, Places, "town", 0, 200, 0, false),
            (origin.Kind, origin.Source, origin.Name, origin.DistanceKm, origin.Elevation, origin.ElevationDifference, origin.ElevationAdjusted));
        Assert.Equal(6, (origin.NextExpectedAt! - origin.IssuedAt).Value.TotalHours);
        Assert.Equal(ForecastValue.Fields.Order(), answer.Forecast.Origins.Keys.Order());
        Assert.Equal(["dwd-climat", Places], answer.Sources.Select(s => s.Key));
        Assert.Equal(["typical_only", "unknown_values"], Codes(answer));

        // Only one of the two when the period asks for no more.
        Assert.Null((await Weather(0, 9)).Typical);
        Assert.Null((await Weather(10, 12)).Forecast);
    }

    [Fact]
    public async Task Each_value_has_one_source_for_all_days()
    {
        await _platform.Forecast(Places, 3,
            new ForecastRow("near") { Min = ForecastRow.Unknown, Gust = ForecastRow.Unknown, Amount = [1, 1, 1, .. new float?[8]], Condition = [.. ForecastRow.Same<string?>("fog")[..9], null, null] },
            new ForecastRow("peak", 5, 48.01, 16, 900));
        await _platform.Forecast(Grid, 5, new ForecastRow("cell", 18, 48.1, 16, 800, IsGrid: true), new ForecastRow("other cell", 0, 48.2, 16, 700, IsGrid: true));
        var answer = (await Weather(0, 9)).Forecast!;
        Assert.Equal(("near", "cell", "cell", "cell", "near", "near"), (
            answer.Origins["temperatureMax"].Name, answer.Origins["temperatureMin"].Name, answer.Origins["gustMax"].Name, answer.Origins["rainAmount"].Name,
            answer.Origins["rainProbability"].Name, answer.Origins["condition"].Name));
        // One day less is no reason to take another source, and the day stays without the value.
        Assert.Equal((Condition.Fog, null), (answer.Days[8].Condition, answer.Days[9].Condition));
        // 600 metres down.
        Assert.Equal((11.9, true), (Math.Round(answer.Days[0].TemperatureMin!.Value, 1), answer.Origins["temperatureMin"].ElevationAdjusted));
        Assert.False(answer.Origins["gustMax"].ElevationAdjusted);
    }

    [Fact]
    public async Task A_day_has_the_same_values_in_every_period()
    {
        await _platform.Forecast(Places, 3,
            new ForecastRow("near") { Max = [25, 25, 25, .. new float?[8]], Min = [15, 15, 15, .. new float?[8]] },
            new ForecastRow("far", 20, 48.05) { Gust = [null, .. ForecastRow.Same<float?>(9)[..10]] });
        var whole = (await Weather(0, 9)).Forecast!;
        Assert.Equal(("far", "near"), (whole.Origins["temperatureMax"].Name, whole.Origins["gustMax"].Name));
        foreach (var (from, until) in new[] { (0, 0), (0, 1), (1, 2), (2, 5), (9, 9) })
        {
            var part = (await Weather(from, until)).Forecast!;
            Assert.Equal(whole.Days.Skip(from).Take(until - from + 1), part.Days);
            Assert.Equal("far", part.Origins["temperatureMax"].Name);
        }
    }

    [Fact]
    public async Task A_day_of_which_nothing_is_known_is_no_forecast()
    {
        float?[] later = [null, .. ForecastRow.Same<float?>(20)[..10]];
        await _platform.Forecast(Places, 3, new ForecastRow("town")
        {
            Max = later,
            Min = ForecastRow.Unknown,
            Probability = ForecastRow.Unknown,
            Amount = ForecastRow.Unknown,
            Gust = ForecastRow.Unknown,
            Condition = ForecastRow.Same<string?>(null),
        });
        Assert.Null((await Weather(0, 0)).Forecast);
        Assert.Equal(20, (await Weather(0, 1)).Forecast!.Days[1].TemperatureMax);
    }

    [Fact]
    public async Task The_grid_answers_where_no_place_is()
    {
        await _platform.Forecast(Places, 3, new ForecastRow("peak", 5, 48.01, 16, 900));
        await _platform.Forecast(Grid, 5, new ForecastRow("cell", 10, 48.1, 16, 1200, IsGrid: true));
        var answer = await Weather(0, 2);
        Assert.Equal((16.5, "cell"), (answer.Forecast!.Days[0].TemperatureMax, answer.Forecast.Origins["temperatureMax"].Name));
        Assert.Contains("elevation_adjusted", Codes(answer));
        // Without the elevation of the place nobody can convert anything.
        var unsure = await Weather(0, 2, "");
        Assert.Equal((5, "peak"), (unsure.Forecast!.Days[0].TemperatureMax, unsure.Forecast.Origins["temperatureMax"].Name));
        Assert.Equal(["elevation_unknown"], Codes(unsure));
    }

    [Fact]
    public async Task An_old_forecast_gives_way_to_what_is_typical()
    {
        await _platform.Publish("dwd-climat", new Row("temperature_max", 15));
        await _platform.Forecast(Places, 5, new ForecastRow("town"));
        Assert.NotNull((await Weather(0, 3)).Forecast);
        _platform.Host.Clock.Ahead = TimeSpan.FromHours(20);
        var answer = await Weather(1, 3);
        Assert.Null(answer.Forecast);
        Assert.Equal((_platform.Today.AddDays(1), 15), (answer.Typical!.From, answer.Typical.Values.TemperatureMax));
        Assert.Contains("forecast_outdated", Codes(answer));
    }

    [Fact]
    public async Task What_nobody_forecasts_is_missing_and_a_note_says_so()
    {
        await _platform.Forecast(Places, 1, new ForecastRow("town") { Gust = ForecastRow.Unknown });
        var answer = await Weather(0, 1, "&elevation=200&lang=de");
        Assert.Equal((null, "Dafür gibt es hier keine Vorhersage: die Böen."), (answer.Forecast!.Days[0].GustMax, Assert.Single(answer.Notes).Text));
        // Nothing at all, neither forecast nor typical.
        var nowhere = (await _platform.Reader.GetFromJsonAsync<WeatherAnswer>(
            $"/api/v1/weather?lat=-60&lon=-140&from={_platform.Today.AddDays(1):yyyy-MM-dd}&until={_platform.Today.AddDays(2):yyyy-MM-dd}", PlatformTests.Json))!;
        Assert.Equal((null, null), (nowhere.Forecast, nowhere.Typical!.Values.TemperatureMax));
        Assert.Equal(["forecast_missing", "unknown_values"], Codes(nowhere));
    }

    [Fact]
    public async Task A_newer_forecast_replaces_the_one_before_but_keeps_what_was_known_of_today()
    {
        await _platform.Forecast(Places, 8, new ForecastRow("town", 20), new ForecastRow("gone", 20, 47));
        await _platform.Forecast(Places, 7, new ForecastRow("town", 20), new ForecastRow("gone", 20, 47));
        await _platform.Forecast(Places, 2, new ForecastRow("town", 22) { Min = [null, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14] }, new ForecastRow("new", 20, 47.5));
        var days = (await Weather(0, 1)).Forecast!.Days;
        Assert.Equal([(22, 10), (23, 5)], days.Select(d => (d.TemperatureMax, d.TemperatureMin)));
        Assert.Equal(2, await _platform.Scalar<long>("select count(*) from weather.forecast"));
        Assert.Equal(0, await _platform.Scalar<long>("select count(*) from intake.point"));
    }

    [Fact]
    public async Task Keeps_yesterday_out_of_today()
    {
        var yesterday = _platform.Today.AddDays(-1);
        await _platform.Forecast(Places, 12, new ForecastRow("town", 20) { FirstDay = yesterday });
        await _platform.Forecast(Places, 2, new ForecastRow("town", 30) { Max = [null, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40] });
        // The day that was the second one for the forecast before.
        Assert.Equal([21, 31], (await Weather(0, 1)).Forecast!.Days.Select(d => d.TemperatureMax));
    }

    [Theory]
    [InlineData("fewer_points")]
    [InlineData("changed_values")]
    [InlineData("not_newer")]
    [InlineData("empty")]
    [InlineData("invalid_issue")]
    public async Task A_broken_forecast_is_refused_and_the_one_before_stays(string code)
    {
        await _platform.Forecast(Places, 8, new ForecastRow("town"), new ForecastRow("b", 20, 47));
        await (code switch
        {
            "fewer_points" => _platform.Forecast(Places, 2, new ForecastRow("town", 21)),
            "changed_values" => _platform.Forecast(Places, 2, new ForecastRow("town", 36), new ForecastRow("b", 20, 47)),
            "not_newer" => _platform.Forecast(Places, 9, new ForecastRow("town", 21), new ForecastRow("b", 20, 47)),
            "empty" => _platform.Forecast(Places, 2, new ForecastRow("town", 99)),
            _ => _platform.Forecast(Places, -3, new ForecastRow("town", 21), new ForecastRow("b", 20, 47)),
        });
        using var publisher = _platform.Host.User("publish");
        var delivery = (await publisher.GetFromJsonAsync<SealedDelivery[]>("/api/v1/deliveries", PlatformTests.Json))![0];
        Assert.Equal((DeliveryStatus.Rejected, "service"), (delivery.Status, delivery.DecidedBy));
        Assert.Contains(delivery.Findings, f => f.Code == code && f.Severity == Severity.Blocking);
        Assert.Equal(20, (await Weather(0, 1)).Forecast!.Days[0].TemperatureMax);
        Assert.Equal(0, await _platform.Scalar<long>("select count(*) from intake.delivery"));

        await _platform.Execute("delete from weather.source where key not in ('dwd-mosmix')");
        Assert.Equal("refused", await Health());
        await _platform.Forecast(Places, 1, new ForecastRow("town"), new ForecastRow("b", 20, 47));
        Assert.Equal("current", await Health());
    }

    [Fact]
    public async Task Leaves_out_points_that_cannot_be_true()
    {
        await _platform.Forecast(Places, 2, new ForecastRow("town"),
            new ForecastRow("strange") { Condition = ForecastRow.Same<string?>("frogs") },
            new ForecastRow("nan") { Gust = [float.NaN, .. new float?[10]] },
            new ForecastRow("short") { Gust = [1] },
            new ForecastRow("nowhere", Lat: 91),
            new ForecastRow("late") { FirstDay = _platform.Today.AddDays(3) });
        Assert.Equal("town", await _platform.Scalar<string>("select string_agg(external_id, ',') from weather.point"));
        Assert.Equal("5", await _platform.Scalar<string>("select findings -> 0 ->> 'count' from weather.delivery"));
    }

    [Fact]
    public async Task Nobody_waits_for_a_forecast()
    {
        await _platform.FillForecast(Places, 2, new ForecastRow("town"));
        await using var source = Npgsql.NpgsqlDataSource.Create(_platform.ConnectionString);
        await using var blocker = await source.OpenConnectionAsync();
        await using var block = new Npgsql.NpgsqlCommand("begin; lock table weather.forecast in exclusive mode", blocker);
        await block.ExecuteNonQueryAsync();
        var forecast = _platform.Service<ForecastPublisher>().PublishAll(default);
        await _platform.Publish("dwd-climat", new Row("temperature_max", 15));
        Assert.False(forecast.IsCompleted);
        await blocker.CloseAsync();
        Assert.Equal(1, await forecast);
    }

    [Fact]
    public async Task Forgets_old_deliveries()
    {
        await _platform.Forecast(Places, 2, new ForecastRow("town"));
        _platform.Host.Clock.Ahead = TimeSpan.FromDays(8);
        await _platform.Forecast(Places, 2, new ForecastRow("town"));
        Assert.Equal(1, await _platform.Scalar<long>("select count(*) from weather.delivery"));
    }

    [Fact]
    public async Task The_service_finds_a_new_forecast_itself()
    {
        await _platform.FillForecast(Places, 2, new ForecastRow("town"));
        await using var another = new PlatformHost(_platform.ConnectionString);
        await another.WaitUntilReady();
        for (var attempt = 0; attempt < 100 && await _platform.Scalar<long>("select count(*) from weather.forecast") == 0; attempt++)
        {
            await Task.Delay(100);
        }

        Assert.Equal(20, (await Weather(0, 0)).Forecast!.Days[0].TemperatureMax);
    }

    [Fact]
    public async Task Answers_several_questions_at_once_each_on_its_own()
    {
        await _platform.Forecast(Places, 2, new ForecastRow("town"));
        var today = _platform.Today;
        object Question(double lat, int from, int until) => new { lat, lon = 16, elevation = 200, from = today.AddDays(from), until = today.AddDays(until) };
        var answer = await _platform.Reader.PostAsJsonAsync("/api/v1/weather/query", new
        {
            lang = "de",
            questions = new[] { Question(48, 0, 1), Question(91.75, 0, 1), Question(48, -3, -1), new { lat = 48 }, Question(48, 2, 3) },
        });
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync());
        var results = (await answer.Content.ReadFromJsonAsync<WeatherQueryAnswer>(PlatformTests.Json))!.Results;
        Assert.Equal([null, "invalid", "period_past", "invalid", null], results.Select(r => r.Error?.Code));
        Assert.Equal([20, 22], new[] { results[0], results[4] }.Select(r => r.Answer!.Forecast!.Days[0].TemperatureMax));
        Assert.DoesNotContain("91.75", _platform.Host.Log.All + JsonSerializer.Serialize(results));

        foreach (var count in new[] { 0, 51 })
        {
            var refused = await _platform.Reader.PostAsJsonAsync("/api/v1/weather/query", new { questions = Enumerable.Repeat(Question(48, 0, 1), count) });
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        var all = await _platform.Reader.PostAsJsonAsync("/api/v1/weather/query", new { questions = Enumerable.Repeat(Question(48, 0, 9), 50) });
        Assert.All((await all.Content.ReadFromJsonAsync<WeatherQueryAnswer>(PlatformTests.Json))!.Results, r => Assert.Equal(10, r.Answer!.Forecast!.Days.Count));
    }

    private async Task<string?> Health() =>
        JsonDocument.Parse(await _platform.Reader.GetStringAsync("/health/data")).RootElement.GetProperty("status").GetString();
}
