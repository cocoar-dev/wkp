using System.Net;
using Wkp.Platform.Climate;
using Wkp.Platform.Forecasts;
using Wkp.Platform.Store;

namespace Wkp.Tests;

public sealed class ClimateTests(Platform platform) : PlatformTests(platform), IAsyncLifetime
{
    private static readonly float[] Rising = [.. Enumerable.Range(1, 12).Select(m => (float)m)];

    public async ValueTask InitializeAsync()
    {
        if (await Platform.Scalar<long>("select count(*) from weather.delivery") > 0)
        {
            return;
        }

        // One degree of latitude is about 111 km.
        await Platform.Publish("dwd-climat",
            new Row("temperature_max", 0, "valley", 48, 16, 200) { Months = Rising },
            new Row("rain_day_share", 0.25f, "valley", 48, 16, 200),
            new Row("temperature_max", 30, "peak", 48.05, 16, 1500),
            new Row("sunshine_hours", 6, "old", 48.01, 16, 200) { From = 1991, Until = 2010, Years = 20 },
            new Row("rain_amount", 300, "unknown_height", 48.02, 16, null),
            new Row("temperature_max", 26, "alone", 10, 10, 0) { Years = 7 },
            new Row("temperature_max", 25, "far", 10.4, 10, 0) { Years = 8 },
            new Row("temperature_max", 24, "too_far", 20.5, 10, 0));
        await Platform.Publish("ghcn-daily",
            new Row("sunshine_hours", 8, "new", 48.3, 16, 200),
            new Row("rain_day_share", 0.9f, "beside", 48.1, 16, 200));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static DateOnly NextYear(int month, int day) => new(DateTime.UtcNow.Year + 1, month, day);

    private Task<WeatherAnswer> Weather(DateOnly from, DateOnly until, string more = "") =>
        Get<WeatherAnswer>($"weather?lat=48&lon=16&elevation=210&from={from:yyyy-MM-dd}&until={until:yyyy-MM-dd}{more}");

    [Fact]
    public async Task Each_value_is_from_the_best_station_and_says_from_which()
    {
        var year = await Get<ClimateAnswer>("climate?lat=48&lon=16&elevation=210");
        Assert.Equal(Rising.Select(v => (double?)v), year.Months.Select(m => m.Values.TemperatureMax));
        Assert.Equal(["rainDayShare", "sunshineHours", "temperatureMax"], year.Origins.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new Origin(OriginKind.Measured, "dwd-climat", "Station valley", "valley", 48, 16, 0, 200, -10, Platform.Recent.From, Platform.Recent.Until, 10, true), year.Origins["temperatureMax"]);
        // Recent years further away are better than old ones beside.
        Assert.Equal(("Station new", 8d), (year.Origins["sunshineHours"].Station, year.Months[0].Values.SunshineHours));
        Assert.InRange(year.Origins["sunshineHours"].DistanceKm, 33, 34);
        // Nobody knows whether the only station with the amount of rain is at the same height.
        Assert.Null(year.Months[0].Values.RainAmount);
        Assert.Null(year.Months[0].Values.Traits.HeavyRain);
        Assert.Equal(["typical_only", "unknown_values"], year.Notes.Select(n => n.Code));
        Assert.Equal(["dwd-climat", "ghcn-daily"], year.Sources.Select(s => s.Key));
        Assert.All(year.Sources, s => Assert.NotNull(s.Modification));
        Assert.Equal("Europe/Vienna", year.Place.TimeZone);
    }

    [Fact]
    public async Task What_is_unknown_is_missing_and_not_zero()
    {
        using var raw = System.Text.Json.JsonDocument.Parse(await Reader.GetStringAsync("/api/v1/climate?lat=48&lon=16&elevation=210"));
        Assert.False(raw.RootElement.GetProperty("months")[0].GetProperty("values").TryGetProperty("rainAmount", out _));

        var nothing = await Get<ClimateAnswer>("climate?lat=-60&lon=-140");
        Assert.All(nothing.Months, m => Assert.Equal((null, null), (m.Values.TemperatureMax, m.Values.Text)));
        Assert.Equal(["unknown_values"], nothing.Notes.Select(n => n.Code));
        Assert.Empty(nothing.Sources);
    }

    [Fact]
    public async Task Without_an_elevation_the_nearest_station_counts_and_a_note_warns()
    {
        var peak = await Get<ClimateAnswer>("climate?lat=48.05&lon=16");
        Assert.Equal(("Station peak", 1500, null), (peak.Origins["temperatureMax"].Station, peak.Origins["temperatureMax"].Elevation, peak.Origins["temperatureMax"].ElevationDifference));
        Assert.Equal(300, peak.Months[0].Values.RainAmount);
        Assert.Contains(peak.Notes, n => n.Code == "elevation_unknown");
        Assert.Equal("Station valley", (await Get<ClimateAnswer>("climate?lat=48.05&lon=16&elevation=250")).Origins["temperatureMax"].Station);
    }

    [Theory]
    // Too few years at the nearest station.
    [InlineData(10, "Station far")]
    // 50 km are the limit.
    [InlineData(20, null)]
    public async Task Takes_no_station_that_says_too_little(double lat, string? station) => Assert.Equal(
        station, (await Get<ClimateAnswer>(FormattableString.Invariant($"climate?lat={lat}&lon=10"))).Origins.GetValueOrDefault("temperatureMax")?.Station);

    [Fact]
    public async Task Old_years_count_when_there_are_no_others()
    {
        var answer = await Get<ClimateAnswer>("climate?lat=47.7&lon=16&elevation=210&lang=de");
        Assert.Equal((1991, 2010, false), (answer.Origins["sunshineHours"].FromYear, answer.Origins["sunshineHours"].UntilYear, answer.Origins["sunshineHours"].Recent));
        Assert.Contains(answer.Notes, n => n.Code == "older_years" && n.Text.Contains("die Sonnenstunden", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_months_of_a_period_count_by_their_days()
    {
        var answer = await Weather(NextYear(5, 22), NextYear(6, 30));
        // 10 days of May with 5 degrees and 30 of June with 6.
        Assert.Equal(5.8, answer.Typical!.Values.TemperatureMax);
        Assert.Equal((NextYear(5, 22), NextYear(6, 30)), (answer.Typical!.From, answer.Typical!.Until));
        Assert.Equal("Cold, often sunny, occasional rain.", answer.Typical!.Values.Text);
        Assert.Equal("Kalt, oft sonnig, gelegentlich Regen.", (await Weather(NextYear(5, 22), NextYear(6, 30), "&lang=de")).Typical!.Values.Text);
        Assert.DoesNotContain(answer.Notes, n => n.Code is "forecast_missing" or "past_days_left_out");
    }

    [Fact]
    public async Task Days_that_are_over_are_left_out()
    {
        var today = PlaceTime.Today("Europe/Vienna", DateTimeOffset.UtcNow);
        var answer = await Weather(today.AddDays(-3), today.AddDays(3));
        Assert.Equal((today, today.AddDays(3)), (answer.Typical!.From, answer.Typical!.Until));
        Assert.Equal(["past_days_left_out", "forecast_missing", "typical_only", "unknown_values"], answer.Notes.Select(n => n.Code));
        await Fails(await Reader.GetAsync($"/api/v1/weather?lat=48&lon=16&from={today.AddDays(-3):yyyy-MM-dd}&until={today.AddDays(-1):yyyy-MM-dd}"), HttpStatusCode.BadRequest, "period_past");
    }

    [Fact]
    public async Task A_period_has_at_most_62_days()
    {
        Assert.Equal(NextYear(8, 31), (await Weather(NextYear(7, 1), NextYear(8, 31))).Typical!.Until);
        await Fails(await Reader.GetAsync($"/api/v1/weather?lat=48&lon=16&from={NextYear(7, 1):yyyy-MM-dd}&until={NextYear(9, 1):yyyy-MM-dd}"), HttpStatusCode.BadRequest, "invalid");
    }

    [Fact]
    public void Today_is_the_day_at_the_place()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 30, 0, TimeSpan.Zero);
        Assert.Equal(new(2026, 6, 2), PlaceTime.Today(PlaceTime.Zone(-36.85, 174.76), now));
        Assert.Equal(new(2026, 5, 31), PlaceTime.Today("Pacific/Pago_Pago", now.AddHours(-2)));
    }

    [Theory]
    [InlineData(0, 3, 20, 12.1)]
    [InlineData(48.2, 6, 21, 16.1)]
    [InlineData(48.2, 12, 21, 8.4)]
    [InlineData(69.65, 6, 21, 24)]
    [InlineData(69.65, 12, 21, 0)]
    [InlineData(-33.9, 12, 21, 14.4)]
    [InlineData(90, 6, 21, 24)]
    [InlineData(-90, 6, 21, 0)]
    public void The_day_is_as_long_as_the_sun_is_up(double lat, int month, int day, double hours) => Assert.Equal(hours, Sun.Hours(lat, new(2027, month, day)), 0.15);

    [Theory]
    // By the tables of the observatories, to the minute.
    [InlineData(48.21, 16.37, "Europe/Vienna", "2026-12-23", "2026-12-23T07:43+01:00", "2026-12-23T16:04+01:00")]
    [InlineData(-36.85, 174.76, "Pacific/Auckland", "2026-12-24", "2026-12-24T06:00+13:00", "2026-12-24T20:41+13:00")]
    // The sun sets after midnight here, and the clocks are a day ahead of the sun there.
    [InlineData(64.15, -21.94, "Atlantic/Reykjavik", "2026-06-21", "2026-06-21T02:55+00:00", "2026-06-22T00:04+00:00")]
    [InlineData(1.87, -157.4, "Pacific/Kiritimati", "2026-06-21", "2026-06-21T06:23+14:00", "2026-06-21T18:40+14:00")]
    public void The_sun_rises_and_sets(double lat, double lon, string zone, string day, string rise, string set)
    {
        var times = Sun.Times(new(lat, lon, null, zone), DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture))!.Value;
        Assert.InRange((times.Rise - DateTimeOffset.Parse(rise, System.Globalization.CultureInfo.InvariantCulture)).TotalMinutes, -2, 2);
        Assert.InRange((times.Set - DateTimeOffset.Parse(set, System.Globalization.CultureInfo.InvariantCulture)).TotalMinutes, -2, 2);
        Assert.Equal(DateTimeOffset.Parse(rise, System.Globalization.CultureInfo.InvariantCulture).Offset, times.Rise.Offset);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(12)]
    public void Some_days_have_no_sunrise(int month) => Assert.Null(Sun.Times(new(69.65, 18.96, null, "Europe/Oslo"), new(2026, month, 21)));

    [Theory]
    [InlineData(-0.1, 1.9, 0.09, 20d, "Freezing, hardly any sun, hardly any rain.")]
    [InlineData(0d, 2d, 0.1, 20d, "Cold, little sun, rarely rain.")]
    [InlineData(8d, 4d, 0.25, 20d, "Cool, sunny at times, occasional rain.")]
    [InlineData(15d, 6d, 0.4, 20d, "Mild, often sunny, frequent rain.")]
    [InlineData(22d, 9d, 0.6, 20d, "Warm, mostly very sunny, rain on most days.")]
    [InlineData(28d, 9d, 0.44, 200d, "Hot, mostly very sunny, frequent rain, often heavy.")]
    [InlineData(34d, null, null, 200d, "Very hot.")]
    [InlineData(null, null, 0d, 0d, "Hardly any rain.")]
    [InlineData(null, null, null, null, null)]
    public void Numbers_become_words(double? temperature, double? sun, double? share, double? amount, string? text) =>
        Assert.Equal(text, Traits.Sentence(Traits.Of(temperature, sun, share, amount), Language.En));

    [Fact]
    public void Every_step_and_quantity_has_words_in_both_languages()
    {
        foreach (var language in Enum.GetValues<Language>())
        {
            Assert.All(Traits.Steps.Temperature, s => Assert.NotNull(Traits.Sentence(new(s.Key, null, null, null), language)));
            Assert.All(Traits.Steps.Sun, s => Assert.NotNull(Traits.Sentence(new(null, s.Key, null, null), language)));
            Assert.All(Traits.Steps.Rain, s => Assert.NotNull(Traits.Sentence(new(null, null, s.Key, true), language)));
            Assert.NotEmpty(Notes.Unknown(Quantity.All, language).Text);
        }
    }
}
