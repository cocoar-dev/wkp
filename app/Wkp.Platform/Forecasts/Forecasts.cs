using Wkp.Platform.Climate;
using Wkp.Platform.Editing;
using Wkp.Platform.Store;

namespace Wkp.Platform.Forecasts;

/// <summary>One day at the place. What nobody knows is missing.</summary>
/// <param name="TemperatureMax">Degrees Celsius.</param>
/// <param name="TemperatureMin">Degrees Celsius.</param>
/// <param name="RainProbability">For at least 1 mm on this day, from 0 to 1.</param>
/// <param name="RainAmount">Millimetres. Snow counts as the water it melts to.</param>
/// <param name="GustMax">Metres per second.</param>
/// <param name="Sunrise">Missing when the sun does not rise or does not set on this day, as <paramref name="Sunset"/>.</param>
public sealed record ForecastDay(
    DateOnly Date, Condition? Condition, double? TemperatureMax, double? TemperatureMin, double? RainProbability, double? RainAmount, double? GustMax,
    DateTimeOffset? Sunrise, DateTimeOffset? Sunset)
{
    internal bool Has(string field) => field == ForecastValue.ConditionField ? Condition is not null : Number(field) is not null;

    internal double? Number(string field) =>
        field == ForecastValue.TemperatureMax.Field ? TemperatureMax
        : field == ForecastValue.TemperatureMin.Field ? TemperatureMin
        : field == ForecastValue.RainProbability.Field ? RainProbability
        : field == ForecastValue.RainAmount.Field ? RainAmount
        : GustMax;
}

public enum ForecastOriginKind
{
    /// <summary>A place that the source computes for itself, mostly with the help of a station there.</summary>
    Place,

    /// <summary>The nearest cell of a grid over the whole world.</summary>
    Grid,
}

/// <summary>Where the values of one kind are from. All days have the same origin.</summary>
/// <param name="Source">The key of the source.</param>
/// <param name="PointId">The identifier of the place or cell at the source.</param>
/// <param name="Elevation">Of the point, in metres.</param>
/// <param name="ElevationDifference">How much higher the point is than the place, in metres.</param>
/// <param name="ElevationAdjusted">Whether the values were converted to the elevation of the place.</param>
/// <param name="IssuedAt">When the source computed the forecast. A value of today can be from an earlier one that knew the whole day.</param>
/// <param name="NextExpectedAt">When a newer one should be here.</param>
public sealed record ForecastOrigin(
    ForecastOriginKind Kind, string Source, string PointId, string? Name, double DistanceKm, double? Elevation, double? ElevationDifference, bool ElevationAdjusted,
    DateTimeOffset IssuedAt, DateTimeOffset? NextExpectedAt);

/// <param name="Origins">By the name of the value.</param>
/// <param name="Entries">The values that people entered. A day that nobody forecasts is in the answer when it has one, so there can be days missing before it.</param>
public sealed record ForecastPeriod(IReadOnlyList<ForecastDay> Days, IReadOnlyDictionary<string, ForecastOrigin> Origins, IReadOnlyList<EnteredValue> Entries);

/// <summary>The forecast for a place, from what people entered and from the points of the sources around it.</summary>
internal static class Forecasts
{
    /// <summary>Today and the nine days after it.</summary>
    public const int Days = 10;

    /// <summary>An older forecast is worse than what is typical.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    /// <summary>Degrees Celsius per metre that the air is colder further up, in the standard atmosphere.</summary>
    private const double PerMetre = 0.0065;

    /// <summary>From so many days on a better source may know one day less than another one.</summary>
    private const int ManyDays = 5;

    /// <param name="Days">Without gaps.</param>
    /// <param name="Outdated">Whether there would be something that is too old.</param>
    internal sealed record Imported(IReadOnlyList<ForecastDay> Days, IReadOnlyDictionary<string, ForecastOrigin> Origins, bool Outdated)
    {
        /// <summary>The place of the source that a value is from. A cell of a grid counts as farther away than any place.</summary>
        internal IReadOnlyDictionary<string, (long Point, double Metres)> Points { get; init; } = new Dictionary<string, (long Point, double Metres)>();
    }

    /// <returns>What people entered goes before the imports. Null when nothing is known. The last day is that of the import.</returns>
    public static async Task<(ForecastPeriod? Period, DateOnly? Last, bool Outdated)> Read(WeatherSnapshot snapshot, Place place, DateOnly from, DateOnly until, DateTimeOffset now)
    {
        // The whole forecast decides which source answers. Otherwise the same day would have another value in another period.
        var imported = await Import(snapshot, place, now);
        var asked = imported.Days.Where(d => d.Date >= from && d.Date <= until).ToList();
        if (!asked.Exists(d => ForecastValue.Fields.Any(d.Has)))
        {
            asked = [];
        }

        var last = asked is [.., var end] ? end.Date : (DateOnly?)null;
        var days = asked.ToDictionary(d => d.Date);
        var used = new List<EnteredValue>();
        var entries = await Entries.OfDays(snapshot, place, from, until, PlaceTime.Today(place.TimeZone, now));
        foreach (var entry in entries.GroupBy(e => (e.Quantity, e.Day)).Select(g => g.FirstOrDefault(e => Counts(e, imported))).OfType<Entry>())
        {
            var date = entry.Day!.Value;
            days[date] = Enter(days.GetValueOrDefault(date) ?? Empty(place, date), entry);
            used.Add(entry.As(FieldOf(entry)));
        }

        foreach (var (date, day) in days.Where(d => d.Value.TemperatureMin > d.Value.TemperatureMax).ToList())
        {
            // What the import says does not fit the value that somebody entered.
            bool IsEntered(ForecastValue value) => used.Exists(u => u.Date == date && u.Field == value.Field);
            days[date] = IsEntered(ForecastValue.TemperatureMin) && IsEntered(ForecastValue.TemperatureMax) ? day
                : IsEntered(ForecastValue.TemperatureMin) ? day with { TemperatureMax = null } : day with { TemperatureMin = null };
        }

        // An import whose values are all replaced is no origin any more.
        var origins = imported.Origins.Where(o => asked.Exists(d => d.Has(o.Key) && !used.Exists(u => u.Date == d.Date && u.Field == o.Key))).ToDictionary();
        return (days.Count == 0 ? null : new([.. days.Values.OrderBy(d => d.Date)], origins, [.. used.OrderBy(u => u.Date).ThenBy(u => u.Field, StringComparer.Ordinal)]), last, imported.Outdated);
    }

    private static string FieldOf(Entry entry) => ForecastValue.All.FirstOrDefault(v => v.Key == entry.Quantity)?.Field ?? ForecastValue.ConditionField;

    internal static bool Counts(Entry entry, Imported imported) =>
        imported.Points.TryGetValue(FieldOf(entry), out var point) ? entry.CountsBefore(point.Point, point.Metres) : entry.CountsBefore(null, 0);

    private static ForecastDay Enter(ForecastDay day, Entry entry)
    {
        if (entry.Number is not { } number)
        {
            return day with { Condition = ForecastValue.ConditionOf(entry.Text) };
        }

        var value = ForecastValue.All.First(v => v.Key == entry.Quantity);
        var rounded = Math.Round(number, value.Digits);
        return value == ForecastValue.TemperatureMax ? day with { TemperatureMax = rounded }
            : value == ForecastValue.TemperatureMin ? day with { TemperatureMin = rounded }
            : value == ForecastValue.RainProbability ? day with { RainProbability = rounded }
            : value == ForecastValue.RainAmount ? day with { RainAmount = rounded }
            : day with { GustMax = rounded };
    }

    private static ForecastDay Empty(Place place, DateOnly date)
    {
        var sun = Sun.Times(place, date);
        return new(date, null, null, null, null, null, null, sun?.Rise, sun?.Set);
    }

    /// <summary>What the imports say for today and the days after it.</summary>
    public static async Task<Imported> Import(WeatherSnapshot snapshot, Place place, DateTimeOffset now)
    {
        var from = PlaceTime.Today(place.TimeZone, now);
        var points = await snapshot.Connection.Query($"""
            with place as (select st_setsrid(st_makepoint($1, $2), 4326)::geography as position),
            near as (
              select p.*, st_distance(p.position, place.position) as metres
              from weather.point p, place
              where p.kind in ('forecast_place', 'grid_cell') and st_dwithin(p.position, place.position, $4)
                and (p.kind = 'grid_cell' or $3::float8 is null or abs(p.elevation - $3) <= $5)),
            ranked as (
              select n.source_key, n.external_id, n.kind, n.name, n.metres, n.elevation, f.*,
                row_number() over (partition by n.source_key, n.kind order by n.metres, n.external_id) as rank
              from near n join weather.forecast f on f.point_id = n.id)
            select r.source_key, r.kind = 'grid_cell', r.name, r.metres, r.elevation, d.issued_at, d.retrieved_at + s.issued_every_hours * interval '1 hour',
              r.first_day, r.condition, r.external_id, r.point_id, {string.Join(", ", ForecastValue.All.Select(v => $"r.{v.Key}"))}
            from ranked r join weather.delivery d on d.id = r.delivery_id join weather.source s on s.key = r.source_key
            where r.kind <> 'grid_cell' or r.rank = 1
            order by r.kind = 'grid_cell', r.metres, r.source_key, r.rank
            """,
            row => new Point(
                row.GetString(0), row.GetBoolean(1), row.Optional<string>(2), row.GetDouble(3) / 1000, row.Optional<float?>(4),
                row.GetFieldValue<DateTimeOffset>(5), row.Optional<DateTimeOffset?>(6), row.GetFieldValue<DateOnly>(7), row.GetFieldValue<string?[]>(8),
                [.. ForecastValue.All.Select((_, i) => row.GetFieldValue<float?[]>(11 + i))],
                row.GetString(9), row.GetInt64(10)),
            snapshot.CancellationToken, place.Lon, place.Lat, place.Elevation, Place.MaxMetres, Place.MaxElevationDifference);
        var current = points.FindAll(p => now - p.IssuedAt <= MaxAge);
        var chosen = new Dictionary<string, Point>();
        if (Best(current, (p, day) => p.Condition(from.AddDays(day)) is not null) is { } conditions)
        {
            chosen[ForecastValue.ConditionField] = conditions;
        }

        foreach (var value in ForecastValue.All)
        {
            if (Best(current, (p, day) => p.Value(value, from.AddDays(day)) is not null) is { } point)
            {
                chosen[value.Field] = point;
            }
        }

        // Both temperatures of a day from the same point fit together.
        if (chosen.GetValueOrDefault(ForecastValue.TemperatureMax.Field) is { } warm && chosen.GetValueOrDefault(ForecastValue.TemperatureMin.Field) is { } cold
            && Covered(warm, ForecastValue.TemperatureMin) >= Covered(cold, ForecastValue.TemperatureMin))
        {
            chosen[ForecastValue.TemperatureMin.Field] = warm;
        }

        // The days end where the temperature does. Without any temperature they end with whatever is known the longest.
        var decisive = chosen.ContainsKey(ForecastValue.TemperatureMax.Field) ? [ForecastValue.TemperatureMax.Field] : chosen.Keys.ToList();
        var last = Enumerable.Range(0, Days).LastOrDefault(day => decisive.Any(field => Knows(field, day)), -1);
        // A value that only later days have would come without a day.
        foreach (var field in chosen.Keys.Where(field => !Enumerable.Range(0, last + 1).Any(day => Knows(field, day))).ToList())
        {
            chosen.Remove(field);
        }

        return last < 0
            ? new([], new Dictionary<string, ForecastOrigin>(), points.Count > current.Count)
            : new(
                [.. Enumerable.Range(0, last + 1).Select(day => Day(place, chosen, from.AddDays(day)))],
                chosen.ToDictionary(c => c.Key, c => c.Value.Origin(place, c.Key)), false)
            {
                Points = chosen.ToDictionary(c => c.Key, c => (c.Value.Id, c.Value.IsGrid ? double.MaxValue : c.Value.DistanceKm * 1000)),
            };

        int Covered(Point point, ForecastValue value) => Enumerable.Range(0, Days).Count(day => point.Value(value, from.AddDays(day)) is not null);

        bool Knows(string field, int day) => chosen[field] is var point && (field == ForecastValue.ConditionField
            ? point.Condition(from.AddDays(day)) is not null
            : point.Value(ForecastValue.All.First(v => v.Field == field), from.AddDays(day)) is not null);
    }

    /// <summary>
    /// The nearest place that knows enough days, else the grid. One for all days: a change between two sources would look like a change
    /// of the weather.
    /// </summary>
    private static Point? Best(List<Point> points, Func<Point, int, bool> knows)
    {
        var covered = points.ConvertAll(p => Enumerable.Range(0, Days).Count(day => knows(p, day)));
        var most = covered.DefaultIfEmpty().Max();
        return most == 0 ? null : points[covered.FindIndex(c => c >= (most >= ManyDays ? most - 1 : most))];
    }

    private static ForecastDay Day(Place place, Dictionary<string, Point> chosen, DateOnly day)
    {
        double? Value(ForecastValue value) => chosen.TryGetValue(value.Field, out var point) && point.Value(value, day) is { } known
            ? Math.Round(known + point.Adjustment(place, value.Field), value.Digits)
            : null;
        var (warmest, coldest) = (Value(ForecastValue.TemperatureMax), Value(ForecastValue.TemperatureMin));
        var sun = Sun.Times(place, day);
        return new(
            day, chosen.GetValueOrDefault(ForecastValue.ConditionField)?.Condition(day) is { } condition ? ForecastValue.ConditionOf(condition) : null,
            // From two sources the minimum can be above the maximum. Then one of them is wrong.
            warmest, coldest > warmest ? null : coldest,
            Value(ForecastValue.RainProbability), Value(ForecastValue.RainAmount), Value(ForecastValue.GustMax), sun?.Rise, sun?.Set);
    }

    private sealed record Point(
        string Source, bool IsGrid, string? Name, double DistanceKm, float? Elevation, DateTimeOffset IssuedAt, DateTimeOffset? NextExpectedAt, DateOnly FirstDay,
        string?[] Conditions, float?[][] Values, string ExternalId, long Id)
    {
        public string? Condition(DateOnly day) => Conditions.ElementAtOrDefault(day.DayNumber - FirstDay.DayNumber);

        public float? Value(ForecastValue value, DateOnly day) => Values[ForecastValue.All.Index().First(v => v.Item == value).Index].ElementAtOrDefault(day.DayNumber - FirstDay.DayNumber);

        /// <summary>A cell has the average elevation of its area, which can be far from the one of the place.</summary>
        public double Adjustment(Place place, string field) =>
            IsAdjusted(place, field) ? (Elevation!.Value - place.Elevation!.Value) * PerMetre : 0;

        public ForecastOrigin Origin(Place place, string field) => new(
            IsGrid ? ForecastOriginKind.Grid : ForecastOriginKind.Place, Source, ExternalId, Name, Math.Round(DistanceKm, 1), Elevation is { } own ? Math.Round(own) : null,
            Elevation - place.Elevation is { } higher ? Math.Round(higher) : null, IsAdjusted(place, field), IssuedAt, NextExpectedAt);

        private bool IsAdjusted(Place place, string field) =>
            IsGrid && Elevation is not null && place.Elevation is not null && (field == ForecastValue.TemperatureMax.Field || field == ForecastValue.TemperatureMin.Field);
    }
}
