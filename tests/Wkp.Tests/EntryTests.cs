using Npgsql;

namespace Wkp.Tests;

/// <summary>What the database guarantees for the values that people enter, whoever writes them.</summary>
public sealed class EntryTests(Platform platform) : PlatformTests(platform), IAsyncLifetime
{
    private const string Somewhere = "st_makepoint(16.4, 48.2)::geography";

    public async ValueTask InitializeAsync() => await Platform.Execute($"""
        insert into weather.source (key, name, kind, license, license_url, license_checked_on, overdue_after_hours)
        values ('stations', 'Stations', 'typical', 'Example-1.0', 'https://license.example', '2026-01-01', 24) on conflict do nothing;
        insert into weather.point (source_key, external_id, kind, position) values ('stations', 'a', 'station', {Somewhere}) on conflict do nothing;
        insert into weather.revision (actor, action) values ('test', 'enter');
        """);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string Entry(
        string quantity = "temperature_max", string value = "31.5", string month = "9", string day = "null", string until = "null", string point = "null",
        string radius = "1000", string reason = "wrong", string origin = "a book") => $"""
        insert into weather.entry (id, point_id, position, radius_metres, month, day, valid_until, quantity, value, reason, origin, recorded_by, recorded_revision)
        values (gen_random_uuid(), {point}, {Somewhere}, {radius}, {month}, {day}, {until}, '{quantity}', '{value}', '{reason}', '{origin}', 'test',
          (select max(id) from weather.revision))
        """;

    private static string AtPoint(string quantity, string value = "1") =>
        Entry(quantity, value, point: "(select id from weather.point where external_id = 'a')", radius: "null");

    [Fact]
    public async Task Hold_for_a_month_or_for_a_day()
    {
        await Platform.Execute(Entry());
        await Platform.Execute(Entry("condition", "\"rain\"", month: "null", day: "'2027-01-02'", until: "'2027-01-01'"));
    }

    [Fact]
    public async Task Of_the_wrong_kind_are_refused()
    {
        string[] wrong =
        [
            Entry(month: "13"), Entry(month: "null"), Entry(day: "'2027-01-02'", until: "'2027-01-02'"),
            Entry("gust_max"), Entry("sunshine_hours", month: "null", day: "'2027-01-02'", until: "'2027-01-02'"),
            Entry(month: "null", day: "'2027-01-02'"), Entry(month: "null", day: "'2027-01-02'", until: "'2027-01-03'"),
            Entry(value: "\"warm\""), Entry("condition", "3", month: "null", day: "'2027-01-02'", until: "'2027-01-02'"),
            Entry(radius: "0"), Entry(radius: "50001"), Entry(reason: ""), Entry(origin: ""),
        ];
        foreach (var sql in wrong)
        {
            await Refused(PostgresErrorCodes.CheckViolation, sql);
        }
    }

    [Fact]
    public async Task Need_a_place_where_they_hold() =>
        await Refused(PostgresErrorCodes.CheckViolation, Entry(radius: "null"));

    [Fact]
    public async Task Are_retracted_and_never_changed()
    {
        await Platform.Execute(AtPoint("rain_amount"));
        await Refused(PostgresErrorCodes.UniqueViolation, AtPoint("rain_amount", "2"));
        const string Mine = "where quantity = 'rain_amount' and retracted_by is null";
        await Refused(PostgresErrorCodes.RestrictViolation, $"update weather.entry set value = '2' {Mine}");
        await Refused(PostgresErrorCodes.RestrictViolation, $"delete from weather.entry {Mine}");
        await Refused(PostgresErrorCodes.RestrictViolation, "truncate weather.entry cascade");

        const string Retract = "update weather.entry set retracted_by = 'test', retracted_revision = (select max(id) from weather.revision)";
        await Refused(PostgresErrorCodes.RestrictViolation, $"{Retract}, value = '2' {Mine}");
        await Platform.Execute($"{Retract} {Mine}");
        await Refused(PostgresErrorCodes.RestrictViolation, "update weather.entry set retracted_by = null, retracted_revision = null where quantity = 'rain_amount'");
        await Platform.Execute(AtPoint("rain_amount", "2"));
        Assert.Equal("1,2", await Platform.Scalar<string>("select string_agg(value::text, ',' order by value::text) from weather.entry where quantity = 'rain_amount'"));
    }

    [Fact]
    public async Task Outlive_the_source_of_their_point()
    {
        await Platform.Execute($"insert into weather.point (source_key, external_id, kind, position) values ('stations', 'b', 'station', {Somewhere})");
        await Platform.Execute(Entry("sunshine_hours", "8", point: "(select id from weather.point where external_id = 'b')", radius: "null"));
        await Platform.Execute("delete from weather.point where external_id = 'b'");
        Assert.True(await Platform.Scalar<bool>("select point_id is null and st_x(position::geometry) = 16.4 from weather.entry where quantity = 'sunshine_hours'"));
    }

    private async Task Refused(string state, string sql) =>
        Assert.Equal(state, (await Assert.ThrowsAsync<PostgresException>(() => Platform.Execute(sql))).SqlState);
}
