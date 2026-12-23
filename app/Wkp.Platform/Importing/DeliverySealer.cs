using System.Text.Json;
using Npgsql;
using Wkp.Platform.Api;
using Wkp.Platform.Store;

namespace Wkp.Platform.Importing;

/// <summary>
/// Takes a complete delivery out of the intake, checks it and keeps a copy that the tool cannot change any more. Nothing of it is
/// published, so it needs no revision.
/// </summary>
public sealed class DeliverySealer(NpgsqlDataSource database, TimeProvider clock)
{
    /// <summary>A delivery with fewer values than this share of the published ones probably lacks something.</summary>
    private const double MinShareOfPublished = 0.8;

    /// <summary>When more than this share of the values changed remarkably, probably the source or the tool changed.</summary>
    private const double MaxShareChanged = 0.05;

    /// <returns>The identifier of the sealed delivery.</returns>
    public async Task<long> Seal(long intake, string actor, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Until the end nobody can add to the delivery or seal it a second time.
        var delivered = (await connection.Query("""
            select i.source_key, i.point_count, i.value_count, s.kind, i.completed_at is not null
            from intake.delivery i left join weather.source s on s.key = i.source_key where i.id = $1 for update of i
            """, row => (Source: row.GetString(0), Points: row.Optional<int>(1), Values: row.Optional<int>(2), Kind: row.Optional<string>(3), Complete: row.GetBoolean(4)),
            cancellationToken, intake)).SingleOrDefault();
        var reason = delivered switch
        {
            { Source: null } => throw Deliveries.Unknown(intake),
            { Complete: false } => "The delivery is not complete yet.",
            { Kind: null } => $"The store does not know the source '{delivered.Source}'.",
            { Kind: not "typical" } => $"The source '{delivered.Source}' does not deliver typical weather.",
            _ => null,
        };
        if (reason is not null)
        {
            throw ProblemException.Conflict(reason);
        }

        var there = (await connection.QueryLong(
            "select (select count(*) from intake.point where delivery_id = $1)::int, (select count(*) from intake.typical where delivery_id = $1)::int",
            row => (Points: row.GetInt32(0), Values: row.GetInt32(1)), cancellationToken, intake))[0];
        if (there != (delivered.Points, delivered.Values))
        {
            throw ProblemException.Conflict(
                $"The delivery should have {delivered.Points} points and {delivered.Values} values but has {there.Points} and {there.Values}.");
        }

        var id = (await connection.Query("""
            insert into weather.delivery (intake_id, source_key, release, tool, retrieved_at, sealed_at, sealed_by, compared_with)
            select id, source_key, release, tool, retrieved_at, $2, $3,
              (select d.id from weather.delivery d where d.source_key = i.source_key and d.published_revision is not null order by d.published_revision desc limit 1)
            from intake.delivery i where id = $1
            returning id
            """, row => row.GetInt64(0), cancellationToken, intake, clock.GetUtcNow(), actor))[0];

        var points = await CopyPoints(connection, intake, id, cancellationToken);
        // Without knowing how many rows are new, the database would compare each one with all others.
        await connection.ExecuteLong("analyze weather.delivered_point", cancellationToken);
        var values = await CopyValues(connection, intake, id, cancellationToken);
        List<Finding> findings = [.. Discarded(delivered.Points, points, delivered.Values, values), .. await Compare(connection, id, delivered.Source, cancellationToken)];

        await connection.Execute(
            "update weather.delivery set point_count = $2, value_count = $3, status = $4, findings = $5::jsonb where id = $1", cancellationToken,
            id, points, values, findings.Any(f => f.Severity == Severity.Blocking) ? "blocked" : "checked", JsonSerializer.Serialize(findings, Deliveries.Json));
        await connection.ExecuteLong("delete from intake.delivery where id = $1", cancellationToken, intake);
        await transaction.CommitAsync(CancellationToken.None);
        return id;
    }

    private static Task<int> CopyPoints(NpgsqlConnection connection, long intake, long id, CancellationToken cancellationToken) => connection.ExecuteLong("""
        insert into weather.delivered_point (delivery_id, external_id, kind, name, position, elevation)
        select $2, external_id, kind, nullif(trim(name), ''), st_setsrid(st_makepoint(lon, lat), 4326)::geography, elevation
        from intake.point
        where delivery_id = $1 and external_id <> '' and kind in ('station', 'grid_cell') and lat between -90 and 90 and lon between -180 and 180
          and (elevation is null or elevation between -500 and 9000)
        """, cancellationToken, intake, id);

    /// <summary>Only what can be true. NaN is greater than every number, so the limits keep it out as well.</summary>
    private async Task<int> CopyValues(NpgsqlConnection connection, long intake, long id, CancellationToken cancellationToken)
    {
        var copied = await connection.ExecuteLong("""
            insert into weather.delivered_typical (delivery_id, external_id, quantity, months, from_year, until_year, years)
            select $2, t.external_id, t.quantity, t.months, t.from_year, t.until_year, t.years
            from intake.typical t
            join weather.delivered_point p on p.delivery_id = $2 and p.external_id = t.external_id
            join unnest($3::text[], $4::real[], $5::real[]) q (key, lowest, highest) on q.key = t.quantity
            where t.delivery_id = $1 and cardinality(t.months) = 12 and array_position(t.months, null) is null
              and q.lowest <= all (t.months) and q.highest >= all (t.months)
              and t.from_year <= t.until_year and t.until_year < $6 and t.years between 1 and t.until_year - t.from_year + 1
            """, cancellationToken, intake, id,
            Quantity.All.Select(q => q.Key).ToArray(), Quantity.All.Select(q => q.Min).ToArray(), Quantity.All.Select(q => q.Max).ToArray(), clock.GetUtcNow().Year);
        await connection.ExecuteLong("analyze weather.delivered_typical", cancellationToken);
        // One of the two is wrong, and nobody knows which.
        return copied - await connection.ExecuteLong("""
            with swapped as (
              select a.external_id from weather.delivered_typical a
              join weather.delivered_typical b using (delivery_id, external_id)
              where a.delivery_id = $1 and a.quantity = 'temperature_max' and b.quantity = 'temperature_min' and (a.from_year, a.until_year) = (b.from_year, b.until_year)
                and exists (select from generate_series(1, 12) m where a.months[m] < b.months[m]))
            delete from weather.delivered_typical t using swapped s
            where t.delivery_id = $1 and t.external_id = s.external_id and t.quantity in ('temperature_max', 'temperature_min')
            """, cancellationToken, id);
    }

    private static IEnumerable<Finding> Discarded(int deliveredPoints, int points, int deliveredValues, int values)
    {
        if (values == 0)
        {
            yield return new("empty", Severity.Blocking, 1, "No usable value.");
        }

        if (points < deliveredPoints)
        {
            yield return new("invalid_point", Severity.Warning, deliveredPoints - points, "Points without a valid position, elevation or kind are left out.");
        }

        if (values < deliveredValues)
        {
            yield return new("invalid_value", Severity.Warning, deliveredValues - values, "Values that cannot be true, or whose point is left out, are left out.");
        }
    }

    private static async Task<List<Finding>> Compare(NpgsqlConnection connection, long id, string source, CancellationToken cancellationToken)
    {
        var quantities = await connection.QueryLong("""
            with published as (
              select p.external_id, t.quantity, t.months from weather.typical t join weather.point p on p.id = t.point_id where p.source_key = $2),
            delivered as (select external_id, quantity, months from weather.delivered_typical where delivery_id = $1)
            select q.key, count(p.external_id)::int, count(d.external_id)::int, count(*) filter (where p.external_id is not null and d.external_id is not null)::int,
              count(*) filter (where (select avg(abs(p.months[m] - d.months[m])) from generate_series(1, 12) m) > q.deviation)::int
            from published p full join delivered d using (external_id, quantity)
            join unnest($3::text[], $4::real[]) q (key, deviation) on q.key = quantity
            group by q.key order by q.key
            """, row => (Quantity: row.GetString(0), Published: row.GetInt32(1), Delivered: row.GetInt32(2), Both: row.GetInt32(3), Changed: row.GetInt32(4)),
            cancellationToken, id, source, Quantity.All.Select(q => q.Key).ToArray(), Quantity.All.Select(q => q.Deviation).ToArray());
        List<Finding> findings = [];
        foreach (var q in quantities)
        {
            if (q.Delivered < q.Published)
            {
                findings.Add(new(
                    "fewer_values", q.Delivered < MinShareOfPublished * q.Published ? Severity.Blocking : Severity.Info, q.Published - q.Delivered,
                    $"{q.Quantity}: {q.Delivered} instead of {q.Published}."));
            }

            if (q.Changed > 0)
            {
                findings.Add(new(
                    "changed_values", q.Changed > MaxShareChanged * q.Both ? Severity.Blocking : Severity.Info, q.Changed,
                    $"{q.Quantity}: {q.Changed} of {q.Both} are far from what is published."));
            }
        }

        return findings;
    }
}
