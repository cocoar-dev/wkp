using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Cocoar.Configuration.Providers;
using Cocoar.Configuration.Testing;
using Wkp.Platform.Climate;
using Wkp.Platform.Hosting;
using Wkp.Platform.Identity;
using Wkp.Platform.Importing;
using Wkp.Tests;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using Npgsql;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(DatabaseServer))]

namespace Wkp.Tests;

/// <summary>One PostGIS for all tests. Each test class gets a database of its own.</summary>
public sealed class DatabaseServer : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("imresamu/postgis:18-3.6.1-alpine3.23").Build();

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    public string Name(string database) =>
        new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = database, MaxPoolSize = 20 }.ConnectionString;

    public async Task Create(string database)
    {
        await using var source = NpgsqlDataSource.Create(_container.GetConnectionString());
        await using var command = source.CreateCommand($"create database {database}");
        await command.ExecuteNonQueryAsync();
    }

    public static string NewName() => $"test_{Guid.NewGuid():N}";
}

public sealed class TestClock : TimeProvider
{
    public TimeSpan Ahead { get; set; }

    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + Ahead;
}

public sealed class LogLines : ILogEventSink
{
    private static readonly MessageTemplateTextFormatter Format = new("{Level} {Message:lj} {Properties} {Exception}");
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

    public string All => string.Join('\n', _lines);

    public void Emit(LogEvent logEvent)
    {
        using var line = new StringWriter();
        Format.Format(logEvent, line);
        _lines.Enqueue(line.ToString());
    }
}

/// <summary>The service with real token validation. Only the keys of the identity provider are ours.</summary>
public class PlatformHost(string connection, string environment = "Production") : WebApplicationFactory<Program>
{
    public const string Issuer = "https://id.example";
    public const string Audience = "wkp";
    private static readonly RsaSecurityKey Key = new(RSA.Create(2048)) { KeyId = "test" };

    public TestClock Clock { get; } = new();

    public LogLines Log { get; } = new();

    public AuthSettings Auth { get; init; } = new() { Authority = Issuer, Audience = Audience };

    public LoadSettings Load { get; init; } = new();

    public Action<IServiceCollection> Configure { get; init; } = _ => { };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ILogEventSink>().AddSingleton<ILogEventSink>(Log);
            services.AddSingleton<TimeProvider>(Clock);
            services.ConfigureAll<JwtBearerOptions>(o => o.Configuration = new OpenIdConnectConfiguration { Issuer = Issuer, SigningKeys = { Key } });
            Configure(services);
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        using var settings = CocoarTestConfiguration.AppendConfiguration(rule =>
        [
            rule.For<ConnectionStrings>().FromStatic(_ => new ConnectionStrings { Weather = connection }),
            rule.For<AuthSettings>().FromStatic(_ => Auth),
            rule.For<LoadSettings>().FromStatic(_ => Load),
        ]);
        return base.CreateHost(builder);
    }

    public HttpClient User(params string[] permissions) => WithToken(Token(permissions));

    public HttpClient WithToken(string token)
    {
        var client = CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new("https://localhost") });
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    /// <summary>What an agent connects with.</summary>
    /// <param name="version">Of the protocol. The newest one if missing.</param>
    public async Task<McpClient> Agent(HttpClient client, string? version = null) => await McpClient.CreateAsync(
        new HttpClientTransport(new() { Endpoint = new("https://localhost/mcp"), TransportMode = HttpTransportMode.StreamableHttp }, client),
        new() { ProtocolVersion = version });

    public static string Token(
        string[] permissions, string issuer = Issuer, string audience = Audience, TimeSpan? lifetime = null, SigningCredentials? credentials = null,
        string access = "{}", string user = "u1")
    {
        var expires = DateTime.UtcNow + (lifetime ?? TimeSpan.FromMinutes(5));
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            NotBefore = expires.AddHours(-1),
            IssuedAt = expires.AddHours(-1),
            Expires = expires,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = user,
                ["name"] = "Test Editor",
                ["permission"] = permissions.Select(p => $"wkp:{p}").ToArray(),
                ["resource_access"] = JsonDocument.Parse(access).RootElement,
            },
            SigningCredentials = credentials ?? new(Key, SecurityAlgorithms.RsaSha256),
        });
    }

    public async Task<HttpResponseMessage> WaitUntilReady()
    {
        using var client = CreateClient();
        for (var attempt = 0; ; attempt++)
        {
            var response = await client.GetAsync("/health/ready");
            if (response.IsSuccessStatusCode || attempt == 200)
            {
                return response;
            }

            await Task.Delay(100);
        }
    }
}

/// <summary>A running service with a store that knows no weather yet.</summary>
public sealed class Platform(DatabaseServer server) : IAsyncLifetime
{
    private NpgsqlDataSource _database = null!;

    public PlatformHost Host { get; private set; } = null!;

    public string ConnectionString { get; private set; } = null!;

    public HttpClient Editor { get; private set; } = null!;

    public HttpClient Reader { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var name = DatabaseServer.NewName();
        await server.Create(name);
        ConnectionString = server.Name(name);
        _database = NpgsqlDataSource.Create(ConnectionString);
        Host = new(ConnectionString);
        Assert.Equal(HttpStatusCode.OK, (await Host.WaitUntilReady()).StatusCode);
        Editor = Host.User("edit");
        Reader = Host.User("read");
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        await _database.DisposeAsync();
    }

    public T Service<T>() where T : notnull => Host.Services.GetRequiredService<T>();

    public async Task<T> Scalar<T>(string sql)
    {
        await using var command = _database.CreateCommand(sql);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    public async Task Execute(string sql)
    {
        await using var command = _database.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>What an import leaves behind for a source: what it says of itself, and a published delivery of the given age.</summary>
    public async Task Deliver(string source, string kind, double ageHours, double? issuedHours = null, string release = "r1") => await Execute($"""
        insert into weather.source (key, name, kind, license, license_url, attribution, license_checked_on, overdue_after_hours)
        values ('{source}', 'Source {source}', '{kind}', 'Example-1.0', 'https://license.example', 'Data: {source}', '2026-01-01', 24)
        on conflict do nothing;
        with revision as (insert into weather.revision (actor, action) values ('test', 'import') returning id)
        insert into weather.delivery (source_key, release, issued_at, retrieved_at, status, published_revision)
        select '{source}', '{release}', now() - {(issuedHours is { } hours ? Hours(hours) : "null::interval")}, now() - {Hours(ageHours)}, 'published', id from revision
        """);

    /// <summary>What an import tool leaves in the intake.</summary>
    /// <param name="series">The quantity, the station with its position and elevation, the same value for every month, and the years.</param>
    /// <returns>The identifier in the intake.</returns>
    internal async Task<long> Fill(string source, params IReadOnlyList<Row> series)
    {
        var id = await Scalar<long>($"insert into intake.delivery (source_key, release, tool, retrieved_at) values ('{source}', 'r', 'test', now()) returning id");
        foreach (var (station, rows) in series.GroupBy(s => s.Station).Select(g => (g.Key, g.ToList())))
        {
            var (lat, lon, elevation) = (rows[0].Lat, rows[0].Lon, rows[0].Elevation);
            await Execute(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"""
                insert into intake.point (delivery_id, external_id, kind, name, lat, lon, elevation)
                values ({id}, '{station}', 'station', 'Station {station}', {lat}, {lon}, {(elevation is { } metres ? metres : (object)"null")})
                """));
            foreach (var row in rows)
            {
                var months = string.Join(',', (row.Months ?? [.. Enumerable.Repeat(row.Value, 12)]).Select(m => m.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                await Execute($"""
                    insert into intake.typical (delivery_id, external_id, quantity, months, from_year, until_year, years)
                    values ({id}, '{station}', '{row.Quantity}', string_to_array('{months}', ',')::real[],
                      {row.From ?? Recent.From}, {row.Until ?? Recent.Until}, {row.Years})
                    """);
            }
        }

        await Execute($"""
            update intake.delivery set completed_at = now(), point_count = (select count(*) from intake.point where delivery_id = {id}),
              value_count = (select count(*) from intake.typical where delivery_id = {id}) where id = {id}
            """);
        return id;
    }

    /// <summary>What an import tool of a forecast leaves in the intake.</summary>
    /// <param name="ageHours">How long ago the source computed it, by the clock of the service.</param>
    internal async Task<long> FillForecast(string source, double ageHours, params IReadOnlyList<ForecastRow> rows)
    {
        var issued = Host.Clock.GetUtcNow().AddHours(-ageHours);
        var id = await Scalar<long>(
            $"insert into intake.delivery (source_key, release, tool, retrieved_at, issued_at) values ('{source}', 'r', 'test', '{issued:O}', '{issued:O}') returning id");
        foreach (var row in rows)
        {
            await Execute(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"""
                insert into intake.point (delivery_id, external_id, kind, name, lat, lon, elevation)
                values ({id}, '{row.Point}', '{(row.IsGrid ? "grid_cell" : "forecast_place")}', '{row.Point}', {row.Lat}, {row.Lon}, {row.Elevation});
                insert into intake.forecast (delivery_id, external_id, first_day, condition, temperature_max, temperature_min, rain_probability, rain_amount, gust_max)
                values ({id}, '{row.Point}', '{row.FirstDay ?? Today:yyyy-MM-dd}', {Array(row.Condition)}, {Array(row.Max)}, {Array(row.Min)}, {Array(row.Probability)}, {Array(row.Amount)},
                  {Array(row.Gust)})
                """));
        }

        await Execute($"update intake.delivery set completed_at = now(), point_count = {rows.Count}, value_count = {rows.Count} where id = {id}");
        return id;

        static string Array<T>(T[] values) => $"'{{{string.Join(',', values.Select(v => v is null ? "NULL" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)))}}}'";
    }

    /// <summary>What an import tool of measured days leaves in the intake.</summary>
    internal async Task<long> FillDays(string source, params IReadOnlyList<DaysRow> rows)
    {
        var id = await Scalar<long>(
            $"insert into intake.delivery (source_key, release, tool, retrieved_at) values ('{source}', 'r', 'test', '{Host.Clock.GetUtcNow():O}') returning id");
        var stations = rows.DistinctBy(r => r.Station).ToList();
        foreach (var row in stations)
        {
            await Execute(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"""
                insert into intake.point (delivery_id, external_id, kind, name, lat, lon, elevation)
                values ({id}, '{row.Station}', 'station', 'Station {row.Station}', {row.Lat}, {row.Lon}, {row.Elevation})
                """));
        }

        foreach (var row in rows)
        {
            var days = Enumerable.Range(0, row.Until.DayOfYear).Select(day => row.On(new DateOnly(row.Until.Year, 1, 1).AddDays(day))).ToList();
            await Execute($"""
                insert into intake.daily (delivery_id, external_id, year, temperature_max, temperature_min, rain_amount, snow_depth)
                values ({id}, '{row.Station}', {row.Until.Year}, {Array(days.Select(d => d.Max * 10))}, {Array(days.Select(d => d.Min * 10))},
                  {Array(days.Select(d => d.Rain * 10))}, {Array(days.Select(d => d.Snow))})
                """);
        }

        await Execute($"update intake.delivery set completed_at = now(), point_count = {stations.Count}, value_count = {rows.Count} where id = {id}");
        return id;

        static string Array(IEnumerable<double?> values) => $"'{{{string.Join(',', values.Select(v => v is { } known ? $"{Math.Round(known):0}" : "NULL"))}}}'";
    }

    /// <summary>Delivers a forecast and lets the service decide about it.</summary>
    internal async Task Forecast(string source, double ageHours, params IReadOnlyList<ForecastRow> rows)
    {
        await FillForecast(source, ageHours, rows);
        await Service<ForecastPublisher>().PublishAll(default);
    }

    /// <summary>Where all positions of the tests are.</summary>
    internal DateOnly Today => PlaceTime.Today("Europe/Vienna", Host.Clock.GetUtcNow());

    /// <summary>The last ten complete years.</summary>
    internal static (int From, int Until) Recent => (DateTime.UtcNow.Year - 10, DateTime.UtcNow.Year - 1);

    /// <summary>Delivers, seals and publishes with the code of the service.</summary>
    internal async Task<long> Publish(string source, params IReadOnlyList<Row> series)
    {
        var id = await Service<DeliverySealer>().Seal(await Fill(source, series), "test", default);
        await Service<DeliveryPublisher>().Publish(id, "test", force: false, null, default);
        return id;
    }

    private static string Hours(double hours) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{hours} * interval '1 hour'");
}

/// <summary>One quantity at one station.</summary>
internal sealed record Row(string Quantity, float Value, string Station = "a", double Lat = 48, double Lon = 16, double? Elevation = 200)
{
    /// <summary>January to December. Without them every month has the same value.</summary>
    public float[]? Months { get; init; }

    public int? From { get; init; }

    public int? Until { get; init; }

    public int Years { get; init; } = 10;
}

/// <summary>The forecast of eleven days for a point.</summary>
/// <param name="Warmest">Of the first day. Each further one is a degree warmer.</param>
internal sealed record ForecastRow(string Point, float Warmest = 20, double Lat = 48, double Lon = 16, double Elevation = 200, bool IsGrid = false)
{
    private const int Days = 11;

    public DateOnly? FirstDay { get; init; }

    public string?[] Condition { get; init; } = Same<string?>("rain");

    public float?[] Max { get; init; } = [.. Enumerable.Range(0, Days).Select(day => (float?)(Warmest + day))];

    public float?[] Min { get; init; } = [.. Enumerable.Range(0, Days).Select(day => (float?)(Warmest + day - 10))];

    public float?[] Probability { get; init; } = Same<float?>(0.4f);

    public float?[] Amount { get; init; } = Same<float?>(2.5f);

    public float?[] Gust { get; init; } = Same<float?>(12);

    /// <summary>A value that the source does not have.</summary>
    public static float?[] Unknown { get; } = new float?[Days];

    public static T[] Same<T>(T value) => [.. Enumerable.Repeat(value, Days)];
}

/// <summary>What a station measured in a year.</summary>
/// <param name="Until">The last day of the year that is in the delivery.</param>
internal sealed record DaysRow(string Station, DateOnly Until, Func<DateOnly, Measured> On, double Lat = 48, double Lon = 16, double Elevation = 200);

/// <summary>On a day, in degrees, millimetres and centimetres.</summary>
internal readonly record struct Measured(double? Max, double? Min, double? Rain, double? Snow = null);

/// <summary>Base of the tests of one database.</summary>
public abstract class PlatformTests(Platform platform) : IClassFixture<Platform>
{
    internal static readonly JsonSerializerOptions Json = Options();

    protected Platform Platform { get; } = platform;

    protected HttpClient Editor => Platform.Editor;

    protected HttpClient Reader => Platform.Reader;

    private static JsonSerializerOptions Options()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
        return options;
    }

    protected async Task<T> Get<T>(string path, HttpClient? client = null)
    {
        var response = await (client ?? Editor).GetAsync($"/api/v1/{path}");
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return await Read<T>(response);
    }

    protected static async Task<T> Read<T>(HttpResponseMessage response) => (await response.Content.ReadFromJsonAsync<T>(Json))!;

    protected static async Task Fails(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(status == response.StatusCode, $"{(int)response.StatusCode} {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }
}
