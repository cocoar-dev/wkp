using Wkp.Platform.Api;
using Wkp.Platform.Store;

namespace Wkp.Platform.Climate;

/// <param name="Elevation">In metres. Without it the height of the stations cannot be checked.</param>
public sealed record Place(double Lat, double Lon, double? Elevation, string TimeZone);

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

/// <param name="Typical">Average values for the days that have no forecast. They are not for a single day.</param>
public sealed record WeatherAnswer(Place Place, TypicalPeriod Typical, IReadOnlyList<Note> Notes, IReadOnlyList<SourceInfo> Sources);

/// <summary>What is typical at a place, from the stations around it.</summary>
public sealed class TypicalWeather(WeatherReader weather, Sources sources, TimeProvider clock)
{
    private const int MaxDays = 62;
    private const double MaxMetres = 50_000;
    private const double MaxElevationDifference = 300;

    /// <summary>Today and the nine days after it could have a forecast.</summary>
    private const int ForecastDays = 10;

    /// <summary>The last ten complete years, or the ten before the last one until the import of a new year has run.</summary>
    private const int RecentYears = 11;
    private const int MinYears = 10;
    private const int MinRecentYears = 8;

    /// <summary>The twelve months at a place.</summary>
    public async Task<ClimateAnswer> Year(double lat, double lon, double? elevation, Language language, CancellationToken cancellationToken)
    {
        var place = Check(lat, lon, elevation);
        var (known, credits) = await Read(place, cancellationToken);
        // Any year that is no leap year.
        var months = Enumerable.Range(1, 12).Select(month =>
        {
            var first = new DateOnly(2026, month, 1);
            return new TypicalMonth(month, Values(known, place, first, first.AddMonths(1).AddDays(-1), language));
        });
        return new(place, [.. months], Origins(known), [.. About(known, place, language)], credits);
    }

    /// <summary>The weather at a place from one day until another.</summary>
    public async Task<WeatherAnswer> Period(
        double lat, double lon, double? elevation, DateOnly from, DateOnly until, Language language, CancellationToken cancellationToken)
    {
        var place = Check(lat, lon, elevation);
        if (until < from)
        {
            throw ProblemException.Invalid("'until' must not be before 'from'.");
        }

        if (until.DayNumber - from.DayNumber >= MaxDays)
        {
            throw ProblemException.Invalid($"A period has at most {MaxDays} days.");
        }

        var today = PlaceTime.Today(place.TimeZone, clock.GetUtcNow());
        if (until < today)
        {
            throw new ProblemException(StatusCodes.Status400BadRequest, "period_past", "The period is over at the place.");
        }

        var first = from < today ? today : from;
        var (known, credits) = await Read(place, cancellationToken);
        List<Note> notes = [.. About(known, place, language)];
        if (known.Count > 0 && first.DayNumber < today.DayNumber + ForecastDays)
        {
            notes.Add(Notes.ForecastMissing(language));
        }

        if (from < today)
        {
            notes.Add(Notes.PastDays(language));
        }

        return new(place, new(first, until, Values(known, place, first, until, language), Origins(known)), notes, credits);
    }

    private static Place Check(double lat, double lon, double? elevation)
    {
        // Not a number is in no range.
        if (lat is not (>= -90 and <= 90) || lon is not (>= -180 and <= 180))
        {
            throw ProblemException.Invalid("'lat' must be from -90 to 90 and 'lon' from -180 to 180.");
        }

        return elevation is null or (>= -500 and <= 9000)
            ? new(lat, lon, elevation, PlaceTime.Zone(lat, lon))
            : throw ProblemException.Invalid("'elevation' must be from -500 to 9000 metres.");
    }

    /// <summary>For each quantity the values that count: of the nearest station with enough recent years, else of the nearest one with older years.</summary>
    private Task<(Dictionary<Quantity, Claim> Known, IReadOnlyList<SourceInfo> Sources)> Read(Place place, CancellationToken cancellationToken) =>
        weather.Read(async snapshot =>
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
                snapshot.CancellationToken, place.Lon, place.Lat, place.Elevation, MaxMetres, MaxElevationDifference,
                clock.GetUtcNow().Year - RecentYears, MinYears, MinRecentYears);
            var used = claims.Select(c => c.Claim.Origin.Source).ToHashSet();
            return (claims.ToDictionary(c => c.Quantity, c => c.Claim),
                (IReadOnlyList<SourceInfo>)[.. (await sources.Read(snapshot)).Select(s => s.Source).Where(s => used.Contains(s.Key))]);
        }, cancellationToken);

    /// <summary>The months count by how many days of the period they have.</summary>
    private static TypicalValues Values(Dictionary<Quantity, Claim> known, Place place, DateOnly from, DateOnly until, Language language)
    {
        var days = Enumerable.Range(0, until.DayNumber - from.DayNumber + 1).Select(i => from.AddDays(i).Month - 1).ToArray();
        double? Average(Quantity quantity, int digits) =>
            known.TryGetValue(quantity, out var claim) ? Math.Round(days.Average(month => (double)claim.Months[month]), digits) : null;
        var temperature = Average(Quantity.TemperatureMax, 1);
        var (share, amount) = (Average(Quantity.RainDayShare, 2), Average(Quantity.RainAmount, 0));
        var sunshine = Average(Quantity.SunshineHours, 1);
        // From the rounded values, so that the words fit the numbers beside them.
        var traits = Traits.Of(temperature, sunshine, share, amount);
        return new(temperature, Average(Quantity.TemperatureMin, 1), share, amount, sunshine, Math.Round(DayLength.Average(place.Lat, from, until), 1),
            traits, Traits.Sentence(traits, language));
    }

    private static Dictionary<string, Origin> Origins(Dictionary<Quantity, Claim> known) => known.ToDictionary(k => k.Key.Field, k => k.Value.Origin);

    private static IEnumerable<Note> About(Dictionary<Quantity, Claim> known, Place place, Language language)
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

        if (place.Elevation is null && known.Count > 0)
        {
            yield return Notes.ElevationUnknown(language);
        }
    }

    private sealed record Claim(float[] Months, Origin Origin);
}
