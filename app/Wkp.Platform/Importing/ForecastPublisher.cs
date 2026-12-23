using System.Text.Json;
using Npgsql;
using Wkp.Platform.Forecasts;
using Wkp.Platform.Store;

namespace Wkp.Platform.Importing;

/// <summary>
/// Publishes forecasts as soon as they have arrived. Nobody could look at each of them, so the checks decide alone: what they forbid is
/// refused, and the forecast before stays visible.
/// </summary>
public sealed class ForecastPublisher(NpgsqlDataSource database, WeatherWriter writer, TimeProvider clock, ILogger<ForecastPublisher> log)
{
    private const string Actor = "service";

    /// <summary>With fewer points than this share of the published ones something is missing.</summary>
    private const double MinShareOfPublished = 0.8;

    /// <summary>When more than this share of the points is far away from the forecast before, the source or the tool is broken.</summary>
    private const double MaxShareChanged = 0.05;

    /// <summary>Degrees Celsius for the same day.</summary>
    private const int FarAway = 15;

    /// <summary>Another forecast that is older than this says nothing about the new one.</summary>
    private static readonly TimeSpan Comparable = TimeSpan.FromHours(24);

    /// <summary>What is known of the deliveries before, without their values.</summary>
    private static readonly TimeSpan Kept = TimeSpan.FromDays(7);

    /// <returns>How many forecasts were published.</returns>
    public async Task<int> PublishAll(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        var waiting = await connection.Query("""
            select i.id from intake.delivery i join weather.source s on s.key = i.source_key
            where s.kind = 'forecast' and i.completed_at is not null
            order by i.issued_at, i.id
            """, row => row.GetInt64(0), cancellationToken);
        if (waiting.Count > 0)
        {
            // The statistics still know the empty tables of the time before the delivery, and a plan made for those takes minutes.
            await connection.ExecuteLong("analyze intake.point, intake.forecast", cancellationToken);
        }

        var published = 0;
        foreach (var id in waiting)
        {
            published += await Publish(id, cancellationToken) ? 1 : 0;
        }

        return published;
    }

    /// <summary>One after the other, because the checks compare with what is published.</summary>
    private Task<bool> Publish(long intake, CancellationToken cancellationToken) => writer.Write(new(Actor, "import", $"Intake {intake}"), async change =>
    {
        var connection = change.Connection;
        var delivery = (await connection.Query("""
            select i.source_key, i.issued_at, i.point_count, i.value_count, d.id, d.issued_at
            from intake.delivery i
            left join lateral (
              select id, issued_at from weather.delivery where source_key = i.source_key and published_revision is not null
              order by published_revision desc limit 1) d on true
            where i.id = $1 for update of i
            """, row => new Delivered(
                row.GetString(0), row.Optional<DateTimeOffset?>(1), row.GetInt32(2), row.GetInt32(3), row.Optional<long?>(4), row.Optional<DateTimeOffset?>(5)),
            cancellationToken, intake)).SingleOrDefault();
        if (delivery is null)
        {
            // Another instance of the service was faster.
            return false;
        }

        var points = await Take(connection, intake, delivery, cancellationToken);
        var findings = await Check(connection, delivery, points, cancellationToken);
        var refused = findings.Any(f => f.Severity == Severity.Blocking);
        var id = (await connection.Query("""
            insert into weather.delivery (
              intake_id, source_key, release, tool, issued_at, retrieved_at, sealed_at, sealed_by, point_count, value_count, status, findings, decided_by, decided_at,
              refused, published_revision)
            select id, source_key, release, tool, issued_at, retrieved_at, $2, $3, $4, $4, case when $6 then 'rejected' else 'published' end, $5::jsonb, $3, $2,
              $6, case when $6 then null else $7::bigint end
            from intake.delivery where id = $1
            returning id
            """, row => row.GetInt64(0), cancellationToken,
            intake, clock.GetUtcNow(), Actor, points, JsonSerializer.Serialize(findings, Deliveries.Json), refused, change.Revision))[0];
        if (refused)
        {
            log.LogWarning(
                "The forecast {Delivery} of {Source} is refused: {Findings}.", id, delivery.Source,
                string.Join(", ", findings.Where(f => f.Severity == Severity.Blocking).Select(f => f.Code)));
        }
        else
        {
            await Replace(connection, id, delivery, cancellationToken);
            log.LogInformation("The forecast {Delivery} of {Source} is published with {Points} points.", id, delivery.Source, points);
        }

        await connection.ExecuteLong("delete from intake.delivery where id = $1", cancellationToken, intake);
        await connection.Execute(
            "delete from weather.delivery where source_key = $1 and sealed_at < $2 and id <> $3 and id is distinct from (select max(id) from weather.delivery where source_key = $1 and published_revision is not null)",
            cancellationToken, delivery.Source, clock.GetUtcNow() - Kept, id);
        return !refused;
    }, cancellationToken, WeatherWriter.Forecasts);

    /// <summary>Only what can be true, as a table that exists until the end of the change.</summary>
    /// <returns>How many points there are.</returns>
    private static async Task<int> Take(NpgsqlConnection connection, long intake, Delivered delivery, CancellationToken cancellationToken)
    {
        // Missing elements are allowed. A comparison with them is neither true nor false.
        var possible = string.Join(" and ", ForecastValue.All.Select((v, i) =>
            $"cardinality(f.{v.Key}) = cardinality(f.condition) and coalesce(($4::real[])[{i + 1}] > any (f.{v.Key}), false) is false and coalesce(($5::real[])[{i + 1}] < any (f.{v.Key}), false) is false"));
        await connection.Execute("""
            create temp table taken (
              external_id text, kind text, name text, position geography(point, 4326), elevation real, like weather.forecast) on commit drop;
            alter table taken alter point_id drop not null, alter delivery_id drop not null
            """, cancellationToken);
        var count = await connection.ExecuteLong($"""
            insert into taken (external_id, kind, name, position, elevation, first_day, condition, {Columns})
            select p.external_id, p.kind, nullif(trim(p.name), ''), st_setsrid(st_makepoint(p.lon, p.lat), 4326)::geography, p.elevation, f.first_day, f.condition, {Columns}
            from intake.point p join intake.forecast f using (delivery_id, external_id)
            where p.delivery_id = $1 and p.external_id <> '' and p.kind in ('forecast_place', 'grid_cell')
              and p.lat between -90 and 90 and p.lon between -180 and 180 and (p.elevation is null or p.elevation between -500 and 9000)
              and f.first_day between $2::date - 1 and $2::date + 1 and cardinality(f.condition) between 1 and 16 and array_remove(f.condition, null) <@ $3::text[]
              and {possible}
            """, cancellationToken, intake, DateOnly.FromDateTime((delivery.IssuedAt ?? default).UtcDateTime), ForecastValue.Conditions.ToArray(),
            ForecastValue.All.Select(v => v.Min).ToArray(), ForecastValue.All.Select(v => v.Max).ToArray());
        await connection.ExecuteLong("update taken t set point_id = p.id from weather.point p where p.source_key = $1 and p.external_id = t.external_id", cancellationToken, delivery.Source);
        await connection.ExecuteLong("analyze taken", cancellationToken);
        return count;
    }

    private async Task<List<Finding>> Check(NpgsqlConnection connection, Delivered delivery, int points, CancellationToken cancellationToken)
    {
        List<Finding> findings = [];
        void Refuse(string code, int count, string detail) => findings.Add(new(code, Severity.Blocking, count, detail));
        if (delivery.IssuedAt is not { } issued || issued > clock.GetUtcNow().AddHours(1))
        {
            Refuse("invalid_issue", 1, "The delivery does not say when the source computed the forecast, or a time that has not come yet.");
            return findings;
        }

        if (points == 0)
        {
            Refuse("empty", 1, "No usable forecast.");
        }
        else if (points < delivery.Points)
        {
            findings.Add(new("invalid_point", Severity.Warning, delivery.Points - points, "Points with a value that cannot be true are left out."));
        }

        if (issued <= delivery.PublishedIssue)
        {
            Refuse("not_newer", 1, "The published forecast is as new as this one, or newer.");
        }
        else if (points > 0 && delivery.PublishedIssue is { } before && clock.GetUtcNow() - before <= Comparable)
        {
            var (published, both, changed) = (await connection.QueryLong("""
                select (select count(*) from weather.forecast where delivery_id = $1)::int, count(*)::int,
                  count(*) filter (where abs(t.temperature_max[3] - f.temperature_max[3 + t.first_day - f.first_day]) > $2)::int
                from taken t join weather.forecast f using (point_id)
                """, row => (row.GetInt32(0), row.GetInt32(1), row.GetInt32(2)), cancellationToken, delivery.Published, FarAway))[0];
            if (points < MinShareOfPublished * published)
            {
                Refuse("fewer_points", published - points, $"{points} instead of {published}.");
            }

            if (changed > MaxShareChanged * both)
            {
                Refuse("changed_values", changed, $"The temperature of {changed} of {both} points is far from the forecast before.");
            }
        }

        return findings;
    }

    private static async Task Replace(NpgsqlConnection connection, long id, Delivered delivery, CancellationToken cancellationToken)
    {
        await connection.ExecuteLong("""
            update weather.point p set kind = t.kind, name = t.name, position = t.position, elevation = t.elevation
            from taken t
            where p.id = t.point_id
              and (p.kind, p.name, p.position::geometry, p.elevation) is distinct from (t.kind, t.name, t.position::geometry, t.elevation)
            """, cancellationToken);
        await connection.ExecuteLong("""
            with added as (
              insert into weather.point (source_key, external_id, kind, name, position, elevation)
              select $1, external_id, kind, name, position, elevation from taken where point_id is null
              returning id, external_id)
            update taken t set point_id = a.id from added a where t.external_id = a.external_id
            """, cancellationToken, delivery.Source);
        // During a day a new forecast knows less and less of it. What the one before said about the first day stays.
        var kept = string.Join(", ", ForecastValue.All.Select(v => v.Key).Prepend("condition").Select(column =>
            $"{column} = coalesce(t.{column}[1], f.{column}[1 + t.first_day - f.first_day]) || t.{column}[2:]"));
        await connection.ExecuteLong($"""
            update taken t set {kept}
            from weather.forecast f join weather.delivery d on d.id = f.delivery_id
            where f.point_id = t.point_id and f.first_day <= t.first_day and $1 - d.issued_at <= $2
            """, cancellationToken, delivery.IssuedAt, Comparable);
        await connection.ExecuteLong(
            "delete from weather.forecast where delivery_id in (select id from weather.delivery where source_key = $1)", cancellationToken, delivery.Source);
        await connection.ExecuteLong($"""
            insert into weather.forecast (point_id, delivery_id, first_day, condition, {Columns})
            select point_id, $1, first_day, condition, {Columns} from taken
            """, cancellationToken, id);
    }

    private static string Columns { get; } = string.Join(", ", ForecastValue.All.Select(v => v.Key));

    private sealed record Delivered(string Source, DateTimeOffset? IssuedAt, int Points, int Values, long? Published, DateTimeOffset? PublishedIssue);
}

/// <summary>Looks for new forecasts as long as the service runs.</summary>
internal sealed class ForecastArrival(ForecastPublisher publisher, Hosting.DatabaseState state, ILogger<ForecastArrival> log) : BackgroundService
{
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await state.Ready.WaitAsync(stoppingToken);
        while (true)
        {
            try
            {
                await publisher.PublishAll(stoppingToken);
            }
            catch (NpgsqlException exception) when (Api.ApiErrors.IsUnavailable(exception))
            {
                log.LogWarning("The forecasts wait: the database is not available ({Kind}).", exception.SqlState ?? exception.InnerException?.GetType().Name);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The published forecast stays, and the health says when it is overdue.
                log.LogError(exception, "A forecast could not be published.");
            }

            await Task.Delay(Pause, stoppingToken);
        }
    }
}
