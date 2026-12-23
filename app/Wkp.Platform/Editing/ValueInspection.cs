using Wkp.Platform.Api;
using Wkp.Platform.Climate;
using Wkp.Platform.Forecasts;
using Wkp.Platform.Store;

namespace Wkp.Platform.Editing;

/// <summary>What another station measured.</summary>
public sealed record NearbyValue(double Value, Origin Origin);

/// <summary>One value at a place, and everything that is known about it.</summary>
/// <param name="Imported">What the sources say, also when an entry goes before it. Missing when they do not know it.</param>
/// <param name="Measured">Where the imported value of a month is from.</param>
/// <param name="Forecast">Where the imported value of a day is from.</param>
/// <param name="Entry">What a person entered and what counts at this place.</param>
/// <param name="Past">What people entered before for this place.</param>
/// <param name="Nearby">What other stations around the place measured in this month, also those at another height.</param>
public sealed record ValueAnswer(
    Place Place, string Field, int? Month, DateOnly? Date, KnownValue? Imported, Origin? Measured, ForecastOrigin? Forecast, EntryInfo? Entry, IReadOnlyList<EntryInfo> Past,
    IReadOnlyList<NearbyValue> Nearby, IReadOnlyList<SourceInfo> Sources);

/// <summary>Explains one value of an answer to the people who look at it or maintain it.</summary>
public sealed class ValueInspection(WeatherReader weather, Sources sources, TimeProvider clock)
{
    private const int MaxNearby = 4;
    private const int MaxPast = 10;

    /// <param name="people">Whether to name who did what.</param>
    public Task<ValueAnswer> Explain(
        double lat, double lon, double? elevation, string field, int? month, DateOnly? date, bool people, CancellationToken cancellationToken)
    {
        if (month is null == date is null || month is < 1 or > 12)
        {
            throw ProblemException.Invalid("The question needs either 'month' from 1 to 12 or 'date'.");
        }

        var place = Place.Of(lat, lon, elevation);
        var value = EditableValue.Named(field, ofDay: date is not null);
        var now = clock.GetUtcNow();
        return weather.Read(async snapshot =>
        {
            KnownValue? imported = null;
            Origin? measured = null;
            ForecastOrigin? forecast = null;
            Entry? entry;
            IReadOnlyList<NearbyValue> nearby = [];
            if (month is { } asked)
            {
                var quantity = Quantity.All.First(q => q.Key == value.Key);
                var known = await TypicalWeather.Read(snapshot, place, now);
                if (known.Import(quantity) is { } claim)
                {
                    (imported, measured) = (new(quantity.Round(claim.Months[asked - 1]), null), claim.Origin);
                }

                entry = known.Entry(quantity, asked);
                nearby = await Nearby(snapshot, place, quantity, asked, known.Import(quantity)?.Point, now);
            }
            else
            {
                var import = await Forecasts.Forecasts.Import(snapshot, place, now);
                if (import.Days.FirstOrDefault(d => d.Date == date) is { } day && day.Has(field))
                {
                    (imported, forecast) = (value.IsCondition ? new(null, day.Condition) : new(day.Number(field), null), import.Origins[field]);
                }

                entry = (await Entries.OfDays(snapshot, place, date!.Value, date.Value, PlaceTime.Today(place.TimeZone, now)))
                    .Find(e => e.Quantity == value.Key && Forecasts.Forecasts.Counts(e, import));
            }

            var current = entry is null ? null : (await EntryReader.Read(snapshot, "id = $2", [entry.Id], now, people))[0];
            var past = await EntryReader.Read(snapshot, $"""
                is_past and quantity = $2 and month is not distinct from $3::int and day is not distinct from $4::date
                  and st_dwithin(position, st_setsrid(st_makepoint($5, $6), 4326)::geography, coalesce(radius_metres, $7))
                order by greatest(recorded_at, retracted_at) desc limit {MaxPast}
                """, [value.Key, month, date, lon, lat, (measured?.DistanceKm ?? forecast?.DistanceKm ?? 0) * 1000 + 100], now, people);
            string?[] used = [measured?.Source, forecast?.Source, .. nearby.Select(n => n.Origin.Source)];
            return new ValueAnswer(place, field, month, date, imported, measured, forecast, current, past, nearby, await sources.Named(snapshot, used.OfType<string>()));
        }, cancellationToken);
    }

    /// <param name="chosen">The station whose value counts already.</param>
    private static Task<List<NearbyValue>> Nearby(WeatherSnapshot snapshot, Place place, Quantity quantity, int month, long? chosen, DateTimeOffset now) =>
        snapshot.Connection.Query("""
            with place as (select st_setsrid(st_makepoint($1, $2), 4326)::geography as position)
            select t.months[$4], p.source_key, coalesce(p.name, p.external_id), p.external_id, st_y(p.position::geometry), st_x(p.position::geometry),
              st_distance(p.position, place.position) as metres, p.elevation, t.from_year, t.until_year, t.years, t.from_year >= $6
            from place join weather.point p on p.kind = 'station' and st_dwithin(p.position, place.position, $5) join weather.typical t on t.point_id = p.id
            where t.quantity = $3 and p.id is distinct from $9::bigint and (t.years >= $7 or t.from_year >= $6 and t.years >= $8)
            order by metres, p.id limit $10
            """,
            row => new NearbyValue(quantity.Round(row.GetFloat(0)), new(
                OriginKind.Measured, row.GetString(1), row.GetString(2), row.GetString(3), Math.Round(row.GetDouble(4), 4), Math.Round(row.GetDouble(5), 4),
                Math.Round(row.GetDouble(6) / 1000, 1), row.Optional<float?>(7) is { } height ? Math.Round(height) : null,
                row.Optional<float?>(7) - place.Elevation is { } higher ? Math.Round(higher) : null, row.GetInt32(8), row.GetInt32(9), row.GetInt32(10), row.GetBoolean(11))),
            snapshot.CancellationToken, place.Lon, place.Lat, quantity.Key, month, Place.MaxMetres, now.Year - TypicalWeather.RecentYears, TypicalWeather.MinYears,
            TypicalWeather.MinRecentYears, chosen, MaxNearby);
}
