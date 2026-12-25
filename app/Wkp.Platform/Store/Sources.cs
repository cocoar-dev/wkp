namespace Wkp.Platform.Store;

public enum SourceKind
{
    /// <summary>Values of single days ahead.</summary>
    Forecast,

    /// <summary>What is typical for a month.</summary>
    Typical,

    /// <summary>What was measured on single days.</summary>
    History,
}

/// <summary>Where values are from, and what its license asks for.</summary>
/// <param name="Modification">How the values differ from what the source publishes.</param>
public sealed record SourceInfo(string Key, string Name, SourceKind Kind, string License, string LicenseUrl, string? Attribution, string? Modification);

/// <param name="Release">The name the source gives this state of its data.</param>
/// <param name="IssuedAt">When the source computed its forecast.</param>
public sealed record DeliveryInfo(string Release, DateTimeOffset? IssuedAt, DateTimeOffset RetrievedAt);

/// <param name="Delivery">The one that is published. Null when there is none yet.</param>
/// <param name="Overdue">Whether a newer delivery should have come.</param>
/// <param name="Refused">Whether one has come, but did not pass the checks.</param>
public sealed record SourceState(SourceInfo Source, DeliveryInfo? Delivery, bool Overdue, bool Refused);

/// <summary>The sources of the store and how old their data are.</summary>
public sealed class Sources(WeatherReader weather, TimeProvider clock)
{
    public Task<List<SourceState>> Read(CancellationToken cancellationToken) => weather.Read(Read, cancellationToken);

    /// <summary>For an answer that says more than the sources.</summary>
    public Task<List<SourceState>> Read(WeatherSnapshot snapshot) => snapshot.Connection.Query("""
        select s.key, s.name, s.kind, s.license, s.license_url, s.attribution, s.overdue_after_hours, d.release, d.issued_at, d.retrieved_at, s.modification,
          exists (select from weather.delivery r where r.source_key = s.key and r.id > coalesce(d.id, 0) and r.refused)
        from weather.source s
        left join lateral (
          select id, release, issued_at, retrieved_at from weather.delivery
          where source_key = s.key and published_revision is not null
          order by published_revision desc limit 1) d on true
        order by s.key
        """,
        row =>
        {
            var source = new SourceInfo(
                row.GetString(0), row.GetString(1), Enum.Parse<SourceKind>(row.GetString(2), ignoreCase: true), row.GetString(3), row.GetString(4),
                row.Optional<string>(5), row.Optional<string>(10));
            if (row.IsDBNull(7))
            {
                return new SourceState(source, null, Overdue: true, row.GetBoolean(11));
            }

            var delivery = new DeliveryInfo(row.GetString(7), row.Optional<DateTimeOffset?>(8), row.GetFieldValue<DateTimeOffset>(9));
            // A forecast is as old as its computation, however late it was fetched.
            var age = clock.GetUtcNow() - (delivery.IssuedAt ?? delivery.RetrievedAt);
            return new SourceState(source, delivery, age > TimeSpan.FromHours(row.GetInt32(6)), row.GetBoolean(11));
        }, snapshot.CancellationToken);

    /// <summary>What the licenses ask to say about the sources of an answer.</summary>
    public async Task<IReadOnlyList<SourceInfo>> Named(WeatherSnapshot snapshot, IEnumerable<string> keys)
    {
        var used = keys.ToHashSet();
        return [.. (await Read(snapshot)).Select(s => s.Source).Where(s => used.Contains(s.Key))];
    }
}
