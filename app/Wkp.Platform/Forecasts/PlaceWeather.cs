using Wkp.Platform.Api;
using Wkp.Platform.Climate;
using Wkp.Platform.Store;

namespace Wkp.Platform.Forecasts;

/// <param name="Elevation">Metres above sea level. Without it a station at another height may be used.</param>
/// <param name="From">The first day at the place, such as 2027-05-01.</param>
/// <param name="Until">The last day. A period has at most 62 days.</param>
public sealed record WeatherQuestion(double? Lat, double? Lon, double? Elevation, DateOnly? From, DateOnly? Until);

/// <param name="Forecast">The next days one by one, as far as somebody forecasts them.</param>
/// <param name="Typical">Average values for the days after them. They are not for a single day.</param>
public sealed record WeatherAnswer(Place Place, ForecastPeriod? Forecast, TypicalPeriod? Typical, IReadOnlyList<Note> Notes, IReadOnlyList<SourceInfo> Sources);

/// <summary>The weather at a place from one day until another: the forecast as far as it reaches, and what is typical after it.</summary>
public sealed class PlaceWeather(WeatherReader weather, Sources sources, TimeProvider clock)
{
    private const int MaxDays = 62;

    public async Task<WeatherAnswer> Answer(WeatherQuestion question, Language language, CancellationToken cancellationToken)
    {
        if (question is not { Lat: { } lat, Lon: { } lon, From: { } from, Until: { } until })
        {
            throw ProblemException.Invalid("A question needs 'lat', 'lon', 'from' and 'until'.");
        }

        var place = Place.Of(lat, lon, question.Elevation);
        if (until < from)
        {
            throw ProblemException.Invalid("'until' must not be before 'from'.");
        }

        if (until.DayNumber - from.DayNumber >= MaxDays)
        {
            throw ProblemException.Invalid($"A period has at most {MaxDays} days.");
        }

        var now = clock.GetUtcNow();
        var today = PlaceTime.Today(place.TimeZone, now);
        if (until < today)
        {
            throw new ProblemException(StatusCodes.Status400BadRequest, "period_past", "The period is over at the place.");
        }

        var first = from < today ? today : from;
        return await weather.Read(async snapshot =>
        {
            // The last day that could have a forecast.
            var horizon = today.AddDays(Forecasts.Days - 1);
            var (forecast, outdated) = first <= horizon
                ? await Forecasts.Read(snapshot, place, first, until < horizon ? until : horizon, now)
                : (null, false);
            var next = forecast?.Days[^1].Date.AddDays(1) ?? first;
            var known = next <= until ? await TypicalWeather.Read(snapshot, place, now) : null;
            var used = forecast?.Origins.Values.Select(o => o.Source).Concat(known?.Values.Select(k => k.Origin.Source) ?? []) ?? known!.Values.Select(k => k.Origin.Source);
            return new WeatherAnswer(
                place, forecast, known is null ? null : TypicalWeather.Period(known, place, next, until, language),
                [
                    .. from < today ? [Notes.PastDays(language)] : (Note[])[],
                    .. next <= horizon && next <= until ? [outdated ? Notes.ForecastOutdated(language) : Notes.ForecastMissing(language)] : (Note[])[],
                    .. forecast is null ? [] : About(forecast, place, language),
                    .. known is null ? [] : TypicalWeather.About(known, place, language, elevation: forecast is null),
                ],
                await sources.Named(snapshot, used));
        }, cancellationToken);
    }

    private static IEnumerable<Note> About(ForecastPeriod forecast, Place place, Language language)
    {
        var unknown = ForecastValue.Fields.Where(field => !forecast.Origins.ContainsKey(field)).ToList();
        if (unknown.Count > 0)
        {
            yield return Notes.ForecastUnknown(unknown, language);
        }

        if (forecast.Origins.Values.Any(o => o.ElevationAdjusted))
        {
            yield return Notes.ElevationAdjusted(language);
        }

        if (place.Elevation is null)
        {
            yield return Notes.ElevationUnknown(language);
        }
    }
}
