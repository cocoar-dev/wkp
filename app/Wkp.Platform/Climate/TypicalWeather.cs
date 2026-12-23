using Wkp.Platform.Editing;
using Wkp.Platform.Store;

namespace Wkp.Platform.Climate;

public enum OriginKind
{
    /// <summary>From the measurements of a station.</summary>
    Measured,
}

/// <summary>Where the values of one quantity are from.</summary>
/// <param name="Source">The key of the source.</param>
/// <param name="StationId">The identifier of the station at the source.</param>
/// <param name="Elevation">Of the station, in metres. Missing when the source does not know it.</param>
/// <param name="ElevationDifference">How much higher the station is than the place, in metres.</param>
/// <param name="Years">How many years the month with the fewest of them has.</param>
/// <param name="Recent">Whether the values describe the last ten years. Otherwise older ones are included.</param>
public sealed record Origin(
    OriginKind Kind, string Source, string Station, string StationId, double Lat, double Lon, double DistanceKm, double? Elevation, double? ElevationDifference, int FromYear, int UntilYear,
    int Years, bool Recent);

/// <summary>What is typical, without the values nobody knows.</summary>
/// <param name="TemperatureMax">The average of the daily maximum, in degrees Celsius.</param>
/// <param name="TemperatureMin">The average of the daily minimum, in degrees Celsius.</param>
/// <param name="RainDayShare">The share of days with at least 1 mm of rain, from 0 to 1.</param>
/// <param name="RainAmount">Millimetres per month.</param>
/// <param name="SunshineHours">Hours per day.</param>
/// <param name="DayLength">Hours from sunrise to sunset.</param>
/// <param name="Text">The traits as a short sentence.</param>
public sealed record TypicalValues(
    double? TemperatureMax, double? TemperatureMin, double? RainDayShare, double? RainAmount, double? SunshineHours, double DayLength, WeatherTraits Traits, string? Text)
{
    internal double? Of(Quantity quantity) =>
        quantity == Quantity.TemperatureMax ? TemperatureMax
        : quantity == Quantity.TemperatureMin ? TemperatureMin
        : quantity == Quantity.RainDayShare ? RainDayShare
        : quantity == Quantity.RainAmount ? RainAmount
        : SunshineHours;
}

/// <param name="Month">1 to 12.</param>
public sealed record TypicalMonth(int Month, TypicalValues Values);

/// <param name="Origins">By the name of the value, for the values of the imports.</param>
/// <param name="Entries">The values that people entered.</param>
public sealed record ClimateAnswer(
    Place Place, IReadOnlyList<TypicalMonth> Months, IReadOnlyDictionary<string, Origin> Origins, IReadOnlyList<EnteredValue> Entries, IReadOnlyList<Note> Notes, IReadOnlyList<SourceInfo> Sources);

/// <param name="From">The first day that the values are for.</param>
/// <param name="Origins">By the name of the value, for the values of the imports.</param>
/// <param name="Entries">The values that people entered. The one of a month counts for its days.</param>
public sealed record TypicalPeriod(
    DateOnly From, DateOnly Until, TypicalValues Values, IReadOnlyDictionary<string, Origin> Origins, IReadOnlyList<EnteredValue> Entries);

/// <summary>What is typical at a place, from what people entered and from the stations around it.</summary>
public sealed class TypicalWeather(WeatherReader weather, Sources sources, TimeProvider clock)
{
    /// <summary>The last ten complete years, or the ten before the last one until the import of a new year has run.</summary>
    internal const int RecentYears = 11;
    internal const int MinYears = 10;
    internal const int MinRecentYears = 8;

    /// <summary>The twelve months at a place.</summary>
    public async Task<ClimateAnswer> Year(double lat, double lon, double? elevation, Language language, CancellationToken cancellationToken)
    {
        var place = Place.Of(lat, lon, elevation);
        var (known, credits) = await weather.Read(async snapshot =>
        {
            var known = await Read(snapshot, place, clock.GetUtcNow());
            return (known, await sources.Named(snapshot, known.Origins(AllMonths).Values.Select(o => o.Source)));
        }, cancellationToken);
        var months = Enumerable.Range(1, 12).Select(month =>
        {
            var (first, last) = DaysOf(month);
            return new TypicalMonth(month, Values(known, place, first, last, language));
        });
        return new(
            place, [.. months], known.Origins(AllMonths), known.Entries(AllMonths),
            [.. About(known, AllMonths, q => AllMonths.All(month => known.Value(q, month) is null), place, language)], credits);
    }

    /// <summary>In any year that is no leap year.</summary>
    internal static (DateOnly First, DateOnly Last) DaysOf(int month) => (new(2026, month, 1), new(2026, month, DateTime.DaysInMonth(2026, month)));

    /// <summary>The average of some days.</summary>
    internal static TypicalPeriod Period(Known known, Place place, DateOnly from, DateOnly until, Language language)
    {
        var months = Days(from, until).Distinct().ToArray();
        return new(from, until, Values(known, place, from, until, language), known.Origins(months), known.Entries(months));
    }

    private static readonly int[] AllMonths = [.. Enumerable.Range(1, 12)];

    /// <summary>The month of each day.</summary>
    private static IEnumerable<int> Days(DateOnly from, DateOnly until) =>
        Enumerable.Range(0, until.DayNumber - from.DayNumber + 1).Select(i => from.AddDays(i).Month);

    /// <summary>All that is known at the place. What people entered goes before the imports.</summary>
    internal static async Task<Known> Read(WeatherSnapshot snapshot, Place place, DateTimeOffset now) =>
        new((await Imported(snapshot, [place], now))[0], await Editing.Entries.OfMonths(snapshot, place));

    /// <summary>
    /// What the imports say. For each quantity the values of the nearest station with enough recent years, else of the nearest one with
    /// older years.
    /// </summary>
    /// <returns>For each place in the same order.</returns>
    internal static async Task<IReadOnlyList<Dictionary<Quantity, Claim>>> Imported(WeatherSnapshot snapshot, IReadOnlyList<Place> places, DateTimeOffset now)
    {
        var claims = await snapshot.Connection.Query("""
            with place as (
              select nr, elevation, st_setsrid(st_makepoint(lon, lat), 4326)::geography as position
              from unnest($1::float8[], $2::float8[], $3::float8[]) with ordinality as asked (lon, lat, elevation, nr)),
            near as (
              select place.nr, p.id, p.source_key, p.external_id, p.name, p.elevation, p.position, st_distance(p.position, place.position) as metres
              from place join weather.point p on p.kind = 'station' and st_dwithin(p.position, place.position, $4)
                and (place.elevation is null or abs(p.elevation - place.elevation) <= $5))
            select distinct on (n.nr, t.quantity)
              n.nr, t.quantity, t.months, t.from_year, t.until_year, t.years, t.from_year >= $6 as recent, n.source_key, coalesce(n.name, n.external_id), n.external_id,
              st_y(n.position::geometry), st_x(n.position::geometry), n.metres, n.elevation, n.id
            from near n join weather.typical t on t.point_id = n.id
            where t.years >= $7 or t.from_year >= $6 and t.years >= $8
            order by n.nr, t.quantity, recent desc, n.metres, t.years desc, n.source_key, n.external_id
            """,
            row =>
            {
                var place = (int)row.GetInt64(0) - 1;
                var (metres, height) = (row.GetDouble(12), row.Optional<float?>(13));
                return (Place: place, Quantity: Quantity.All.First(q => q.Key == row.GetString(1)), Claim: new Claim(
                    row.GetFieldValue<float[]>(2),
                    new(
                        OriginKind.Measured, row.GetString(7), row.GetString(8), row.GetString(9), Math.Round(row.GetDouble(10), 4), Math.Round(row.GetDouble(11), 4),
                        Math.Round(metres / 1000, 1), height is { } own ? Math.Round(own) : null, height - places[place].Elevation is { } higher ? Math.Round(higher) : null,
                        row.GetInt32(3), row.GetInt32(4), row.GetInt32(5), row.GetBoolean(6)),
                    row.GetInt64(14), metres));
            },
            snapshot.CancellationToken, places.Select(p => p.Lon).ToArray(), places.Select(p => p.Lat).ToArray(), places.Select(p => p.Elevation).ToArray(),
            Place.MaxMetres, Place.MaxElevationDifference, now.Year - RecentYears, MinYears, MinRecentYears);
        var found = places.Select(_ => new Dictionary<Quantity, Claim>()).ToList();
        foreach (var claim in claims)
        {
            found[claim.Place].Add(claim.Quantity, claim.Claim);
        }

        return found;
    }

    /// <summary>The months count by how many days of the period they have.</summary>
    private static TypicalValues Values(Known known, Place place, DateOnly from, DateOnly until, Language language)
    {
        var days = Days(from, until).ToArray();
        return Values(quantity => days.All(month => known.Value(quantity, month) is not null) ? days.Average(month => known.Value(quantity, month)) : null,
            place.Lat, from, until, language);
    }

    /// <param name="average">Of the days, not rounded.</param>
    internal static TypicalValues Values(Func<Quantity, double?> average, double lat, DateOnly from, DateOnly until, Language language)
    {
        double? Value(Quantity quantity) => average(quantity) is { } value ? quantity.Round(value) : null;
        var temperature = Value(Quantity.TemperatureMax);
        var (share, amount) = (Value(Quantity.RainDayShare), Value(Quantity.RainAmount));
        var sunshine = Value(Quantity.SunshineHours);
        // From the rounded values, so that the words fit the numbers beside them.
        var traits = Traits.Of(temperature, sunshine, share, amount);
        return new(temperature, Value(Quantity.TemperatureMin), share, amount, sunshine, DayLength(lat, from, until),
            traits, Traits.Sentence(traits, language));
    }

    internal static double DayLength(double lat, DateOnly from, DateOnly until) => Math.Round(Sun.AverageHours(lat, from, until), 1);

    /// <param name="months">Those that the answer is about.</param>
    /// <param name="isUnknown">Whether the answer lacks the value.</param>
    /// <param name="elevation">Whether to say that the elevation is missing.</param>
    internal static IEnumerable<Note> About(Known known, int[] months, Func<Quantity, bool> isUnknown, Place place, Language language, bool elevation = true)
    {
        var unknown = Quantity.All.Where(isUnknown).ToList();
        if (unknown.Count < Quantity.All.Count)
        {
            yield return Notes.NoForecast(language);
        }

        if (unknown.Count > 0)
        {
            yield return Notes.Unknown(unknown, language);
        }

        if (known.Entries(months).Count > 0)
        {
            yield return Notes.Entered(language);
        }

        var origins = known.Origins(months);
        var older = Quantity.All.Where(q => origins.TryGetValue(q.Field, out var origin) && !origin.Recent).ToList();
        if (older.Count > 0)
        {
            yield return Notes.OlderYears(older, language);
        }

        if (elevation && place.Elevation is null && origins.Count > 0)
        {
            yield return Notes.ElevationUnknown(language);
        }
    }

    /// <summary>For the days of a period.</summary>
    internal static IEnumerable<Note> About(Known known, TypicalPeriod period, Place place, Language language, bool elevation) =>
        About(known, [.. Days(period.From, period.Until).Distinct()], q => period.Values.Of(q) is null, place, language, elevation);

    /// <param name="Metres">From the place to the station.</param>
    internal sealed record Claim(float[] Months, Origin Origin, long Point, double Metres);

    /// <summary>The values of the twelve months at a place, each one entered by a person or imported.</summary>
    internal sealed class Known(Dictionary<Quantity, Claim> imported, List<Entry> entries)
    {
        /// <summary>The first one that counts, by its value and month.</summary>
        private readonly Dictionary<(Quantity Quantity, int Month), Entry> _entered = entries
            .Select(e => (Quantity: Quantity.All.First(q => q.Key == e.Quantity), Entry: e))
            .Where(e => e.Entry.CountsBefore(imported.GetValueOrDefault(e.Quantity)?.Point, imported.GetValueOrDefault(e.Quantity)?.Metres ?? 0))
            .GroupBy(e => (e.Quantity, e.Entry.Month!.Value)).ToDictionary(g => g.Key, g => g.First().Entry);

        public Claim? Import(Quantity quantity) => imported.GetValueOrDefault(quantity);

        public Entry? Entry(Quantity quantity, int month) => _entered.GetValueOrDefault((quantity, month));

        public double? Value(Quantity quantity, int month) => Entry(quantity, month)?.Number ?? Import(quantity)?.Months[month - 1];

        /// <summary>Of the imported values in some months, by the name of the value.</summary>
        public Dictionary<string, Origin> Origins(int[] months) => imported.Where(i => months.Any(month => Entry(i.Key, month) is null))
            .ToDictionary(i => i.Key.Field, i => i.Value.Origin);

        public List<EnteredValue> Entries(int[] months) =>
        [
            .. from quantity in Quantity.All
               from month in months
               let entry = Entry(quantity, month)
               where entry is not null
               select entry.As(quantity.Field),
        ];
    }
}
