using System.Text.Json;
using Wkp.Platform.Importing;

namespace Wkp.Platform.Store;

/// <param name="Points">How many stations, places or cells of a grid have values.</param>
/// <param name="PublishedAt">Since when it counts.</param>
/// <param name="NextExpectedAt">When a newer one should be here. Only for forecasts.</param>
public sealed record PublishedDelivery(string Release, DateTimeOffset? IssuedAt, DateTimeOffset RetrievedAt, int Points, DateTimeOffset PublishedAt, DateTimeOffset? NextExpectedAt);

/// <param name="Published">What counts now. Missing when there is nothing yet.</param>
/// <param name="Overdue">Whether a newer delivery should have come.</param>
/// <param name="Refused">Whether one has come, but did not pass the checks.</param>
/// <param name="LicenseCheckedOn">When somebody last read that the license allows this use.</param>
public sealed record SourceStatus(SourceInfo Source, PublishedDelivery? Published, bool Overdue, bool Refused, DateOnly LicenseCheckedOn);

/// <summary>A decision about a delivery.</summary>
/// <param name="Published">Whether it counted from then on. Otherwise it was refused.</param>
/// <param name="ByService">Whether the checks of the service decided alone.</param>
/// <param name="By">Who decided. Only for those who may edit, as every name of a person.</param>
/// <param name="Note">What the person said about it.</param>
/// <param name="Findings">What the checks found.</param>
public sealed record DeliveryDecision(
    long Id, string Source, string Release, DateTimeOffset At, bool Published, bool ByService, string? By, string? Note, IReadOnlyList<Finding> Findings);

public sealed record SourcesAnswer(IReadOnlyList<SourceStatus> Sources, IReadOnlyList<DeliveryDecision> Decisions);

/// <summary>What the sources delivered and what became of it.</summary>
public sealed class SourceHistory(WeatherReader weather, Sources sources)
{
    private const int Listed = 30;

    /// <param name="people">Whether to name who decided.</param>
    public Task<SourcesAnswer> Read(bool people, CancellationToken cancellationToken) => weather.Read(async snapshot =>
    {
        var states = await sources.Read(snapshot);
        var published = (await snapshot.Connection.Query("""
            select s.key, s.license_checked_on, d.release, d.issued_at, d.retrieved_at, d.point_count, r.created_at, d.retrieved_at + s.issued_every_hours * interval '1 hour'
            from weather.source s left join lateral (
              select * from weather.delivery where source_key = s.key and published_revision is not null order by published_revision desc limit 1) d on true
            left join weather.revision r on r.id = d.published_revision
            """,
            row => (Key: row.GetString(0), Checked: row.GetFieldValue<DateOnly>(1), Delivery: row.IsDBNull(2) ? null : new PublishedDelivery(
                row.GetString(2), row.Optional<DateTimeOffset?>(3), row.GetFieldValue<DateTimeOffset>(4), row.GetInt32(5), row.GetFieldValue<DateTimeOffset>(6),
                row.Optional<DateTimeOffset?>(7))), snapshot.CancellationToken)).ToDictionary(p => p.Key);
        var decisions = await snapshot.Connection.Query($"""
            select d.id, d.source_key, d.release, d.decided_at, d.published_revision is not null, s.kind = 'forecast', d.decided_by, d.decision_note, d.findings
            from weather.delivery d join weather.source s on s.key = d.source_key where d.decided_at is not null order by d.decided_at desc, d.id desc limit {Listed}
            """,
            row => new DeliveryDecision(
                row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetFieldValue<DateTimeOffset>(3), row.GetBoolean(4), row.GetBoolean(5),
                people && !row.GetBoolean(5) ? row.GetString(6) : null, people ? row.Optional<string>(7) : null,
                JsonSerializer.Deserialize<Finding[]>(row.GetString(8), Deliveries.Json)!), snapshot.CancellationToken);
        return new SourcesAnswer(
            [.. states.Select(s => new SourceStatus(s.Source, published[s.Source.Key].Delivery, s.Overdue, s.Refused, published[s.Source.Key].Checked))], decisions);
    }, cancellationToken);
}
