using Npgsql;
using Wkp.Platform.Api;
using Wkp.Platform.Store;

namespace Wkp.Platform.Importing;

/// <summary>How the values of one kind in a delivery compare with those that are published.</summary>
/// <param name="Published">How many stations have it now. For measured days each year of a station counts, here and below.</param>
/// <param name="Delivered">How many have it in the delivery.</param>
/// <param name="Both">How many have it in both.</param>
/// <param name="Changed">At how many of them it is far away from what is published.</param>
/// <param name="Forbids">Whether that is a reason not to publish the delivery.</param>
public sealed record ComparedQuantity(string Field, int Published, int Delivered, int Both, int Changed, bool Forbids);

/// <summary>A station whose values are far away from what is published.</summary>
/// <param name="Before">January to December.</param>
/// <param name="After">The same in the delivery.</param>
public sealed record ChangedStation(string Id, string Name, double Lat, double Lon, double? Elevation, IReadOnlyList<double> Before, IReadOnlyList<double> After);

/// <param name="Field">The value that <paramref name="Stations"/> is about. Missing when nothing changed remarkably.</param>
/// <param name="Stations">Those that changed the most first.</param>
/// <param name="Unchanged">Where some of the other stations are, each with its latitude and longitude.</param>
public sealed record DeliveryChanges(
    IReadOnlyList<ComparedQuantity> Quantities, string? Field, IReadOnlyList<ChangedStation> Stations, IReadOnlyList<IReadOnlyList<double>> Unchanged);

/// <summary>Compares a sealed delivery with the published values of its source.</summary>
public sealed class DeliveryComparison(WeatherReader weather)
{
    /// <summary>A delivery with fewer values than this share of the published ones probably lacks something.</summary>
    internal const double MinShareOfPublished = 0.8;

    /// <summary>When more than this share of the values changed remarkably, probably the source or the tool changed.</summary>
    internal const double MaxShareChanged = 0.05;

    internal static bool Forbids(int published, int delivered, int both, int changed) =>
        delivered < MinShareOfPublished * published || changed > MaxShareChanged * both;

    private const int MaxStations = 500;
    private const int MaxUnchanged = 5_000;

    /// <summary>The published and the delivered values side by side, with the average distance of their months.</summary>
    private const string Compared = """
        with published as (
          select p.external_id, t.quantity, t.months from weather.typical t join weather.point p on p.id = t.point_id where p.source_key = $2),
        delivered as (select external_id, quantity, months from weather.delivered_typical where delivery_id = $1),
        compared as (
          select external_id, quantity, p.months as before, d.months as after,
            (select avg(abs(p.months[m] - d.months[m])) from generate_series(1, 12) m) as distance
          from published p full join delivered d using (external_id, quantity))
        """;

    internal static Task<List<ComparedQuantity>> Compare(NpgsqlConnection connection, long id, string source, CancellationToken cancellationToken) => connection.QueryLong($"""
        {Compared}
        select c.quantity, count(before)::int, count(after)::int, count(distance)::int, (count(*) filter (where distance > q.deviation))::int
        from compared c join unnest($3::text[], $4::real[]) q (key, deviation) on q.key = c.quantity
        group by c.quantity order by c.quantity
        """,
        row =>
        {
            var (published, delivered, both, changed) = (row.GetInt32(1), row.GetInt32(2), row.GetInt32(3), row.GetInt32(4));
            return new ComparedQuantity(
                Quantity.All.First(q => q.Key == row.GetString(0)).Field, published, delivered, both, changed,
                Forbids(published, delivered, both, changed));
        },
        cancellationToken, id, source, Quantity.All.Select(q => q.Key).ToArray(), Quantity.All.Select(q => q.Deviation).ToArray());

    /// <summary>For a person who has to decide about the delivery. Afterwards there is nothing left to compare it with.</summary>
    public Task<DeliveryChanges> Changes(long id, string? field, CancellationToken cancellationToken) => weather.Read(async snapshot =>
    {
        var (connection, end) = (snapshot.Connection, snapshot.CancellationToken);
        var delivery = (await connection.Query(
            "select d.source_key, d.status, s.kind = 'history' from weather.delivery d join weather.source s on s.key = d.source_key where d.id = $1",
            row => (Source: row.GetString(0), Status: row.GetString(1), IsHistory: row.GetBoolean(2)), end, id)).SingleOrDefault();
        if (delivery.Source is null)
        {
            throw Deliveries.Unknown(id);
        }

        if (delivery.Status is not ("checked" or "blocked"))
        {
            throw ProblemException.Conflict($"The delivery is {delivery.Status} already.");
        }

        if (delivery.IsHistory)
        {
            // Without stations: there are no months to show side by side.
            return new(await DayDeliveries.Compare(connection, id, delivery.Source, end), null, [], []);
        }

        var quantities = await Compare(connection, id, delivery.Source, end);
        var chosen = field is null
            ? quantities.Where(q => q.Changed > 0).MaxBy(q => (double)q.Changed / q.Both)?.Field
            : Quantity.All.FirstOrDefault(q => q.Field == field)?.Field ?? throw ProblemException.Invalid($"'field' must be one of: {string.Join(", ", Quantity.All.Select(q => q.Field))}.");
        if (chosen is null)
        {
            return new(quantities, null, [], []);
        }

        var quantity = Quantity.All.First(q => q.Field == chosen);
        var stations = await connection.QueryLong($"""
            {Compared}
            select c.external_id, coalesce(p.name, c.external_id), st_y(p.position::geometry), st_x(p.position::geometry), p.elevation, c.before, c.after
            from compared c join weather.delivered_point p on p.delivery_id = $1 and p.external_id = c.external_id
            where c.quantity = $3 and c.distance > $4 order by c.distance desc, c.external_id limit {MaxStations}
            """,
            row => new ChangedStation(
                row.GetString(0), row.GetString(1), Math.Round(row.GetDouble(2), 4), Math.Round(row.GetDouble(3), 4), row.Optional<float?>(4) is { } height ? Math.Round(height) : null,
                Months(row.GetFieldValue<float[]>(5)), Months(row.GetFieldValue<float[]>(6))),
            end, id, delivery.Source, quantity.Key, quantity.Deviation);
        var unchanged = await connection.QueryLong($"""
            {Compared}
            select st_y(p.position::geometry), st_x(p.position::geometry)
            from compared c join weather.delivered_point p on p.delivery_id = $1 and p.external_id = c.external_id
            where c.quantity = $3 and c.distance <= $4 order by md5(c.external_id) limit {MaxUnchanged}
            """, row => (IReadOnlyList<double>)[Math.Round(row.GetDouble(0), 2), Math.Round(row.GetDouble(1), 2)], end, id, delivery.Source, quantity.Key, quantity.Deviation);
        return new DeliveryChanges(quantities, chosen, stations, unchanged);

        double[] Months(float[] values) => [.. values.Select(v => quantity.Round(v))];
    }, cancellationToken);
}
