using System.Text.Json;
using Npgsql;
using Wkp.Platform.Api;
using Wkp.Platform.Store;

namespace Wkp.Platform.Importing;

public enum DeliveryStatus
{
    /// <summary>Nothing speaks against publishing it.</summary>
    Checked,

    /// <summary>The findings speak against it. A person can publish it nevertheless.</summary>
    Blocked,
    Published,
    Rejected,
}

public enum Severity
{
    Info,
    Warning,
    Blocking,
}

/// <summary>Something the checks of a delivery noticed.</summary>
public sealed record Finding(string Code, Severity Severity, int Count, string? Detail);

/// <summary>What an import tool delivered and nobody has sealed yet.</summary>
public sealed record IntakeInfo(long Id, string Source, string Release, string Tool, DateTimeOffset RetrievedAt, bool Complete, int? Points, int? Values);

/// <param name="PublishedRevision">Set once it was published, also when a newer delivery has replaced it.</param>
public sealed record SealedDelivery(
    long Id, string Source, string Release, DateTimeOffset RetrievedAt, DateTimeOffset SealedAt, string? SealedBy, int Points, int Values, DeliveryStatus Status,
    IReadOnlyList<Finding> Findings, string? DecidedBy, string? DecisionNote, long? PublishedRevision);

/// <summary>Reads deliveries, for those who decide about them.</summary>
public sealed class Deliveries(WeatherReader weather)
{
    private const int Listed = 100;

    internal static readonly JsonSerializerOptions Json = Options();

    public Task<List<IntakeInfo>> Intake(CancellationToken cancellationToken) => weather.Read(snapshot => snapshot.Connection.Query("""
        select id, source_key, release, tool, retrieved_at, completed_at is not null, point_count, value_count from intake.delivery order by id desc
        """,
        row => new IntakeInfo(
            row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetString(3), row.GetFieldValue<DateTimeOffset>(4), row.GetBoolean(5),
            row.Optional<int?>(6), row.Optional<int?>(7)), snapshot.CancellationToken), cancellationToken);

    public Task<List<SealedDelivery>> All(CancellationToken cancellationToken) => Read("order by id desc limit $1", Listed, cancellationToken);

    public async Task<SealedDelivery> One(long id, CancellationToken cancellationToken) =>
        (await Read("where id = $1", id, cancellationToken)).SingleOrDefault() ?? throw Unknown(id);

    internal static ProblemException Unknown(long id) => ProblemException.NotFound($"There is no delivery {id}.");

    private Task<List<SealedDelivery>> Read(string which, object value, CancellationToken cancellationToken) => weather.Read(snapshot => snapshot.Connection.Query($"""
        select id, source_key, release, retrieved_at, sealed_at, sealed_by, point_count, value_count, status, findings, decided_by, decision_note, published_revision
        from weather.delivery {which}
        """, Delivery, snapshot.CancellationToken, value), cancellationToken);

    private static SealedDelivery Delivery(NpgsqlDataReader row) => new(
        row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetFieldValue<DateTimeOffset>(3), row.GetFieldValue<DateTimeOffset>(4), row.Optional<string>(5),
        row.GetInt32(6), row.GetInt32(7), Enum.Parse<DeliveryStatus>(row.GetString(8), ignoreCase: true),
        JsonSerializer.Deserialize<Finding[]>(row.GetString(9), Json)!, row.Optional<string>(10), row.Optional<string>(11), row.Optional<long?>(12));

    private static JsonSerializerOptions Options()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        ApiJson.Configure(options);
        return options;
    }
}
