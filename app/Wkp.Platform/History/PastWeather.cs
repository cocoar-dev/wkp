using Wkp.Platform.Climate;
using Wkp.Platform.Importing;
using Wkp.Platform.Store;

namespace Wkp.Platform.History;

/// <summary>What was measured on the same days in each of the last years.</summary>
public sealed class PastWeather(WeatherReader weather, Sources sources, TimeProvider clock)
{
    /// <summary>With fewer complete years a station further away may know more.</summary>
    private const int EnoughYears = 8;

    /// <summary>Fewer say nothing about how a year compares with the others.</summary>
    private const int MinYears = 3;

    /// <summary>Millimetres of a day with rain.</summary>
    private const double RainDay = 1;

    /// <summary>What a station has to have together. Temperatures of two stations would not fit each other.</summary>
    private static readonly DayQuantity[][] Groups = [[DayQuantity.TemperatureMax, DayQuantity.TemperatureMin], [DayQuantity.RainAmount], [DayQuantity.SnowDepth]];

    /// <param name="from">The first day in every year, such as <c>12-24</c>.</param>
    /// <param name="days">Whether to have every single day.</param>
    public Task<HistoryAnswer> Answer(double lat, double lon, double? elevation, string from, string until, bool days, Language language, CancellationToken cancellationToken)
    {
        var place = Place.Of(lat, lon, elevation);
        var part = PartOfYear.Of(from, until);
        var running = PlaceTime.Today(place.TimeZone, clock.GetUtcNow()).Year;
        var asked = Enumerable.Range(running - DayDeliveries.Years, DayDeliveries.Years).Where(year => part.In(year).Count > 0).ToList();
        return weather.Read(async snapshot =>
        {
            var stations = await Stations(snapshot, place, part, asked);
            var chosen = Groups.Select((_, group) => Best(stations, group)).ToArray();
            var measured = await Measured(snapshot, [.. chosen.OfType<Station>().DistinctBy(s => s.Id)]);
            var known = new Known(chosen, measured);

            var years = asked.Select(year => Year(known, year, part.In(year), days)).ToList();
            var now = part.In(running) is { Count: > 0 } and var ahead ? Year(known, running, ahead, days) : null;
            var origins = Groups.SelectMany((group, i) => chosen[i] is { } station
                ? group.Select(q => (q.Field, Origin: Origin(station, i, place, known.Last(station, group))))
                : []).ToDictionary(o => o.Field, o => o.Origin);
            var isMeasured = now is { Warmest: not null } or { Coldest: not null } or { RainAmount: not null } or { Wettest: not null } or { SnowDepth: not null };
            return new HistoryAnswer(
                place, part.From, part.Until, running - DayDeliveries.Years, running - 1, years, isMeasured ? now : null,
                new(
                    Average(years, y => y.TemperatureMax), Average(years, y => y.TemperatureMin), Average(years, y => y.RainAmount), Average(years, y => y.RainDays)),
                new(
                    Highest(years.Select(y => y.Warmest)), Highest(years.Select(y => y.Coldest), -1), Highest(years.Select(y => y.Wettest)),
                    Highest(asked.SelectMany(year => part.In(year)).Select(day => known.On(DayQuantity.SnowDepth, day) is > 0 and var snow ? new MeasuredValue(day, snow) : null))),
                origins, [.. Notes(known, part, years, isMeasured, running, origins, place, language)],
                await sources.Named(snapshot, origins.Values.Select(o => o.Source)));
        }, cancellationToken);
    }

    private static HistoryYear Year(Known known, int year, IReadOnlyList<DateOnly> dates, bool days)
    {
        var (warmest, coldest) = (known.Values(DayQuantity.TemperatureMax, dates), known.Values(DayQuantity.TemperatureMin, dates));
        var (rain, snow) = (known.Values(DayQuantity.RainAmount, dates), known.Values(DayQuantity.SnowDepth, dates));
        var isRainKnown = IsComplete(rain.Count, dates.Count);
        var deepest = Highest(snow)?.Value;
        return new(
            year, dates[0], dates[^1],
            IsComplete(warmest.Count, dates.Count) ? Round(warmest.Average(v => v.Value)) : null, IsComplete(coldest.Count, dates.Count) ? Round(coldest.Average(v => v.Value)) : null,
            isRainKnown ? Round(rain.Sum(v => v.Value)) : null, isRainKnown ? rain.Count(v => v.Value >= RainDay) : null,
            // On the days that nobody knows there may have been snow.
            deepest > 0 || IsComplete(snow.Count, dates.Count) ? deepest : null,
            Highest(warmest), Highest(coldest, -1), Highest(rain.Where(v => v.Value > 0)),
            days
                ?
                [
                    .. dates.Select(day => new MeasuredDay(
                        day, known.On(DayQuantity.TemperatureMax, day), known.On(DayQuantity.TemperatureMin, day), known.On(DayQuantity.RainAmount, day),
                        known.On(DayQuantity.SnowDepth, day))),
                ]
                : null);
    }

    /// <summary>One of ten days may be missing, and of a few days none.</summary>
    private static bool IsComplete(int known, int days) => known > 0 && known >= Needed(days);

    private static int Needed(int days) => days < 10 ? days : days - days / 10;

    private static double? Average(IEnumerable<HistoryYear> years, Func<HistoryYear, double?> value) => years.Average(value) is { } average ? Round(average) : null;

    private static double Round(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);

    /// <summary>The latest day of those with the same value.</summary>
    /// <param name="sign">With -1 the lowest one.</param>
    private static MeasuredValue? Highest(IEnumerable<MeasuredValue?> values, int sign = 1) => values.OfType<MeasuredValue>().MaxBy(v => (sign * v.Value, v.Date));

    private static IEnumerable<Note> Notes(
        Known known, PartOfYear part, List<HistoryYear> years, bool isRunningMeasured, int running, Dictionary<string, HistoryOrigin> origins, Place place, Language language)
    {
        var unknown = DayQuantity.All.Select(q => q.Field).Where(field => !origins.ContainsKey(field)).ToList();
        if (origins.Count > 0)
        {
            yield return Climate.Notes.YearsOfHistory(running - DayDeliveries.Years, running - 1, language);
            var last = origins.Values.Max(o => o.MeasuredUntil);
            if (part.In(running).Count > 0)
            {
                yield return isRunningMeasured ? Climate.Notes.RunningYear(running, last, language) : Climate.Notes.RunningYearMissing(running, last, language);
            }
        }

        // Many stations report snow only while it lies, so gaps in it are nothing to talk about.
        var incomplete = years.Where(y => Groups.Take(2).SelectMany(g => g).Where(q => origins.ContainsKey(q.Field))
            .Any(q => { var dates = part.In(y.Year); return !IsComplete(known.Values(q, dates).Count, dates.Count); })).Select(y => y.Year).ToList();
        if (incomplete.Count > 0)
        {
            yield return Climate.Notes.IncompleteYears(incomplete, language);
        }

        if (unknown.Count > 0)
        {
            yield return Climate.Notes.Unknown(unknown, language);
        }

        if (place.Elevation is null && origins.Count > 0)
        {
            yield return Climate.Notes.ElevationUnknown(language);
        }
    }

    /// <summary>One station has all years: otherwise a difference between them could be one between two places.</summary>
    /// <param name="stations">The nearest first.</param>
    private static Station? Best(List<Station> stations, int group) =>
        stations.FirstOrDefault(s => s.Complete[group] >= EnoughYears) ?? stations.Where(s => s.Complete[group] >= MinYears).MaxBy(s => s.Complete[group]);

    private static HistoryOrigin Origin(Station station, int group, Place place, DateOnly last) => new(
        station.Source, station.Name, station.ExternalId, Math.Round(station.Lat, 4), Math.Round(station.Lon, 4), Math.Round(station.Metres / 1000, 1),
        station.Elevation is { } own ? Math.Round(own) : null, station.Elevation - place.Elevation is { } higher ? Math.Round(higher) : null, station.Complete[group], last);

    /// <summary>The stations that speak for the place, and how many years they have enough days of.</summary>
    private static Task<List<Station>> Stations(WeatherSnapshot snapshot, Place place, PartOfYear part, List<int> asked)
    {
        // Over the turn of the year the days are in two rows of a station.
        var pieces = asked.SelectMany(year => part.In(year).GroupBy(day => day.Year).Select(piece => (
            Asked: year, piece.Key, First: piece.First().DayOfYear, Last: piece.Last().DayOfYear, Needed: Needed(part.In(year).Count)))).ToList();
        var counts = string.Join(", ", DayQuantity.All.Select(q => $"sum(cardinality(array_remove(d.{q.Key}[piece.first:piece.last], null))) as {q.Key}"));
        var complete = string.Join(", ", Groups.Select(group => $"(count(*) filter (where {string.Join(" and ", group.Select(q => $"m.{q.Key} >= m.needed"))}))::int"));
        return snapshot.Connection.Query($"""
            with place as (select st_setsrid(st_makepoint($1, $2), 4326)::geography as position),
            near as (
              select p.id, p.source_key, p.external_id, p.name, p.elevation, p.position, st_distance(p.position, place.position) as metres
              from place join weather.point p on p.kind = 'station' and st_dwithin(p.position, place.position, $4)
              where ($3::float8 is null or abs(p.elevation - $3) <= $5) and p.source_key in (select source_key from weather.daily_year)),
            measured as (
              select n.id, piece.asked, piece.needed, {counts}
              from near n
              join weather.daily_year y on y.source_key = n.source_key
              join unnest($6::int[], $7::int[], $8::int[], $9::int[], $10::int[]) piece (asked, year, first, last, needed) on piece.year = y.year
              join weather.daily d on d.external_id = n.external_id and d.year = y.year and d.delivery_id = y.delivery_id
              group by n.id, piece.asked, piece.needed),
            -- The database expects a single station and would count again for each of them.
            counted as materialized (select m.id, {complete} from measured m group by m.id)
            select n.id, n.source_key, n.external_id, coalesce(n.name, n.external_id), st_y(n.position::geometry), st_x(n.position::geometry), n.elevation, n.metres, c.*
            from near n join counted c using (id) order by n.metres, n.source_key, n.external_id
            """,
            row => new Station(
                row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetString(3), row.GetDouble(4), row.GetDouble(5), row.Optional<float?>(6), row.GetDouble(7),
                [.. Groups.Select((_, i) => row.GetInt32(9 + i))]),
            snapshot.CancellationToken, place.Lon, place.Lat, place.Elevation, Place.MaxMetres, Place.MaxElevationDifference,
            pieces.Select(p => p.Asked).ToArray(), pieces.Select(p => p.Key).ToArray(), pieces.Select(p => p.First).ToArray(), pieces.Select(p => p.Last).ToArray(),
            pieces.Select(p => p.Needed).ToArray());
    }

    /// <summary>All the days of some stations, by station, year and quantity.</summary>
    private static async Task<Dictionary<(long Station, int Year), short?[][]>> Measured(WeatherSnapshot snapshot, Station[] stations) =>
        (await snapshot.Connection.Query($"""
            select p.id, d.year, {string.Join(", ", DayQuantity.All.Select(q => $"d.{q.Key}"))}
            from weather.point p join weather.daily_year y on y.source_key = p.source_key
            join weather.daily d on d.external_id = p.external_id and d.year = y.year and d.delivery_id = y.delivery_id
            where p.id = any ($1)
            """,
            row => (Id: row.GetInt64(0), Year: row.GetInt32(1), Values: DayQuantity.All.Select((_, i) => row.GetFieldValue<short?[]>(2 + i)).ToArray()),
            snapshot.CancellationToken, stations.Select(s => s.Id).ToArray())).ToDictionary(m => (m.Id, m.Year), m => m.Values);

    /// <param name="Complete">For each group, how many years have enough days.</param>
    private sealed record Station(
        long Id, string Source, string ExternalId, string Name, double Lat, double Lon, float? Elevation, double Metres, int[] Complete);

    /// <summary>What the chosen stations measured.</summary>
    private sealed class Known(Station?[] chosen, Dictionary<(long Station, int Year), short?[][]> measured)
    {
        public double? On(DayQuantity quantity, DateOnly day) =>
            chosen[Array.FindIndex(Groups, g => g.Contains(quantity))] is { } station ? On(station, quantity, day) : null;

        /// <summary>On those of the days that are known.</summary>
        public List<MeasuredValue> Values(DayQuantity quantity, IReadOnlyList<DateOnly> days) =>
            [.. days.Select(day => On(quantity, day) is { } value ? new MeasuredValue(day, value) : null).OfType<MeasuredValue>()];

        /// <summary>The last day with one of the values.</summary>
        public DateOnly Last(Station station, DayQuantity[] group) => measured.Where(m => m.Key.Station == station.Id)
            .SelectMany(m => group.Select(q => (m.Key.Year, Day: Array.FindLastIndex(Of(m.Value, q), v => v is not null)))).Where(last => last.Day >= 0)
            .Max(last => new DateOnly(last.Year, 1, 1).AddDays(last.Day));

        private double? On(Station station, DayQuantity quantity, DateOnly day) =>
            measured.TryGetValue((station.Id, day.Year), out var values) && Of(values, quantity).ElementAtOrDefault(day.DayOfYear - 1) is { } value
                ? (double)value / quantity.Parts
                : null;

        private static short?[] Of(short?[][] values, DayQuantity quantity)
        {
            for (var i = 0; i < DayQuantity.All.Count; i++)
            {
                if (DayQuantity.All[i] == quantity)
                {
                    return values[i];
                }
            }

            return [];
        }
    }
}
