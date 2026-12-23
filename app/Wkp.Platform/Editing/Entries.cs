using Npgsql;
using Wkp.Platform.Climate;
using Wkp.Platform.Forecasts;
using Wkp.Platform.Store;

namespace Wkp.Platform.Editing;

/// <summary>A value of an answer that a person entered. It goes before every import.</summary>
/// <param name="Field">The name of the value in the answer.</param>
/// <param name="Month">1 to 12, for a value of the typical weather.</param>
/// <param name="Date">For a value of a single day.</param>
/// <param name="Origin">Where the person has the value from.</param>
/// <param name="Station">Where it holds. Without it the value holds within <paramref name="RadiusKm"/>.</param>
/// <param name="DistanceKm">From the place of the question to the one the value was entered for.</param>
public sealed record EnteredValue(
    Guid Id, string Field, int? Month, DateOnly? Date, string Origin, string? Station, double? RadiusKm, double DistanceKm, DateTimeOffset RecordedAt);

/// <summary>An entry that may hold at a place.</summary>
/// <param name="Quantity">Its name in the database.</param>
/// <param name="Point">Null when it holds within a radius.</param>
internal sealed record Entry(
    Guid Id, string Quantity, int? Month, DateOnly? Day, double? Number, string Text, string Origin, long? Point, string? Station, int? RadiusMetres, double Metres,
    DateTimeOffset RecordedAt)
{
    /// <summary>
    /// Within its radius it always counts. At a station it corrects that station: it counts where the station does, and where the one
    /// that counts is farther away.
    /// </summary>
    public bool CountsBefore(long? point, double metres) => RadiusMetres is not null || point is null || point == Point || Metres <= metres;

    public EnteredValue As(string field) => new(
        Id, field, Month, Day, Origin, Station, RadiusMetres / 1000.0, Math.Round(Metres / 1000, 1), RecordedAt);
}

/// <summary>Finds the entries that hold somewhere.</summary>
internal static class Entries
{
    private const string Columns = """
        e.id, e.quantity, e.month, e.day, case jsonb_typeof(e.value) when 'number' then e.value::float8 end, e.value #>> '{}', e.origin,
        e.point_id, case when e.radius_metres is null then coalesce(at.name, at.external_id) end, e.radius_metres
        """;

    /// <summary>For the typical weather of all months, the nearest and then the newest first.</summary>
    public static Task<List<Entry>> OfMonths(WeatherSnapshot snapshot, Place place) => Near(snapshot, place, "e.month is not null", []);

    /// <summary>For some days, the nearest and then the newest first.</summary>
    public static Task<List<Entry>> OfDays(WeatherSnapshot snapshot, Place place, DateOnly from, DateOnly until, DateOnly today) =>
        Near(snapshot, place, "e.day between $6 and $7 and e.valid_until >= $8", from, until, today);

    private static Task<List<Entry>> Near(WeatherSnapshot snapshot, Place place, string which, params object[] values) => snapshot.Connection.Query($"""
        with place as (select st_setsrid(st_makepoint($1, $2), 4326)::geography as position)
        select {Columns}, st_distance(e.position, place.position) as metres, r.created_at
        from weather.entry e cross join place join weather.revision r on r.id = e.recorded_revision left join weather.point at on at.id = e.point_id
        where e.retracted_revision is null and {which} and st_dwithin(e.position, place.position, $4)
          and (e.radius_metres is null or st_distance(e.position, place.position) <= e.radius_metres)
          and ($3::float8 is null or e.elevation is null and e.radius_metres is not null or abs(e.elevation - $3) <= $5)
        order by metres, e.recorded_revision desc
        """, Read, snapshot.CancellationToken, [place.Lon, place.Lat, place.Elevation, Place.MaxMetres, Place.MaxElevationDifference, .. values]);

    /// <summary>For the stations' own values in a month, the nearest and then the newest first. An entry at another station says nothing about them.</summary>
    public static Task<List<(long Station, Entry Entry)>> AtStations(WeatherSnapshot snapshot, int month) => snapshot.Connection.Query($"""
        with held as (
          select e.id, e.point_id as station, 0::float8 as metres from weather.entry e
          where e.retracted_revision is null and e.month = $1 and e.point_id is not null
          union all
          select e.id, p.id, st_distance(p.position, e.position) from weather.entry e
          join weather.point p on p.kind = 'station' and st_dwithin(p.position, e.position, e.radius_metres)
            and (p.elevation is null or e.elevation is null or abs(p.elevation - e.elevation) <= $2)
          where e.retracted_revision is null and e.month = $1 and e.radius_metres is not null)
        select {Columns}, h.metres, r.created_at, h.station
        from held h join weather.entry e on e.id = h.id join weather.revision r on r.id = e.recorded_revision left join weather.point at on at.id = e.point_id
        order by h.metres, e.recorded_revision desc
        """, row => (row.GetInt64(12), Read(row)), snapshot.CancellationToken, month, Place.MaxElevationDifference);

    private static Entry Read(NpgsqlDataReader row) => new(
        row.GetGuid(0), row.GetString(1), row.Optional<int?>(2), row.Optional<DateOnly?>(3), row.Optional<double?>(4), row.GetString(5), row.GetString(6),
        row.Optional<long?>(7), row.Optional<string>(8), row.Optional<int?>(9), row.GetDouble(10), row.GetFieldValue<DateTimeOffset>(11));
}
