using Wkp.Platform.Store;

namespace Wkp.Platform.Climate;

public enum OriginKind
{
    /// <summary>From the measurements of a station.</summary>
    Measured,
}

/// <summary>Where the values of one quantity are from.</summary>
/// <param name="Source">The key of the source.</param>
/// <param name="Elevation">Of the station, in metres. Missing when the source does not know it.</param>
/// <param name="ElevationDifference">How much higher the station is than the place, in metres.</param>
/// <param name="Years">How many years the month with the fewest of them has.</param>
/// <param name="Recent">Whether the values describe the last ten years. Otherwise older ones are included.</param>
public sealed record Origin(
    OriginKind Kind, string Source, string Station, double DistanceKm, double? Elevation, double? ElevationDifference, int FromYear, int UntilYear, int Years, bool Recent);

/// <summary>What is typical, without the values nobody knows.</summary>
/// <param name="TemperatureMax">The average of the daily maximum, in degrees Celsius.</param>
/// <param name="TemperatureMin">The average of the daily minimum, in degrees Celsius.</param>
/// <param name="RainDayShare">The share of days with at least 1 mm of rain, from 0 to 1.</param>
/// <param name="RainAmount">Millimetres per month.</param>
/// <param name="SunshineHours">Hours per day.</param>
/// <param name="DayLength">Hours from sunrise to sunset.</param>
/// <param name="Text">The traits as a short sentence.</param>
public sealed record TypicalValues(
    double? TemperatureMax, double? TemperatureMin, double? RainDayShare, double? RainAmount, double? SunshineHours, double DayLength, WeatherTraits Traits, string? Text);

/// <param name="Month">1 to 12.</param>
public sealed record TypicalMonth(int Month, TypicalValues Values);

/// <param name="Origins">By the name of the value.</param>
public sealed record ClimateAnswer(
    Place Place, IReadOnlyList<TypicalMonth> Months, IReadOnlyDictionary<string, Origin> Origins, IReadOnlyList<Note> Notes, IReadOnlyList<SourceInfo> Sources);

/// <param name="From">The first day that the values are for.</param>
public sealed record TypicalPeriod(DateOnly From, DateOnly Until, TypicalValues Values, IReadOnlyDictionary<string, Origin> Origins);

/// <summary>What is typical at a place, from the stations around it.</summary>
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
            return (known, await sources.Named(snapshot, known.Values.Select(k => k.Origin.Source)));
        }, cancellationToken);
        var months = Enumerable.Range(1, 12).Select(month =>
        {
            var (first, last) = DaysOf(month);
            return new TypicalMonth(month, Values(known, place, first, last, language));
        });
        return new(place, [.. months], Origins(known), [.. About(known, place, language)], credits);
    }

    /// <summary>In any year that is no leap year.</summary>
    internal static (DateOnly First, DateOnly Last) DaysOf(int month) => (new(2026, month, 1), new(2026, month, DateTime.DaysInMonth(2026, month)));

    /// <summary>The average of some days.</summary>
    internal static TypicalPeriod Period(Dictionary<Quantity, Claim> known, Place place, DateOnly from, DateOnly until, Language language) =>
        new(from, until, Values(known, place, from, until, language), Origins(known));

    /// <summary>For each quantity the values that count: of the nearest station with enough recent years, else of the nearest one with older years.</summary>
    internal static async Task<Dictionary<Quantity, Claim>> Read(WeatherSnapshot snapshot, Place place, DateTimeOffset now)
    {
        var claims = await snapshot.Connection.Query("""
            with place as (select st_setsrid(st_makepoint($1, $2), 4326)::geography as position),
            near as (
              select p.id, p.source_key, p.external_id, p.name, p.elevation, st_distance(p.position, place.position) as metres
              from weather.point p, place
              where p.kind = 'station' and st_dwithin(p.position, place.position, $4) and ($3::float8 is null or abs(p.elevation - $3) <= $5))
            select distinct on (t.quantity)
              t.quantity, t.months, t.from_year, t.until_year, t.years, t.from_year >= $6 as recent, n.source_key, coalesce(n.name, n.external_id), n.metres, n.elevation
            from near n join weather.typical t on t.point_id = n.id
            where t.years >= $7 or t.from_year >= $6 and t.years >= $8
            order by t.quantity, recent desc, n.metres, t.years desc, n.source_key, n.external_id
            """,
            row => (Quantity: Quantity.All.First(q => q.Key == row.GetString(0)), Claim: new Claim(row.GetFieldValue<float[]>(1), new(
                OriginKind.Measured, row.GetString(6), row.GetString(7), Math.Round(row.GetDouble(8) / 1000, 1),
                row.Optional<float?>(9) is { } height ? Math.Round(height) : null, row.Optional<float?>(9) - place.Elevation is { } higher ? Math.Round(higher) : null,
                row.GetInt32(2), row.GetInt32(3), row.GetInt32(4), row.GetBoolean(5)))),
            snapshot.CancellationToken, place.Lon, place.Lat, place.Elevation, Place.MaxMetres, Place.MaxElevationDifference,
            now.Year - RecentYears, MinYears, MinRecentYears);
        return claims.ToDictionary(c => c.Quantity, c => c.Claim);
    }

    /// <summary>The months count by how many days of the period they have.</summary>
    private static TypicalValues Values(Dictionary<Quantity, Claim> known, Place place, DateOnly from, DateOnly until, Language language)
    {
        var days = Enumerable.Range(0, until.DayNumber - from.DayNumber + 1).Select(i => from.AddDays(i).Month - 1).ToArray();
        return Values(quantity => known.TryGetValue(quantity, out var claim) ? days.Average(month => (double)claim.Months[month]) : null, place.Lat, from, until, language);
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

    private static Dictionary<string, Origin> Origins(Dictionary<Quantity, Claim> known) => known.ToDictionary(k => k.Key.Field, k => k.Value.Origin);

    /// <param name="elevation">Whether to say that the elevation is missing.</param>
    internal static IEnumerable<Note> About(Dictionary<Quantity, Claim> known, Place place, Language language, bool elevation = true)
    {
        if (known.Count > 0)
        {
            yield return Notes.NoForecast(language);
        }

        var unknown = Quantity.All.Where(q => !known.ContainsKey(q)).ToList();
        if (unknown.Count > 0)
        {
            yield return Notes.Unknown(unknown, language);
        }

        var older = Quantity.All.Where(q => known.TryGetValue(q, out var claim) && !claim.Origin.Recent).ToList();
        if (older.Count > 0)
        {
            yield return Notes.OlderYears(older, language);
        }

        if (elevation && place.Elevation is null && known.Count > 0)
        {
            yield return Notes.ElevationUnknown(language);
        }
    }

    internal sealed record Claim(float[] Months, Origin Origin);
}
