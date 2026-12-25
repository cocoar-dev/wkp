using Npgsql;
using Wkp.Platform.Api;
using Wkp.Platform.Store;

namespace Wkp.Platform.Importing;

/// <summary>Decides about sealed deliveries. Until one is published completely, the one before stays visible.</summary>
public sealed class DeliveryPublisher(NpgsqlDataSource database, WeatherWriter writer, TimeProvider clock, ILogger<DeliveryPublisher> log)
{
    /// <summary>So many published deliveries of a source keep their rows, to see what changed.</summary>
    private const int Kept = 2;
    private const int MaxNote = 1_000;

    /// <param name="force">Publishes although the findings forbid it, or another delivery was published since the check.</param>
    /// <param name="note">Why. Who publishes against the findings has to say it.</param>
    public Task Publish(long id, string actor, bool force, string? note, CancellationToken cancellationToken) => writer.Write(new(actor, "import", $"Delivery {id}"), async change =>
    {
        CheckNote(note);
        var connection = change.Connection;
        var delivery = await Open(connection, id, cancellationToken);
        if (force && delivery.Status == "blocked" && string.IsNullOrWhiteSpace(note))
        {
            throw ProblemException.Invalid("The findings forbid to publish the delivery. Say in 'note' why it is right nevertheless.");
        }

        if (!force)
        {
            if (delivery.Status == "blocked")
            {
                throw ProblemException.Conflict("The findings forbid to publish the delivery. It takes 'force' to do it anyway.");
            }

            if (delivery.ComparedWith != delivery.Published)
            {
                throw ProblemException.Conflict("Another delivery was published since this one was checked. Deliver again, or take 'force'.");
            }
        }

        await connection.ExecuteLong("""
            insert into weather.point as p (source_key, external_id, kind, name, position, elevation)
            select $2, external_id, kind, name, position, elevation from weather.delivered_point where delivery_id = $1
            on conflict (source_key, external_id) do update
              set kind = excluded.kind, name = excluded.name, position = excluded.position, elevation = excluded.elevation
              where (p.kind, p.name, p.position::geometry, p.elevation) is distinct from (excluded.kind, excluded.name, excluded.position::geometry, excluded.elevation)
            """, cancellationToken, id, delivery.Source);
        await connection.Execute(
            "update weather.delivery set status = 'published', published_revision = $2, decided_by = $3, decision_note = nullif($4, ''), decided_at = $5 where id = $1", cancellationToken,
            id, change.Revision, actor, note?.Trim() ?? "", clock.GetUtcNow());
        var values = delivery.IsHistory
            ? await DayDeliveries.Publish(connection, id, delivery.Source, clock.GetUtcNow(), cancellationToken)
            : await PublishTypical(connection, id, delivery.Source, cancellationToken);
        await connection.ExecuteLong("""
            delete from weather.delivered_point where delivery_id in (
              select id from weather.delivery where source_key = $1 and published_revision is not null order by published_revision desc offset $2)
            """, cancellationToken, delivery.Source, Kept);
        log.LogInformation("Delivery {Delivery} of {Source} is published with {Values} values.", id, delivery.Source, values);
        return true;
    }, cancellationToken);

    private static async Task<int> PublishTypical(NpgsqlConnection connection, long id, string source, CancellationToken cancellationToken)
    {
        await connection.ExecuteLong("delete from weather.typical t using weather.point p where p.id = t.point_id and p.source_key = $1", cancellationToken, source);
        return await connection.ExecuteLong("""
            insert into weather.typical (point_id, quantity, delivery_id, months, from_year, until_year, years)
            select p.id, d.quantity, $1, d.months, d.from_year, d.until_year, d.years
            from weather.delivered_typical d join weather.point p on p.source_key = $2 and p.external_id = d.external_id
            where d.delivery_id = $1
            """, cancellationToken, id, source);
    }

    public async Task Reject(long id, string actor, string? note, CancellationToken cancellationToken)
    {
        CheckNote(note);
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await Open(connection, id, cancellationToken);
        await connection.Execute(
            "update weather.delivery set status = 'rejected', decided_by = $2, decision_note = nullif($3, ''), decided_at = $4 where id = $1", cancellationToken,
            id, actor, note?.Trim() ?? "", clock.GetUtcNow());
        await connection.ExecuteLong("delete from weather.delivered_point where delivery_id = $1", cancellationToken, id);
        await connection.ExecuteLong("delete from weather.daily where delivery_id = $1", cancellationToken, id);
        await transaction.CommitAsync(CancellationToken.None);
    }

    private static void CheckNote(string? note)
    {
        if (note?.Length > MaxNote)
        {
            throw ProblemException.Invalid($"'note' must have at most {MaxNote} characters.");
        }
    }

    /// <summary>The delivery, kept from other decisions until the end of the transaction.</summary>
    private static async Task<(string Source, string Status, long? ComparedWith, long? Published, bool IsHistory)> Open(NpgsqlConnection connection, long id, CancellationToken cancellationToken)
    {
        var delivery = (await connection.Query("""
            select d.source_key, d.status, d.compared_with,
              (select p.id from weather.delivery p where p.source_key = d.source_key and p.published_revision is not null order by p.published_revision desc limit 1),
              (select s.kind = 'history' from weather.source s where s.key = d.source_key)
            from weather.delivery d where d.id = $1 for update of d
            """, row => (Source: row.GetString(0), Status: row.GetString(1), ComparedWith: row.Optional<long?>(2), Published: row.Optional<long?>(3), IsHistory: row.GetBoolean(4)),
            cancellationToken, id)).SingleOrDefault();
        return delivery switch
        {
            { Source: null } => throw Deliveries.Unknown(id),
            { Status: "checked" or "blocked" } => delivery,
            _ => throw ProblemException.Conflict($"The delivery is {delivery.Status} already."),
        };
    }
}
