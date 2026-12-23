using Npgsql;
using Wkp.Platform.Climate;
using Wkp.Platform.Forecasts;
using Wkp.Platform.Store;

namespace Wkp.Platform.Editing;

public enum EntryState
{
    /// <summary>It goes before the imports.</summary>
    Current,

    /// <summary>It counts, but the import says something else by now. Somebody should look at it again.</summary>
    Review,

    /// <summary>It was for a day that is over.</summary>
    Expired,
    Retracted,
}

/// <summary>A station, or a place that a source forecasts for.</summary>
/// <param name="Source">The key of the source.</param>
/// <param name="Id">Its identifier at the source.</param>
public sealed record StationReference(string Source, string Id);

/// <summary>A value that a person entered, with all that is known about it.</summary>
/// <param name="Place">The name of the place or of the station.</param>
/// <param name="Station">Where it holds. Without it the value holds within <paramref name="RadiusKm"/>.</param>
/// <param name="Field">The name of the value in answers.</param>
/// <param name="Value">Missing when the entry is a <paramref name="Condition"/>.</param>
/// <param name="Known">What the imports said when somebody decided last. Missing when they said nothing.</param>
/// <param name="Now">What they say now. Only for an entry that counts.</param>
/// <param name="RecordedBy">Only for those who may edit, as every name of a person.</param>
/// <param name="RetractionNote">Why it was retracted, if somebody said so.</param>
public sealed record EntryInfo(
    Guid Id, EntryState State, string? Place, double Lat, double Lon, double? Elevation, StationReference? Station, double? RadiusKm, int? Month, DateOnly? Date, string Field,
    double? Value, Condition? Condition, string Reason, string Origin, KnownValue? Known, KnownValue? Now, DateTimeOffset RecordedAt, string? RecordedBy,
    DateTimeOffset? RetractedAt, string? RetractedBy, string? RetractionNote);

/// <param name="Current">How many there are that count, those to review included.</param>
/// <param name="Past">How many are retracted or expired.</param>
/// <param name="Review">How many somebody should look at again.</param>
public sealed record EntryList(IReadOnlyList<EntryInfo> Entries, int Current, int Past, int Review);

/// <summary>Reads entries for the people who maintain them.</summary>
public sealed class EntryReader(WeatherReader weather, TimeProvider clock)
{
    /// <summary>More than anybody reads. The counts are for all.</summary>
    private const int Listed = 200;

    /// <param name="past">Those that count no more instead of those that do.</param>
    /// <param name="people">Whether to name who did what.</param>
    public Task<EntryList> List(bool past, bool people, CancellationToken cancellationToken) => weather.Read(async snapshot =>
    {
        var recent = (await Read(snapshot, "not is_past", [], clock.GetUtcNow(), people)).ToLookup(e => e.State == EntryState.Expired);
        var current = recent[false].ToList();
        var entries = past
            ? [.. recent[true], .. await Read(snapshot, $"is_past order by greatest(recorded_at, retracted_at) desc limit {Listed}", [], clock.GetUtcNow(), people)]
            : current;
        var over = await snapshot.Connection.Query($"select count(*) filter (where is_past)::int from {Table}", row => row.GetInt32(0), snapshot.CancellationToken, clock.GetUtcNow());
        return new EntryList(
            [.. entries.OrderByDescending(e => e.State == EntryState.Review).ThenByDescending(e => e.RetractedAt ?? e.RecordedAt).Take(Listed)],
            current.Count, over[0] + recent[true].Count(), current.Count(e => e.State == EntryState.Review));
    }, cancellationToken);

    /// <summary>An entry for a day is past here when the day is over everywhere. At its place it can be over some hours before.</summary>
    private const string Table = """
        (select e.*, r.created_at as recorded_at, x.created_at as retracted_at, x.note, p.source_key, p.external_id, p.name,
          e.retracted_revision is not null or coalesce(e.valid_until < ($1::timestamptz at time zone 'utc' - interval '12 hours')::date, false) as is_past
        from weather.entry e join weather.revision r on r.id = e.recorded_revision left join weather.revision x on x.id = e.retracted_revision
          left join weather.point p on p.id = e.point_id) e
        """;

    /// <param name="which">A condition on the entries. Its values begin with $2.</param>
    internal static async Task<List<EntryInfo>> Read(WeatherSnapshot snapshot, string which, object?[] values, DateTimeOffset now, bool people)
    {
        var rows = await snapshot.Connection.Query($"""
            select id, place, st_y(position::geometry), st_x(position::geometry), elevation, source_key, external_id, name, radius_metres, month, day, quantity,
              value #>> '{"{}"}', reason, origin, recorded_at, recorded_by, retracted_at, retracted_by, note, valid_until,
              case when exists (select from weather.entry_review v where v.entry_id = e.id)
                then (select v.known from weather.entry_review v where v.entry_id = e.id order by v.id desc limit 1) else known end::text
            from {Table} where {which}
            """, Row, snapshot.CancellationToken, [now, .. values]);
        var held = rows.ConvertAll(row => Climate.Place.Of(row.Info.Lat, row.Info.Lon, row.Info.Elevation));
        var states = rows.Select((row, i) => row.Info.RetractedAt is not null ? EntryState.Retracted
            : row.Info.Date < PlaceTime.Today(held[i].TimeZone, now) ? EntryState.Expired : EntryState.Current).ToList();
        var counting = states.Index().Where(s => s.Item == EntryState.Current).Select(s => s.Index).ToList();
        var imported = await ImportedValues.Read(snapshot, counting.ConvertAll(i => (held[i], rows[i].Value, rows[i].Info.Month, rows[i].Info.Date)), now);
        var nows = counting.Zip(imported).ToDictionary(c => c.First, c => c.Second);
        return [.. rows.Select((row, i) => row.Info with
        {
            State = states[i] == EntryState.Current && row.Value.IsRemarkable(row.Info.Known, nows[i], new(row.Info.Value, row.Info.Condition)) ? EntryState.Review : states[i],
            Now = nows.GetValueOrDefault(i),
            RecordedBy = people ? row.Info.RecordedBy : null,
            RetractedBy = people ? row.Info.RetractedBy : null,
        })];
    }

    private static (EntryInfo Info, EditableValue Value) Row(NpgsqlDataReader row)
    {
        var value = EditableValue.Of(row.GetString(11), ofDay: !row.IsDBNull(10));
        var text = row.GetString(12);
        var station = row.IsDBNull(6) ? null : new StationReference(row.GetString(5), row.GetString(6));
        return (new(
            row.GetGuid(0), EntryState.Current, row.Optional<string>(1) ?? row.Optional<string>(7) ?? station?.Id, Math.Round(row.GetDouble(2), 5), Math.Round(row.GetDouble(3), 5),
            row.Optional<float?>(4) is { } height ? Math.Round(height, 1) : null, station, row.Optional<int?>(8) / 1000.0, row.Optional<int?>(9), row.Optional<DateOnly?>(10), value.Field,
            value.IsCondition ? null : double.Parse(text, System.Globalization.CultureInfo.InvariantCulture), value.IsCondition ? ForecastValue.ConditionOf(text) : null,
            row.GetString(13), row.GetString(14), KnownValue.Of(row.Optional<string>(21)), null, row.GetFieldValue<DateTimeOffset>(15), row.GetString(16),
            row.Optional<DateTimeOffset?>(17), row.Optional<string>(18), row.Optional<string>(19)), value);
    }
}
