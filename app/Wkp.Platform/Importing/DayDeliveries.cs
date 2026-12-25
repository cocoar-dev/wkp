using System.Globalization;
using Npgsql;
using Wkp.Platform.Store;

namespace Wkp.Platform.Importing;

/// <summary>What is different for deliveries of measured days. Each has some years, and replaces these only.</summary>
internal static class DayDeliveries
{
    /// <summary>Complete years that an answer has. The running one comes on top.</summary>
    internal const int Years = 10;

    private static readonly string Columns = string.Join(", ", DayQuantity.All.Select(q => q.Key));

    /// <summary>Only what can be true. A year of a station with an impossible value is left out completely, because the others are as doubtful.</summary>
    /// <returns>How many years of a station there are.</returns>
    public static async Task<int> Copy(NpgsqlConnection connection, long intake, long id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Missing elements are allowed. A comparison with them is neither true nor false.
        var possible = string.Join(" and ", DayQuantity.All.Select(q =>
            $"cardinality(d.{q.Key}) <= least(make_date(d.year, 12, 31), $4::date + 1) - make_date(d.year, 1, 1) + 1 and ({q.Min} > any (d.{q.Key})) is not true and ({q.Max} < any (d.{q.Key})) is not true"));
        var copied = await connection.ExecuteLong($"""
            insert into weather.daily (external_id, year, delivery_id, {Columns})
            select external_id, d.year, $2, {string.Join(", ", DayQuantity.All.Select(q => $"d.{q.Key}"))}
            from intake.daily d join weather.delivered_point p using (external_id)
            where d.delivery_id = $1 and p.delivery_id = $2 and d.year between $3 and extract(year from $4::date) and {possible}
            """, cancellationToken, intake, id, now.Year - Years, DateOnly.FromDateTime(now.UtcDateTime));
        await connection.ExecuteLong("analyze weather.daily", cancellationToken);
        return copied;
    }

    /// <summary>
    /// The published and the delivered values of the same years. A look at every fifteenth day shows a wrong unit, a shifted day and
    /// missing months as well as a look at all of them, in a fraction of the time.
    /// </summary>
    public static async Task<List<ComparedQuantity>> Compare(NpgsqlConnection connection, long id, string source, CancellationToken cancellationToken)
    {
        // A slice is a copy in memory. Otherwise the database would unpack the whole array again for each of its days.
        var counts = string.Join(", ", DayQuantity.All.Select(q => string.Create(CultureInfo.InvariantCulture, $"""
            count(*) filter (where cardinality(p.{q.Key}) > 0)::int, count(*) filter (where cardinality(d.{q.Key}) > 0)::int,
            count(*) filter (where cardinality(p.{q.Key}) > 0 and cardinality(d.{q.Key}) > 0)::int,
            count(*) filter (where cardinality(p.{q.Key}) > 0 and cardinality(d.{q.Key}) > 0 and (
              select avg(abs(v.p[day] - v.d[day])) > {q.Deviation} or count(v.d[day]) < {DeliveryComparison.MinShareOfPublished} * count(v.p[day])
              from (select p.{q.Key}[1:366] as p, d.{q.Key}[1:366] as d offset 0) v, generate_series(1, 366, 15) day))::int
            """)));
        return (await connection.QueryLong($"""
            with published as (
              select d.* from weather.daily_year y join weather.daily d on d.delivery_id = y.delivery_id and d.year = y.year
              where y.source_key = $2 and y.year in (select year from weather.daily where delivery_id = $1)),
            delivered as (select * from weather.daily where delivery_id = $1)
            select {counts} from published p full join delivered d using (external_id, year)
            """,
            row => DayQuantity.All.Select((q, i) =>
            {
                var (published, delivered, both, changed) = (row.GetInt32(4 * i), row.GetInt32(4 * i + 1), row.GetInt32(4 * i + 2), row.GetInt32(4 * i + 3));
                return new ComparedQuantity(q.Field, published, delivered, both, changed, DeliveryComparison.Forbids(published, delivered, both, changed));
            }).ToList(), cancellationToken, id, source))[0];
    }

    /// <summary>From now on the years of the delivery count. What nothing refers to any more is removed.</summary>
    /// <returns>How many years of a station the delivery has.</returns>
    public static async Task<int> Publish(NpgsqlConnection connection, long id, string source, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await connection.ExecuteLong("""
            insert into weather.daily_year (source_key, year, delivery_id) select distinct $2, year, $1::bigint from weather.daily where delivery_id = $1
            on conflict (source_key, year) do update set delivery_id = excluded.delivery_id
            """, cancellationToken, id, source);
        await connection.ExecuteLong("delete from weather.daily_year where source_key = $1 and year < $2", cancellationToken, source, now.Year - Years);
        await connection.ExecuteLong("""
            delete from weather.daily d using weather.delivery of
            where of.id = d.delivery_id and of.source_key = $2 and (of.id = $1 or of.published_revision is not null)
              and not exists (select from weather.daily_year y where y.source_key = $2 and y.year = d.year and y.delivery_id = d.delivery_id)
            """, cancellationToken, id, source);
        return (await connection.QueryLong("select count(*)::int from weather.daily where delivery_id = $1", row => row.GetInt32(0), cancellationToken, id))[0];
    }
}
