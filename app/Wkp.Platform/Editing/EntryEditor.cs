using System.Text.Json;
using Wkp.Platform.Api;
using Wkp.Platform.Climate;
using Wkp.Platform.Forecasts;
using Wkp.Platform.Store;

namespace Wkp.Platform.Editing;

/// <summary>A value to enter. It holds at a station, or around a position.</summary>
/// <param name="Field">The name of the value in answers, such as <c>temperatureMax</c>.</param>
/// <param name="Value">In the unit of the answers. Only the field <c>condition</c> takes <paramref name="Condition"/> instead.</param>
/// <param name="Month">1 to 12, for a value of the typical weather. Otherwise <paramref name="Date"/> is needed.</param>
/// <param name="Date">Today or one of the nine days after it, at the place.</param>
/// <param name="Reason">Why the value is entered.</param>
/// <param name="Origin">Where it is from. The license there has to allow to store it and to hand it on.</param>
/// <param name="Station">A station for a month, or a place of a forecast for a day.</param>
/// <param name="Lat">With <paramref name="Lon"/> and <paramref name="RadiusKm"/>, if there is no station.</param>
/// <param name="Elevation">Of the position, in metres. The value does not hold at another height then.</param>
/// <param name="RadiusKm">Up to 50.</param>
/// <param name="Place">The name of the place.</param>
/// <param name="Replaces">The entry that is there already. It is retracted.</param>
public sealed record EnterValue(
    string Field, string Reason, string Origin, double? Value, Condition? Condition, int? Month, DateOnly? Date, StationReference? Station, double? Lat, double? Lon,
    double? Elevation, double? RadiusKm, string? Place, Guid? Replaces);

/// <param name="Note">Why.</param>
public sealed record RetractEntry(string? Note = null);

/// <summary>Enters and retracts values. Nothing is ever changed or deleted, so the entries are their own history.</summary>
public sealed class EntryEditor(WeatherReader weather, WeatherWriter writer, TimeProvider clock)
{
    private const int MaxText = 1_000;
    private const int MaxName = 200;

    /// <summary>Entries this close to each other are for the same place.</summary>
    private const int SamePlaceMetres = 1;

    public async Task<EntryInfo> Enter(string actor, EnterValue request, CancellationToken cancellationToken)
    {
        if (request.Month is null == request.Date is null || request.Month is < 1 or > 12)
        {
            throw ProblemException.Invalid("An entry needs either 'month' from 1 to 12 or 'date'.");
        }

        var value = EditableValue.Named(request.Field, ofDay: request.Date is not null);
        CheckValue(value, request);
        var reason = Text(request.Reason, "reason", MaxText);
        var origin = Text(request.Origin, "origin", MaxText);
        var name = string.IsNullOrWhiteSpace(request.Place) ? null : Text(request.Place, "place", MaxName);
        var id = Guid.CreateVersion7(clock.GetUtcNow());
        await writer.Write(new(actor, "enter"), async change =>
        {
            var snapshot = new WeatherSnapshot(change.Connection, cancellationToken);
            var (place, point, radius) = request.Station is { } station ? await At(snapshot, station, request) : Around(request);
            CheckDate(request.Date, place);
            await Replace(change, actor, request, value, place, point, cancellationToken);
            var known = (await ImportedValues.Read(snapshot, [(place, value, request.Month, request.Date)], clock.GetUtcNow()))[0];
            await change.Connection.Execute("""
                insert into weather.entry (
                  id, point_id, position, radius_metres, month, day, valid_until, quantity, value, known, reason, origin, recorded_by, recorded_revision, place, elevation)
                values ($1, $2, st_setsrid(st_makepoint($3, $4), 4326)::geography, $5, $6, $7, $7, $8, $9::jsonb, $10::jsonb, $11, $12, $13, $14, $15, $16)
                """, cancellationToken,
                id, point, place.Lon, place.Lat, radius, request.Month, request.Date, value.Key,
                value.IsCondition ? JsonSerializer.Serialize(ForecastValue.Conditions[(int)request.Condition!.Value]) : JsonSerializer.Serialize(request.Value!.Value),
                known?.Json(), reason, origin, actor, change.Revision, name, place.Elevation);
            return true;
        }, cancellationToken);
        return await One(id, cancellationToken);
    }

    public async Task<EntryInfo> Retract(string actor, Guid id, string? note, CancellationToken cancellationToken)
    {
        var reason = string.IsNullOrWhiteSpace(note) ? null : Text(note, "note", MaxText);
        await writer.Write(new(actor, "retract", reason), async change =>
        {
            await Counting(change, id, cancellationToken);
            await Retract(change, actor, id, cancellationToken);
            return true;
        }, cancellationToken);
        return await One(id, cancellationToken);
    }

    /// <summary>The import has changed, and the entry is right nevertheless.</summary>
    public async Task<EntryInfo> Keep(string actor, Guid id, CancellationToken cancellationToken)
    {
        await writer.Write(new(actor, "keep"), async change =>
        {
            var entry = await Counting(change, id, cancellationToken);
            await change.Connection.Execute(
                "insert into weather.entry_review (entry_id, known, reviewed_by, reviewed_revision) values ($1, $2::jsonb, $3, $4)", cancellationToken,
                id, entry.Now?.Json(), actor, change.Revision);
            return true;
        }, cancellationToken);
        return await One(id, cancellationToken);
    }

    private Task<EntryInfo> One(Guid id, CancellationToken cancellationToken) => weather.Read(snapshot => One(snapshot, id), cancellationToken);

    private async Task<EntryInfo> One(WeatherSnapshot snapshot, Guid id) =>
        (await EntryReader.Read(snapshot, "id = $2", [id], clock.GetUtcNow(), people: true)).SingleOrDefault() ?? throw ProblemException.NotFound($"There is no entry {id}.");

    private async Task<EntryInfo> Counting(WeatherChange change, Guid id, CancellationToken cancellationToken) =>
        await One(new WeatherSnapshot(change.Connection, cancellationToken), id) is { State: EntryState.Current or EntryState.Review } entry
            ? entry
            : throw ProblemException.Conflict("The entry does not count any more.");

    private static Task Retract(WeatherChange change, string actor, Guid id, CancellationToken cancellationToken) => change.Connection.Execute(
        "update weather.entry set retracted_by = $2, retracted_revision = $3 where id = $1", cancellationToken, id, actor, change.Revision);

    private static void CheckValue(EditableValue value, EnterValue request)
    {
        if (value.IsCondition ? request.Condition is null || request.Value is not null : request.Value is null || request.Condition is not null)
        {
            throw ProblemException.Invalid(value.IsCondition ? "The field 'condition' needs 'condition' and no 'value'." : "The field needs 'value' and no 'condition'.");
        }

        if (request.Value is { } number && !(number >= value.Min && number <= value.Max))
        {
            throw ProblemException.Invalid(FormattableString.Invariant($"'value' must be from {value.Min} to {value.Max}."));
        }
    }

    private static string Text(string text, string name, int max) => text.Trim() is { Length: > 0 } trimmed && trimmed.Length <= max
        ? trimmed
        : throw ProblemException.Invalid($"'{name}' must have 1 to {max} characters.");

    /// <summary>Beyond, a source has no forecast that the entry could go before.</summary>
    private void CheckDate(DateOnly? date, Place place)
    {
        var today = PlaceTime.Today(place.TimeZone, clock.GetUtcNow());
        if (date is { } day && (day < today || day >= today.AddDays(Forecasts.Forecasts.Days)))
        {
            throw ProblemException.Invalid($"'date' must be today at the place or one of the {Forecasts.Forecasts.Days - 1} days after it.");
        }
    }

    private static async Task<(Place Place, long? Point, int? Radius)> At(WeatherSnapshot snapshot, StationReference station, EnterValue request)
    {
        if (request is not { Lat: null, Lon: null, RadiusKm: null, Elevation: null })
        {
            throw ProblemException.Invalid("An entry holds either at a 'station' or around a position with 'radiusKm'.");
        }

        var found = (await snapshot.Connection.Query("""
            select id, st_y(position::geometry), st_x(position::geometry), elevation, kind from weather.point where source_key = $1 and external_id = $2
            """, row => (Id: row.GetInt64(0), Place: Place.Of(row.GetDouble(1), row.GetDouble(2), row.Optional<float?>(3)), Kind: row.GetString(4)),
            snapshot.CancellationToken, station.Source, station.Id)).SingleOrDefault();
        return found.Place is not null && found.Kind == (request.Month is null ? "forecast_place" : "station")
            ? (found.Place, found.Id, null)
            : throw ProblemException.Invalid(request.Month is null ? "There is no such place of a forecast." : "There is no such station.");
    }

    private static (Place Place, long? Point, int? Radius) Around(EnterValue request)
    {
        if (request is not { Lat: { } lat, Lon: { } lon, RadiusKm: { } radius })
        {
            throw ProblemException.Invalid("An entry needs a 'station', or 'lat', 'lon' and 'radiusKm'.");
        }

        return radius >= 0.001 && radius <= Place.MaxMetres / 1000
            ? (Place.Of(lat, lon, request.Elevation), null, (int)Math.Round(radius * 1000))
            : throw ProblemException.Invalid($"'radiusKm' must be from 0.001 to {Place.MaxMetres / 1000}.");
    }

    /// <summary>Two entries for the same are never there together. Whoever enters the second one has to know the first one.</summary>
    private async Task Replace(WeatherChange change, string actor, EnterValue request, EditableValue value, Place place, long? point, CancellationToken cancellationToken)
    {
        var there = await change.Connection.Query("""
            select id from weather.entry
            where retracted_revision is null and quantity = $1 and month is not distinct from $2::int and day is not distinct from $3::date
              and case when $4::bigint is null
                then radius_metres is not null and st_dwithin(position, st_setsrid(st_makepoint($5, $6), 4326)::geography, $7) else point_id = $4 end
            """, row => row.GetGuid(0), cancellationToken, value.Key, request.Month, request.Date, point, place.Lon, place.Lat, SamePlaceMetres);
        if (there.Count == 0 ? request.Replaces is not null : request.Replaces is not { } replaced || !there.Contains(replaced))
        {
            throw ProblemException.Conflict(there.Count == 0
                ? "The entry to replace does not count there any more."
                : "Somebody entered a value there already. Name it in 'replaces' to put yours in its place.");
        }

        foreach (var id in there)
        {
            await Retract(change, actor, id, cancellationToken);
        }
    }
}
