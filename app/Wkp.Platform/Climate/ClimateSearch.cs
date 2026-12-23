using Wkp.Platform.Editing;
using Wkp.Platform.Store;

namespace Wkp.Platform.Climate;

/// <summary>The years behind a value.</summary>
/// <param name="Years">How many years the month with the fewest of them has.</param>
/// <param name="Recent">Whether the values describe the last ten years. Otherwise older ones are included.</param>
public sealed record ReferenceYears(int FromYear, int UntilYear, int Years, bool Recent);

/// <summary>A station with the weather that was searched for.</summary>
/// <param name="Elevation">In metres. Missing when the source does not know it.</param>
/// <param name="DistanceKm">From the center of the search, if it has one.</param>
/// <param name="Source">The key of the source.</param>
/// <param name="StationId">The identifier of the station at the source.</param>
/// <param name="Years">By the name of the value, for the values of the source.</param>
/// <param name="Entries">The values that people entered.</param>
/// <param name="Nearby">How many more stations around it fit as well. They have no result of their own.</param>
public sealed record ClimateResult(
    string Station, double Lat, double Lon, double? Elevation, double? DistanceKm, TypicalValues Values, string Source, string StationId,
    IReadOnlyDictionary<string, ReferenceYears> Years, IReadOnlyList<EnteredValue> Entries, int Nearby);

/// <summary>Where the stations are, each with its latitude and longitude. A large search leaves some of them out.</summary>
/// <param name="Unknown">Those that could fit, but lack a value of the search.</param>
public sealed record StationPositions(IReadOnlyList<IReadOnlyList<double>> Fitting, IReadOnlyList<IReadOnlyList<double>> Unknown);

/// <param name="Stations">How many stations fit, together with those that are only counted as nearby.</param>
/// <param name="Unknown">How many stations could fit, but lack a value of the search.</param>
/// <param name="Positions">Only when the question asks for them.</param>
public sealed record ClimateSearchAnswer(
    int Month, IReadOnlyList<ClimateResult> Results, int Stations, int Unknown, IReadOnlyList<Note> Notes, IReadOnlyList<SourceInfo> Sources, StationPositions? Positions = null);

/// <summary>Finds where the weather of a month is typically as somebody wants it, by the stations' own values.</summary>
public sealed class ClimateSearch(WeatherReader weather, Sources sources, TimeProvider clock)
{
    /// <summary>Within it one station stands for all, as long as they are at a similar height.</summary>
    private const double SamePlaceMetres = 25_000;

    private const double EarthMetres = 6_371_000;
    private const int MaxPositions = 5_000;

    public async Task<ClimateSearchAnswer> Find(ClimateQuestion question, Language language, CancellationToken cancellationToken)
    {
        var criteria = new ClimateCriteria(question);
        var recentFrom = clock.GetUtcNow().Year - TypicalWeather.RecentYears;
        return await weather.Read(async snapshot =>
        {
            var entered = (await Editing.Entries.AtStations(snapshot, criteria.Month)).ToLookup(e => e.Station, e => e.Entry);
            var allowed = (await Stations(snapshot, criteria, recentFrom, entered)).FindAll(s => criteria.Allow(s.Value, s.Lat));
            var fitting = allowed.FindAll(s => criteria.Needed.All(q => s.Value(q) is not null));
            var (results, more) = Together(Sorted(fitting, criteria), criteria.Limit);
            var years = (await Years(snapshot, [.. results.Select(r => r.Station.Id)], recentFrom))
                .FindAll(y => !entered[y.Point].Any(e => e.Quantity == y.Quantity.Key));
            var unknown = allowed.Count - fitting.Count;
            var older = Quantity.All.Where(q => years.Any(y => y.Quantity == q && !y.Years.Recent)).ToList();
            return new ClimateSearchAnswer(
                criteria.Month,
                [
                    .. results.Select(r => new ClimateResult(
                        r.Station.Name, Math.Round(r.Station.Lat, 4), Math.Round(r.Station.Lon, 4), r.Station.Elevation is { } height ? Math.Round(height) : null,
                        r.Station.Metres is { } metres ? Math.Round(metres / 1000, 1) : null, criteria.Values(r.Station.Value, r.Station.Lat, language), r.Station.Source,
                        r.Station.ExternalId, years.Where(y => y.Point == r.Station.Id).ToDictionary(y => y.Quantity.Field, y => y.Years),
                        [.. Quantity.All.SelectMany(q => entered[r.Station.Id].Where(e => e.Quantity == q.Key).Take(1).Select(e => e.As(q.Field)))], r.Nearby)),
                ],
                fitting.Count, unknown,
                [
                    results.Count == 0 ? Notes.NoResults(language) : Notes.NoForecast(language),
                    .. results.Count == 0 ? [] : (Note[])[Notes.StationsOnly(language)],
                    .. more ? [Notes.MoreResults(language)] : (Note[])[],
                    .. unknown == 0 ? [] : (Note[])[Notes.StationsUnknown(unknown, criteria.Needed.Where(q => allowed.Any(s => s.Value(q) is null)), language)],
                    .. results.Any(r => entered[r.Station.Id].Any()) ? [Notes.Entered(language)] : (Note[])[],
                    .. older.Count == 0 ? [] : (Note[])[Notes.OlderYears(older, language)],
                ],
                await sources.Named(snapshot, results.Where(r => years.Exists(y => y.Point == r.Station.Id)).Select(r => r.Station.Source)),
                question.Positions ? new(Positions(fitting), Positions(allowed.Except(fitting))) : null);
        }, cancellationToken);

        // What is left out is missing everywhere alike, and not in one part of the world.
        static IReadOnlyList<double>[] Positions(IEnumerable<Station> stations)
        {
            var all = stations.OrderBy(s => s.Id).ToList();
            var shown = Math.Min(all.Count, MaxPositions);
            return [.. Enumerable.Range(0, shown).Select(i => all[(int)((long)i * all.Count / shown)]).Select(s => (IReadOnlyList<double>)[Math.Round(s.Lat, 3), Math.Round(s.Lon, 3)])];
        }
    }

    /// <summary>All stations in the area with their values of the month.</summary>
    private static Task<List<Station>> Stations(WeatherSnapshot snapshot, ClimateCriteria criteria, int recentFrom, ILookup<long, Entry> entered)
    {
        var values = string.Join(", ", Quantity.All.Select(q => $"max(t.months[$1]) filter (where t.quantity = '{q.Key}')"));
        var (area, distance, position) = criteria switch
        {
            { Circle: { } circle } => ($"st_dwithin(p.position, {Center}, $7)", $"st_distance(p.position, {Center})", new object?[] { circle.Lon, circle.Lat, circle.Metres }),
            { Box: { } box } => (
                $"st_y(p.position::geometry) between $6 and $8 and (case when $5::float8 <= $7 then {Lon} between $5 and $7 else {Lon} >= $5 or {Lon} <= $7 end)", "null::float8",
                [box.West, box.South, box.East, box.North]),
            _ => ("true", "null::float8", []),
        };
        return snapshot.Connection.Query($"""
            select p.id, p.source_key, coalesce(p.name, p.external_id), st_y(p.position::geometry), {Lon}, p.elevation, {distance}, {values}, p.external_id
            from weather.point p left join weather.typical t on t.point_id = p.id and {Enough}
            where p.kind = 'station' and {area} and (t.point_id is not null or p.id = any (${5 + position.Length}))
            group by p.id
            """,
            row => new Station(
                row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetDouble(3), row.GetDouble(4), row.Optional<float?>(5), row.Optional<double?>(6),
                [
                    .. Quantity.All.Select((quantity, i) =>
                        (entered[row.GetInt64(0)].FirstOrDefault(e => e.Quantity == quantity.Key)?.Number ?? row.Optional<float?>(7 + i)) is { } value
                            ? quantity.Round(value) : (double?)null),
                ], row.GetString(7 + Quantity.All.Count)),
            snapshot.CancellationToken,
            [criteria.Month, recentFrom, TypicalWeather.MinYears, TypicalWeather.MinRecentYears, .. position, entered.Select(e => e.Key).ToArray()]);
    }

    private const string Center = "st_setsrid(st_makepoint($5, $6), 4326)::geography";
    private const string Lon = "st_x(p.position::geometry)";

    /// <summary>The years that a value needs, as for the question about a place.</summary>
    private const string Enough = "(t.years >= $3 or t.from_year >= $2 and t.years >= $4)";

    private static Task<List<(long Point, Quantity Quantity, ReferenceYears Years)>> Years(WeatherSnapshot snapshot, long[] points, int recentFrom) => snapshot.Connection.Query(
        $"select t.point_id, t.quantity, t.from_year, t.until_year, t.years, t.from_year >= $2 from weather.typical t where t.point_id = any ($1) and {Enough}",
        row => (row.GetInt64(0), Quantity.All.First(q => q.Key == row.GetString(1)),
            new ReferenceYears(row.GetInt32(2), row.GetInt32(3), row.GetInt32(4), row.GetBoolean(5))),
        snapshot.CancellationToken, points, recentFrom, TypicalWeather.MinYears, TypicalWeather.MinRecentYears);

    /// <summary>Without the value to sort by at the end. At the same place the station that knows more comes first.</summary>
    private static IEnumerable<Station> Sorted(List<Station> stations, ClimateCriteria criteria)
    {
        var quantity = Quantity.All.FirstOrDefault(q => q.Field == criteria.SortField);
        var keyed = stations.Select(s => (Station: s, Key: criteria.SortField switch
        {
            ClimateCriteria.Distance => Math.Round(s.Metres!.Value / 1000),
            ClimateCriteria.DayLengthField => criteria.DayLength(s.Lat),
            _ => s.Value(quantity!),
        }));
        return keyed.OrderBy(k => k.Key is null).ThenBy(k => criteria.Descending ? -k.Key : k.Key).ThenByDescending(k => k.Station.Known).ThenBy(k => k.Station.Metres)
            .ThenBy(k => k.Station.Id).Select(k => k.Station);
    }

    /// <summary>The first station of a place stands for the others there.</summary>
    /// <returns>The results, and whether there are more places than that.</returns>
    private static (List<(Station Station, int Nearby)> Results, bool More) Together(IEnumerable<Station> sorted, int limit)
    {
        var results = new List<(Station Station, int Nearby)>();
        var more = false;
        foreach (var station in sorted)
        {
            var at = results.FindIndex(r => IsSamePlace(r.Station, station));
            if (at >= 0)
            {
                results[at] = (results[at].Station, results[at].Nearby + 1);
            }
            else if (results.Count < limit)
            {
                results.Add((station, 0));
            }
            else
            {
                more = true;
            }
        }

        return (results, more);
    }

    private static bool IsSamePlace(Station a, Station b)
    {
        if (Math.Abs(a.Elevation - b.Elevation ?? 0) > Place.MaxElevationDifference || double.DegreesToRadians(Math.Abs(a.Lat - b.Lat)) * EarthMetres > SamePlaceMetres)
        {
            return false;
        }

        var (north, east) = (Math.Sin(double.DegreesToRadians(a.Lat - b.Lat) / 2), Math.Sin(double.DegreesToRadians(a.Lon - b.Lon) / 2));
        var chord = north * north + Math.Cos(double.DegreesToRadians(a.Lat)) * Math.Cos(double.DegreesToRadians(b.Lat)) * east * east;
        return 2 * EarthMetres * Math.Asin(Math.Min(1, Math.Sqrt(chord))) <= SamePlaceMetres;
    }

    /// <param name="Values">Rounded, in the order of <see cref="Quantity.All"/>.</param>
    private sealed record Station(long Id, string Source, string Name, double Lat, double Lon, float? Elevation, double? Metres, double?[] Values, string ExternalId)
    {
        public int Known { get; } = Values.Count(v => v is not null);

        public double? Value(Quantity quantity)
        {
            for (var i = 0; i < Values.Length; i++)
            {
                if (ReferenceEquals(Quantity.All[i], quantity))
                {
                    return Values[i];
                }
            }

            throw new ArgumentException(null, nameof(quantity));
        }
    }
}
