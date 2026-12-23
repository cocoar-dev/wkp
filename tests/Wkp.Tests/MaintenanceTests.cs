using System.Net;
using System.Net.Http.Json;
using Wkp.Platform.Climate;
using Wkp.Platform.Editing;
using Wkp.Platform.Forecasts;

namespace Wkp.Tests;

/// <summary>Values that people enter: they go before every import, they can be taken back, and their history stays.</summary>
public sealed class MaintenanceTests(DatabaseServer server) : IAsyncLifetime
{
    private const string Source = "dwd-climat";
    private readonly Platform _platform = new(server);

    public ValueTask InitializeAsync() => _platform.InitializeAsync();

    public ValueTask DisposeAsync() => _platform.DisposeAsync();

    private static readonly object StationA = new { source = Source, id = "a" };

    private async Task<T> Get<T>(string path, HttpClient? client = null)
    {
        var answer = await (client ?? _platform.Reader).GetAsync($"/api/v1/{path}");
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync());
        return (await answer.Content.ReadFromJsonAsync<T>(PlatformTests.Json))!;
    }

    private Task<ClimateAnswer> Year(double lat = 48, double elevation = 200) => Get<ClimateAnswer>(FormattableString.Invariant($"climate?lat={lat}&lon=16&elevation={elevation}"));

    private Task<HttpResponseMessage> Post(string path, object body) => _platform.Editor.PostAsJsonAsync($"/api/v1/{path}", body);

    private async Task<EntryInfo> Enter(object body, HttpStatusCode status = HttpStatusCode.Created)
    {
        var answer = await Post("entries", body);
        Assert.True(answer.StatusCode == status, await answer.Content.ReadAsStringAsync());
        return (await answer.Content.ReadFromJsonAsync<EntryInfo>(PlatformTests.Json))!;
    }

    private async Task Refused(object body, HttpStatusCode status = HttpStatusCode.BadRequest)
    {
        var answer = await Post("entries", body);
        Assert.True(answer.StatusCode == status, $"{answer.StatusCode} {await answer.Content.ReadAsStringAsync()}");
    }

    private static object AtStation(double value, int month = 7, string field = "temperatureMax", Guid? replaces = null) =>
        new { field, value, month, station = StationA, reason = "Half days were counted", origin = "Own count", replaces };

    private static object Around(double value, double lat = 48, double radiusKm = 10, double? elevation = 200, int month = 7, string field = "temperatureMax") =>
        new { field, value, month, lat, lon = 16, elevation, radiusKm, place = "Example", reason = "Nothing was known", origin = "Own station" };

    private object OfDay(string field, object value, int day = 1, object? station = null) => new
    {
        field,
        value = value as double?,
        condition = value as string,
        date = _platform.Today.AddDays(day),
        station,
        lat = station is null ? 48 : (double?)null,
        lon = station is null ? 16 : (double?)null,
        radiusKm = station is null ? 20 : (double?)null,
        reason = "A storm comes",
        origin = "Warning of the national service",
    };

    [Fact]
    public async Task A_correction_goes_before_the_import_and_the_next_one_and_can_be_taken_back()
    {
        await _platform.Publish(Source, new Row("temperature_max", 20), new Row("temperature_min", 10));
        var entry = await Enter(AtStation(24));
        Assert.Equal((EntryState.Current, "Station a", 20, 20, "Test Editor"), (entry.State, entry.Place, entry.Known?.Value, entry.Now?.Value, entry.RecordedBy));

        var year = await Year();
        Assert.Equal((20, 24, 20), (year.Months[5].Values.TemperatureMax, year.Months[6].Values.TemperatureMax, year.Months[7].Values.TemperatureMax));
        Assert.Equal((entry.Id, "temperatureMax", 7, "Station a", "Own count"), (year.Entries[0].Id, year.Entries[0].Field, year.Entries[0].Month, year.Entries[0].Station, year.Entries[0].Origin));
        Assert.Contains("entered_values", year.Notes.Select(n => n.Code));

        // A new import says something else. The entry still counts, and somebody can see that it needs a look.
        await _platform.Service<Wkp.Platform.Importing.DeliveryPublisher>().Publish(
            await _platform.Service<Wkp.Platform.Importing.DeliverySealer>().Seal(await _platform.Fill(Source, new Row("temperature_max", 23.5f), new Row("temperature_min", 10)), "test", default),
            "test", force: true, "right", default);
        Assert.Equal(24, (await Year()).Months[6].Values.TemperatureMax);
        var list = await Get<EntryList>("entries", _platform.Editor);
        Assert.Equal((1, 1, 0), (list.Current, list.Review, list.Past));
        Assert.Equal((EntryState.Review, 20, 23.5), (list.Entries[0].State, list.Entries[0].Known?.Value, list.Entries[0].Now?.Value));

        // It stays, and from now on it is compared with the new import.
        Assert.Equal(HttpStatusCode.OK, (await _platform.Editor.PostAsync($"/api/v1/entries/{entry.Id}/keep", null)).StatusCode);
        list = await Get<EntryList>("entries", _platform.Editor);
        Assert.Equal((0, EntryState.Current, 23.5), (list.Review, list.Entries[0].State, list.Entries[0].Known?.Value));

        Assert.Equal(HttpStatusCode.OK, (await Post($"entries/{entry.Id}/retract", new { note = "The import is right" })).StatusCode);
        year = await Year();
        Assert.Equal(23.5, year.Months[6].Values.TemperatureMax);
        Assert.Empty(year.Entries);
        var past = await Get<EntryList>("entries?past=true", _platform.Editor);
        Assert.Equal((0, 1, EntryState.Retracted, "The import is right", "Test Editor", 24),
            (past.Current, past.Past, past.Entries[0].State, past.Entries[0].RetractionNote, past.Entries[0].RetractedBy, past.Entries[0].Value));
        Assert.Equal(HttpStatusCode.Conflict, (await Post($"entries/{entry.Id}/retract", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _platform.Editor.PostAsync($"/api/v1/entries/{entry.Id}/keep", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post($"entries/{Guid.NewGuid()}/retract", new { })).StatusCode);
    }

    [Fact]
    public async Task An_entry_needs_no_import_and_holds_within_its_radius_at_its_height()
    {
        var entry = await Enter(Around(23.8));
        Assert.Null(entry.Known);
        var year = await Year(48.05);
        Assert.Equal((null, 23.8), (year.Months[0].Values.TemperatureMax, year.Months[6].Values.TemperatureMax));
        Assert.Empty(year.Origins);
        Assert.Empty(year.Sources);
        Assert.Equal((10, 5.6), (year.Entries[0].RadiusKm, year.Entries[0].DistanceKm));
        // Only what is missing in all months is unknown.
        Assert.DoesNotContain("maximum", year.Notes.Single(n => n.Code == "unknown_values").Text);

        Assert.Empty((await Year(48.2)).Entries);
        Assert.Empty((await Year(48, 1500)).Entries);

        // The average of a period needs all its days.
        var next = DateTime.UtcNow.Year + 1;
        Assert.Equal(23.8, (await Get<WeatherAnswer>($"weather?lat=48&lon=16&elevation=200&from={next}-07-10&until={next}-07-20")).Typical!.Values.TemperatureMax);
        var partly = (await Get<WeatherAnswer>($"weather?lat=48&lon=16&elevation=200&from={next}-07-25&until={next}-08-05")).Typical!;
        Assert.Null(partly.Values.TemperatureMax);
    }

    [Fact]
    public async Task The_nearest_entry_counts_and_one_of_a_station_only_where_the_station_does()
    {
        await _platform.Publish(Source, new Row("temperature_max", 20), new Row("temperature_max", 15, "b", 48.3));
        await Enter(AtStation(24));
        Assert.Equal(24, (await Year(48.1)).Months[6].Values.TemperatureMax);
        Assert.Equal(15, (await Year(48.3)).Months[6].Values.TemperatureMax);
        await Enter(Around(26, 48.08, 5));
        Assert.Equal(26, (await Year(48.08)).Months[6].Values.TemperatureMax);
        Assert.Equal(24, (await Year(48.01)).Months[6].Values.TemperatureMax);
    }

    [Fact]
    public async Task Nobody_replaces_an_entry_without_knowing_it()
    {
        await _platform.Publish(Source, new Row("temperature_max", 20));
        var first = await Enter(AtStation(24));
        await Refused(AtStation(25), HttpStatusCode.Conflict);
        await Refused(AtStation(25, replaces: Guid.NewGuid()), HttpStatusCode.Conflict);
        await Refused(AtStation(25, month: 8, replaces: first.Id), HttpStatusCode.Conflict);
        await Enter(AtStation(25, replaces: first.Id));
        Assert.Equal(25, (await Year()).Months[6].Values.TemperatureMax);
        Assert.Equal((1, 1), ((await Get<EntryList>("entries")).Current, (await Get<EntryList>("entries")).Past));

        await Enter(Around(30, 47));
        await Refused(Around(31, 47), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task What_cannot_be_true_or_is_not_complete_is_refused()
    {
        await _platform.Publish(Source, new Row("temperature_max", 20));
        const string Text = "x";
        object[] wrong =
        [
            AtStation(99), AtStation(24, month: 13), AtStation(24, field: "gustMax"), AtStation(24, field: "nothing"), Around(20, radiusKm: 51), Around(20, radiusKm: 0), Around(20, lat: 91),
            new { field = "temperatureMax", month = 7, station = StationA, reason = Text, origin = Text },
            new { field = "temperatureMax", value = 20, station = StationA, reason = Text, origin = Text },
            new { field = "temperatureMax", value = 20, month = 7, date = _platform.Today, station = StationA, reason = Text, origin = Text },
            new { field = "temperatureMax", value = 20, month = 7, station = StationA, reason = " ", origin = Text },
            new { field = "temperatureMax", value = 20, month = 7, station = StationA, reason = Text, origin = "" },
            new { field = "temperatureMax", value = 20, month = 7, station = StationA, reason = new string('x', 1001), origin = Text },
            new { field = "temperatureMax", value = 20, month = 7, station = StationA, lat = 48, lon = 16, radiusKm = 5, reason = Text, origin = Text },
            new { field = "temperatureMax", value = 20, month = 7, station = new { source = Source, id = "nothing" }, reason = Text, origin = Text },
            new { field = "temperatureMax", value = 20, month = 7, reason = Text, origin = Text },
            OfDay("temperatureMax", 20d, -1), OfDay("temperatureMax", 20d, 10), OfDay("condition", 3d), OfDay("condition", "hail"), OfDay("gustMax", "rain"),
            OfDay("temperatureMax", 20d, station: StationA),
        ];
        foreach (var body in wrong)
        {
            await Refused(body);
        }

        Assert.Equal(0, await _platform.Scalar<long>("select count(*) from weather.entry"));
        Assert.Equal(HttpStatusCode.Forbidden, (await _platform.Reader.PostAsJsonAsync("/api/v1/entries", AtStation(24))).StatusCode);
    }

    [Fact]
    public async Task An_entry_for_a_day_goes_before_the_forecast_and_expires_with_the_day()
    {
        await _platform.Forecast("dwd-mosmix", 3, new ForecastRow("town"));
        var town = new { source = "dwd-mosmix", id = "town" };
        await Enter(OfDay("gustMax", 29d, station: town));
        await Enter(OfDay("condition", "thunderstorm"));
        await Enter(OfDay("temperatureMax", 8d));
        var today = _platform.Today;
        Task<WeatherAnswer> Weather(int from, int until) =>
            Get<WeatherAnswer>($"weather?lat=48&lon=16&elevation=200&from={today.AddDays(from):yyyy-MM-dd}&until={today.AddDays(until):yyyy-MM-dd}");
        var forecast = (await Weather(0, 3)).Forecast!;
        // The minimum of the forecast is 11 °C and does not fit the maximum that somebody entered.
        Assert.Equal((Condition.Thunderstorm, 29, 8, null), (forecast.Days[1].Condition, forecast.Days[1].GustMax, forecast.Days[1].TemperatureMax, forecast.Days[1].TemperatureMin));
        Assert.Equal((Condition.Rain, 12, 22), (forecast.Days[2].Condition, forecast.Days[2].GustMax, forecast.Days[2].TemperatureMax));
        Assert.Equal(["condition", "gustMax", "temperatureMax"], forecast.Entries.Select(e => e.Field));
        Assert.All(forecast.Entries, e => Assert.Equal(today.AddDays(1), e.Date));
        // For this day alone the forecast has no part in the gusts.
        Assert.DoesNotContain("gustMax", (await Weather(1, 1)).Forecast!.Origins.Keys);

        _platform.Host.Clock.Ahead = TimeSpan.FromDays(3);
        Assert.Equal((0, 3), ((await Get<EntryList>("entries")).Current, (await Get<EntryList>("entries?past=true")).Entries.Count(e => e.State == EntryState.Expired)));
    }

    [Fact]
    public async Task A_day_without_a_forecast_can_have_a_value()
    {
        await _platform.Publish(Source, new Row("temperature_max", 15));
        await Enter(OfDay("gustMax", 29d, 2));
        var today = _platform.Today;
        var answer = await Get<WeatherAnswer>($"weather?lat=48&lon=16&elevation=200&from={today:yyyy-MM-dd}&until={today.AddDays(4):yyyy-MM-dd}");
        Assert.Equal((today.AddDays(2), 29), (Assert.Single(answer.Forecast!.Days).Date, answer.Forecast.Days[0].GustMax));
        // What is typical is still there for all days.
        Assert.Equal((today, today.AddDays(4), 15), (answer.Typical!.From, answer.Typical.Until, answer.Typical.Values.TemperatureMax));
        Assert.Equal(["entered_values", "forecast_missing", "typical_only", "unknown_values"], answer.Notes.Select(n => n.Code).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_search_finds_a_station_by_what_somebody_entered()
    {
        await _platform.Publish(Source, new Row("temperature_max", 20), new Row("rain_day_share", 0.2f, "b", 48.5), new Row("temperature_max", 20, "peak", 48.51, 16, 1500));
        async Task<IEnumerable<string>> Warm() => (await Get<ClimateSearchAnswer>("climate/search?month=7&minTemperatureMax=25")).Results.Select(r => r.Station).Order();
        Assert.Empty(await Warm());
        await Enter(AtStation(26));
        await Enter(Around(27, 48.5));
        Assert.Equal(["Station a", "Station b"], await Warm());
        var results = (await Get<ClimateSearchAnswer>("climate/search?month=7&minTemperatureMax=25&sort=temperatureMax")).Results;
        Assert.Equal(("a", 26, 0, 1), (results[0].StationId, results[0].Values.TemperatureMax, results[0].Years.Count, results[0].Entries.Count));
        Assert.Empty((await Get<ClimateSearchAnswer>("climate/search?month=8&minTemperatureMax=25")).Results);
    }

    [Fact]
    public async Task One_value_tells_everything_about_itself()
    {
        await _platform.Publish(Source, new Row("temperature_max", 20), new Row("temperature_max", 12, "peak", 48.1, 16, 1500));
        var first = await Enter(AtStation(24));
        await Enter(AtStation(25, replaces: first.Id));
        const string Question = "values?lat=48&lon=16&elevation=200&field=temperatureMax&month=7";
        var value = await Get<ValueAnswer>(Question, _platform.Editor);
        Assert.Equal((20, "Station a", 25, "Test Editor"), (value.Imported?.Value, value.Measured?.Station, value.Entry?.Value, value.Entry?.RecordedBy));
        Assert.Equal(24, Assert.Single(value.Past).Value);
        Assert.Equal(("Station peak", 12), (Assert.Single(value.Nearby).Origin.Station, value.Nearby[0].Value));

        // An application that only reads gets no names of people.
        var reader = await Get<ValueAnswer>(Question);
        Assert.Equal((null, null, "Own count"), (reader.Entry?.RecordedBy, reader.Past[0].RetractedBy, reader.Entry?.Origin));

        await _platform.Forecast("dwd-mosmix", 3, new ForecastRow("town"));
        var day = await Get<ValueAnswer>($"values?lat=48&lon=16&field=condition&date={_platform.Today:yyyy-MM-dd}");
        Assert.Equal((Condition.Rain, "town", null), (day.Imported?.Condition, day.Forecast?.PointId, day.Entry));
        Assert.Equal(HttpStatusCode.BadRequest, (await _platform.Reader.GetAsync("/api/v1/values?lat=48&lon=16&field=condition&month=7")).StatusCode);
    }

    [Fact]
    public async Task Nothing_about_an_entry_is_in_the_log()
    {
        await Enter(Around(23.8, 48.1234));
        foreach (var secret in new[] { "48.1234", "Example", "Own station", "Nothing was known" })
        {
            Assert.DoesNotContain(secret, _platform.Host.Log.All);
        }
    }
}
