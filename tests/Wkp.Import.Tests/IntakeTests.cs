using Npgsql;
using Testcontainers.PostgreSql;

namespace Wkp.Import.Tests;

/// <summary>The schema of the repository and a role with nothing but the rights of <c>importer-role.sql</c>.</summary>
public sealed class Database : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("imresamu/postgis:18-3.6.1-alpine3.23").Build();

    internal string Owner => _container.GetConnectionString();

    internal string Importer => new NpgsqlConnectionStringBuilder(Owner) { Username = "wkp_importer", Password = "importer" }.ConnectionString;

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        foreach (var migration in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "migrations")).Order(StringComparer.Ordinal))
        {
            await Execute(Owner, await File.ReadAllTextAsync(migration));
        }

        await Execute(Owner, "create role wkp_importer login password 'importer'");

        // Through psql, because the script takes the role as a variable of psql.
        await _container.CopyAsync(await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "importer-role.sql")), "/tmp/importer-role.sql");
        var owner = new NpgsqlConnectionStringBuilder(Owner);
        var grants = await _container.ExecAsync(
            ["psql", "-v", "ON_ERROR_STOP=1", "-v", "importer=wkp_importer", "-U", owner.Username!, "-d", owner.Database!, "-f", "/tmp/importer-role.sql"]);
        Assert.True(grants.ExitCode == 0, grants.Stderr);
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    internal static async Task Execute(string connectionString, string sql)
    {
        await using var source = NpgsqlDataSource.Create(connectionString);
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    internal async Task<T> Read<T>(string sql)
    {
        await using var source = NpgsqlDataSource.Create(Owner);
        await using var command = source.CreateCommand(sql);
        return (T)(await command.ExecuteScalarAsync())!;
    }
}

public sealed class IntakeTests(Database database) : IClassFixture<Database>
{
    private static readonly Delivery Delivery = new("ghcn-daily", "2016-2025", DateTimeOffset.UtcNow);

    private static Typical Typical(string quantity) => new(quantity, [.. Enumerable.Range(1, 12).Select(m => m + 0.5f)], 2016, 2025, 9);

    [Fact]
    public async Task Delivers_with_the_rights_of_an_import_tool_only()
    {
        var (id, points, values) = await Intake.Deliver(database.Importer, Delivery, new Station[]
        {
            new("a", "A", 48.5, 16.25, 201, [Typical("rain_amount"), Typical("temperature_max")]),
            new("b", null, 1, 2, null, [Typical("rain_amount")]),
        });
        Assert.Equal((2, 3), (points, values));
        Assert.Equal("ghcn-daily|2016-2025|2|3|t", await database.Read<string>(
            $"select concat_ws('|', source_key, release, point_count, value_count, completed_at is not null) from intake.delivery where id = {id}"));
        Assert.Equal("a|A|48.5|16.25|201,b|1|2", await database.Read<string>(
            $"select string_agg(concat_ws('|', external_id, name, lat, lon, elevation), ',' order by external_id) from intake.point where delivery_id = {id}"));
        Assert.Equal("1.5|12.5|2016|2025|9", await database.Read<string>(
            $"select concat_ws('|', months[1], months[12], from_year, until_year, years) from intake.typical where delivery_id = {id} and external_id = 'b'"));
    }

    [Fact]
    public async Task A_delivery_that_fails_leaves_nothing_behind()
    {
        var before = await database.Read<long>("select count(*) from intake.delivery");
        Station twice = new("a", "A", 1, 2, null, []);
        await Assert.ThrowsAsync<PostgresException>(() => Intake.Deliver(database.Importer, Delivery, [twice, twice]));
        await Assert.ThrowsAsync<InvalidDataException>(() => Intake.Deliver(database.Importer, Delivery, Array.Empty<Station>()));
        Assert.Equal(before, await database.Read<long>("select count(*) from intake.delivery"));
    }

    [Fact]
    public async Task Delivers_a_forecast_once()
    {
        Assert.Null(await Intake.Newest(database.Importer, EcmwfOpenData.Key));
        var issued = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
        var (id, points, _) = await Intake.Deliver(database.Importer, new(EcmwfOpenData.Key, "r", issued.AddHours(8), issued), new ForecastPoint[]
        {
            new("a", "grid_cell", null, 48.5, 16.25, 201, new(2026, 7, 1), ["rain", null], [20.5f, null], [10, 11], [0.25f, 1], [0, 2.5f], [null, null]),
        });
        Assert.Equal(1, points);
        Assert.Equal("2026-07-01|{rain,NULL}|{20.5,NULL}|{10,11}|{0.25,1}|{0,2.5}|{NULL,NULL}", await database.Read<string>(
            "select concat_ws('|', first_day, condition, temperature_max, temperature_min, rain_probability, rain_amount, gust_max) "
            + $"from intake.forecast where delivery_id = {id}"));
        Assert.Equal(issued, await Intake.Newest(database.Importer, EcmwfOpenData.Key));
        Assert.Null(await Intake.Newest(database.Importer, DwdMosmix.Key));
    }

    [Fact]
    public async Task Delivers_days_and_learns_which_years_are_there()
    {
        Assert.Empty(await Intake.KnownYears(database.Importer, GhcnDays.Key));
        const short No = DaysOfYear.Unknown;
        var (id, points, values) = await Intake.Deliver(
            database.Importer, new(GhcnDays.Key, "2026-07-01", DateTimeOffset.UtcNow), new Station[] { new("a", "A", 48.5, 16.25, 201, []) },
            new DaysOfYear[] { new("a", 2025, [[-15, No, 20], [], [No, 0], [13]]), new("a", 2026, [[1], [], [], []]) });
        Assert.Equal((1, 2), (points, values));
        Assert.Equal("{-15,NULL,20}|{}|{NULL,0}|{13}", await database.Read<string>(
            $"select concat_ws('|', temperature_max, temperature_min, rain_amount, snow_depth) from intake.daily where delivery_id = {id} and year = 2025"));

        await Database.Execute(database.Owner, """
            with d as (insert into weather.delivery (source_key, release, retrieved_at) values ('ghcn-days', 'r', now()) returning id)
            insert into weather.daily_year (source_key, year, delivery_id) select 'ghcn-days', 2025, id from d
            """);
        Assert.Equal([2025], await Intake.KnownYears(database.Importer, GhcnDays.Key));
    }

    [Theory]
    [InlineData("select from weather.daily")]
    [InlineData("delete from intake.daily")]
    [InlineData("select from weather.source")]
    [InlineData("insert into weather.revision (actor, action) values ('x', 'import')")]
    [InlineData("delete from intake.delivery")]
    [InlineData("update intake.point set lat = 0")]
    [InlineData("delete from intake.forecast")]
    [InlineData("select from weather.forecast")]
    public async Task An_import_tool_cannot_touch_anything_else(string sql)
    {
        var refused = await Assert.ThrowsAsync<PostgresException>(() => Database.Execute(database.Importer, sql));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }
}
