using System.Net;
using System.Text.Json;
using Wkp.Platform.Api;
using Wkp.Platform.Climate;
using Wkp.Platform.History;
using Wkp.Platform.Importing;

namespace Wkp.Tests;

/// <summary>What was measured in the last years: from the delivery to the answer. For the service it is 15 June 2030.</summary>
public sealed class HistoryTests(DatabaseServer server) : IAsyncLifetime
{
    private const string Source = "ghcn-days";
    private static readonly DateTimeOffset Now = new(2030, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private readonly Platform _platform = new(server);

    public async ValueTask InitializeAsync()
    {
        await _platform.InitializeAsync();
        _platform.Host.Clock.Ahead = Now - DateTimeOffset.UtcNow;
    }

    public ValueTask DisposeAsync() => _platform.DisposeAsync();

    /// <summary>In each year a degree warmer: 2020 has 0 degrees by day.</summary>
    private static Measured Usual(DateOnly day) => new(day.Year - 2020, day.Year - 2030, day.Day % 2 == 0 ? 1 : 0.5);

    /// <summary>The ten years before, and the running one until 10 June.</summary>
    private static DaysRow[] Years(string station, Func<DateOnly, Measured>? on = null, double lat = 48, double elevation = 200, int first = 2020) =>
        [.. Enumerable.Range(first, 2031 - first).Select(year => new DaysRow(station, year == 2030 ? new(2030, 6, 10) : new(year, 12, 31), on ?? Usual, lat, Elevation: elevation))];

    private async Task Publish(params IReadOnlyList<DaysRow> rows)
    {
        var id = await _platform.Service<DeliverySealer>().Seal(await _platform.FillDays(Source, rows), "test", default);
        await _platform.Service<DeliveryPublisher>().Publish(id, "test", force: false, null, default);
    }

    private Task<HistoryAnswer> Ask(string from, string until, bool days = false, double lat = 48, double? elevation = 200) =>
        _platform.Service<PastWeather>().Answer(lat, 16, elevation, from, until, days, Language.En, default);

    private Task<long> Count(string from) => _platform.Scalar<long>($"select count(*) from {from}");

    private static string[] Codes(HistoryAnswer answer) => [.. answer.Notes.Select(n => n.Code)];

    [Fact]
    public async Task Each_year_has_its_row_and_the_running_one_does_not_count()
    {
        await Publish(Years("a", day => day == new DateOnly(2023, 2, 7) ? new(15.5, -20.5, 30, 12) : day.Year == 2030 ? new(40, 30, 99, 99) : Usual(day) with { Snow = 0 }));
        var answer = await Ask("02-01", "02-29");
        Assert.Equal((2020, 2029, 10), (answer.FirstYear, answer.LastYear, answer.Years.Count));
        Assert.Equal(Enumerable.Range(2020, 10), answer.Years.Select(y => y.Year));
        // 29 February is only there in a leap year.
        Assert.Equal([new(2024, 2, 29), new DateOnly(2025, 2, 28)], answer.Years.Skip(4).Take(2).Select(y => y.Until));

        var usual = answer.Years[5];
        Assert.Equal((5, -5, 21, 14, 0), (usual.TemperatureMax, usual.TemperatureMin, usual.RainAmount, usual.RainDays, usual.SnowDepth));
        Assert.Null(usual.Days);
        // The latest of the days with the same value.
        Assert.Equal(new(new(2025, 2, 28), 5), usual.Warmest);
        // 27 days with 3 degrees and one with 15.5.
        Assert.Equal((3.4, 12), (answer.Years[3].TemperatureMax, answer.Years[3].SnowDepth));

        var odd = new DateOnly(2023, 2, 7);
        Assert.Equal(new HistoryExtremes(new(odd, 15.5), new(odd, -20.5), new(odd, 30), new(odd, 12)), answer.Extremes);
        Assert.Equal((4.5, 40), (answer.Average.TemperatureMax, answer.RunningYear?.TemperatureMax));
        Assert.Equal(["years_of_history", "running_year"], Codes(answer));
        Assert.Contains("2030-06-10", answer.Notes[1].Text);
        Assert.Equal([Source], answer.Sources.Select(s => s.Key));
        Assert.Equal((10, "Station a"), (answer.Origins["snowDepth"].CompleteYears, answer.Origins["rainAmount"].Station));
    }

    [Fact]
    public async Task Days_over_the_turn_of_the_year_belong_to_the_year_in_which_they_begin()
    {
        await Publish(Years("a", day => Usual(day) with { Max = day.DayOfYear == 6 ? 20 : 1 }));
        var answer = await Ask("12-28", "01-06", days: true);
        Assert.Equal((new(2029, 12, 28), new(2030, 1, 6)), (answer.Years[^1].From, answer.Years[^1].Until));
        Assert.Equal(10, answer.Years[^1].Days!.Count);
        Assert.Equal(new(new(2030, 1, 6), 20), answer.Extremes.Warmest);
        Assert.Null(answer.RunningYear);
        Assert.Contains("running_year_missing", Codes(answer));
    }

    [Fact]
    public async Task The_29th_of_February_has_only_leap_years()
    {
        await Publish(Years("a"));
        var answer = await Ask("02-29", "02-29");
        Assert.Equal([2020, 2024, 2028], answer.Years.Select(y => y.Year));
        Assert.Equal(["years_of_history", "unknown_values"], Codes(answer));
    }

    [Fact]
    public async Task A_year_without_enough_days_has_no_average_but_extremes()
    {
        await Publish(Years("a", day => day switch
        {
            // Four of 31 days are one too many, and three are not.
            { Year: 2021, Month: 1, Day: <= 4 } => new(null, null, null),
            { Year: 2022, Month: 1, Day: <= 3 } => new(null, null, null),
            { Year: 2021, Month: 1, Day: 20 } => new(33, -33, 33),
            _ => Usual(day),
        }));
        var answer = await Ask("01-01", "01-31", days: true);
        var gap = answer.Years[1];
        Assert.Equal((null, null, null, null), (gap.TemperatureMax, gap.TemperatureMin, gap.RainAmount, gap.RainDays));
        Assert.Equal(33, answer.Extremes.Warmest?.Value);
        Assert.Equal(new(new(2021, 1, 1), null, null, null, null), gap.Days![0]);
        Assert.Equal(2, answer.Years[2].TemperatureMax);
        Assert.Equal(9, answer.Origins["temperatureMax"].CompleteYears);
        Assert.Contains("2021", Assert.Single(answer.Notes, n => n.Code == "incomplete_years").Text);

        // Of a few days none may be missing.
        Assert.Null((await Ask("01-04", "01-06")).Years[1].TemperatureMax);
        Assert.NotNull((await Ask("01-05", "01-07")).Years[1].TemperatureMax);
    }

    [Fact]
    public async Task Snow_that_was_not_reported_is_not_known()
    {
        await Publish(Years("a", day => Usual(day) with { Snow = day.Year switch { 2020 or 2021 or 2022 => 0, 2025 when day.Day == 3 => 7, _ => null } }));
        var snow = await Ask("01-01", "01-31");
        Assert.Equal([0, 0, 0, null, null, 7, null, null, null, null], snow.Years.Select(y => y.SnowDepth));
        Assert.Equal(new(new(2025, 1, 3), 7), snow.Extremes.DeepestSnow);
        Assert.DoesNotContain("incomplete_years", Codes(snow));
    }

    [Fact]
    public async Task The_nearest_station_that_knows_enough_years_speaks_for_a_place()
    {
        await Publish(
        [
            .. Years("near", lat: 48.01, first: 2024),
            .. Years("next", day => Usual(day) with { Max = 11, Rain = day.Year < 2027 ? null : 1 }, lat: 48.1),
            .. Years("far", day => Usual(day) with { Max = 22 }, lat: 48.2),
            .. Years("above", lat: 48, elevation: 900),
        ]);
        var answer = await Ask("03-01", "03-31");
        // The temperatures of one station, and the rain of another one.
        Assert.Equal(("next", "next", "far"), (answer.Origins["temperatureMax"].StationId, answer.Origins["temperatureMin"].StationId, answer.Origins["rainAmount"].StationId));
        Assert.Equal((11.1, 0), (answer.Origins["temperatureMax"].DistanceKm, answer.Origins["temperatureMax"].ElevationDifference));
        Assert.Equal("above", (await Ask("03-01", "03-31", elevation: 900)).Origins["temperatureMax"].StationId);

        var anywhere = await Ask("03-01", "03-31", elevation: null);
        Assert.Equal("above", anywhere.Origins["temperatureMax"].StationId);
        Assert.Contains("elevation_unknown", Codes(anywhere));

        var nothing = await Ask("03-01", "03-31", lat: 10);
        Assert.Empty(nothing.Origins);
        Assert.Equal(["unknown_values"], Codes(nothing));
        Assert.All(nothing.Years, y => Assert.Null(y.Warmest));
    }

    [Fact]
    public async Task With_less_than_enough_years_the_station_with_the_most_counts_and_two_are_too_few()
    {
        await Publish([.. Years("few", lat: 48.01, first: 2028), .. Years("some", lat: 48.1, first: 2026), .. Years("more", lat: 48.2, first: 2024)]);
        Assert.Equal(("more", 6), ((await Ask("03-01", "03-31")).Origins["temperatureMax"] is var o ? (o.StationId, o.CompleteYears) : default));
        await _platform.Execute("delete from weather.daily where external_id in ('some', 'more')");
        Assert.Empty((await Ask("03-01", "03-31")).Origins);
    }

    [Theory]
    [InlineData("06-01", "09-01", "at most 92 days")]
    [InlineData("02-30", "03-01", "'from' must be a month and a day such as 02-01.")]
    [InlineData("2030-02-01", "03-01", "'from' must be a month and a day such as 02-01.")]
    [InlineData("01-01", "tomorrow", "'until' must be a month and a day such as 02-01.")]
    public async Task Refuses_what_is_no_part_of_a_year(string from, string until, string reason)
    {
        _platform.Host.Clock.Ahead = TimeSpan.Zero;
        var refused = await _platform.Reader.GetAsync($"/api/v1/history?lat=48.123&lon=16&from={from}&until={until}");
        var text = await refused.Content.ReadAsStringAsync();
        Assert.Equal((HttpStatusCode.BadRequest, "invalid"), (refused.StatusCode, JsonDocument.Parse(text).RootElement.GetProperty("code").GetString()));
        Assert.Contains(reason, JsonDocument.Parse(text).RootElement.GetProperty("detail").GetString());
        Assert.DoesNotContain("48.123", text + _platform.Host.Log.All);
        Assert.Equal(92, (await Ask("06-01", "08-31", days: true)).Years[0].Days!.Count);
    }

    [Fact]
    public async Task A_person_publishes_the_first_delivery_and_the_service_the_next_ones()
    {
        var publisher = _platform.Service<HistoryPublisher>();
        await _platform.FillDays(Source, Years("a"));
        await publisher.PublishAll(default);
        Assert.Equal("checked", await _platform.Scalar<string>("select status from weather.delivery"));
        Assert.Empty((await Ask("03-01", "03-31")).Origins);
        await _platform.Service<DeliveryPublisher>().Publish(await _platform.Scalar<long>("select id from weather.delivery"), "test", force: false, null, default);

        // The last two years with some more days, and a value that the source corrected.
        var news = Years("a", day => day == new DateOnly(2029, 3, 5) ? new(19, 1, 0) : Usual(day), first: 2029);
        await _platform.FillDays(Source, news[0], news[1] with { Until = new(2030, 6, 14) });
        await publisher.PublishAll(default);
        Assert.Equal("published|service", await _platform.Scalar<string>("select status || '|' || decided_by from weather.delivery order by id desc limit 1"));
        var answer = await Ask("03-01", "03-31");
        Assert.Equal((10, 19, new DateOnly(2030, 6, 14)), (answer.Origins["temperatureMax"].CompleteYears, answer.Extremes.Warmest!.Value, answer.Origins["temperatureMax"].MeasuredUntil));
        // What nothing refers to any more is gone.
        Assert.Equal(11, await Count("weather.daily"));
        Assert.Equal(0, await Count("intake.daily"));
    }

    [Fact]
    public async Task The_service_stops_a_delivery_that_differs_and_a_person_rejects_it()
    {
        await Publish(Years("a"));
        // In Fahrenheit.
        await _platform.FillDays(Source, Years("a", day => Usual(day) with { Max = (day.Year - 2020) * 1.8 + 32 }, first: 2029));
        await _platform.Service<HistoryPublisher>().PublishAll(default);
        Assert.Equal("blocked", await _platform.Scalar<string>("select status from weather.delivery order by id desc limit 1"));
        Assert.Equal(9, (await Ask("03-01", "03-31")).Extremes.Warmest!.Value);

        await _platform.Service<DeliveryPublisher>().Reject(await _platform.Scalar<long>("select max(id) from weather.delivery"), "test", "Fahrenheit", default);
        Assert.Equal(11, await Count("weather.daily"));
    }

    [Fact]
    public async Task Impossible_values_and_years_that_are_too_old_are_left_out()
    {
        await Publish([.. Years("a", day => day == new DateOnly(2022, 7, 1) ? new(200, 1, 0) : Usual(day)), new DaysRow("a", new(2019, 12, 31), Usual)]);
        var years = await _platform.Scalar<int[]>("select array_agg(year order by year) from weather.daily");
        Assert.Equal([2020, 2021, .. Enumerable.Range(2023, 8)], years);

        // A year later the first one goes.
        _platform.Host.Clock.Ahead += TimeSpan.FromDays(365);
        await Publish([new DaysRow("a", new(2030, 12, 31), Usual), new DaysRow("a", new(2031, 6, 10), Usual)]);
        Assert.Equal(2021, await _platform.Scalar<int>("select min(year) from weather.daily"));
        Assert.Equal((2021, 2030), (await Ask("03-01", "03-31")) is var answer ? (answer.FirstYear, answer.LastYear) : default);
    }
}
