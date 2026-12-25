using System.Collections.Concurrent;
using Npgsql;
using Wkp.Platform.Api;
using Wkp.Platform.Store;

namespace Wkp.Platform.Importing;

/// <summary>
/// Checks deliveries of measured days as soon as they have arrived. A person publishes the first one of a source. Each further one only
/// adds some weeks, so the service publishes it itself, unless the checks forbid it: then a person has to look.
/// </summary>
public sealed class HistoryPublisher(NpgsqlDataSource database, DeliverySealer sealer, DeliveryPublisher publisher, ILogger<HistoryPublisher> log)
{
    /// <summary>Deliveries that cannot be sealed. They stay in the intake, where a person sees them.</summary>
    private readonly ConcurrentDictionary<long, bool> _unusable = [];

    public async Task PublishAll(CancellationToken cancellationToken)
    {
        // One that the service could not publish the last time.
        await PublishChecked(cancellationToken);
        foreach (var intake in await Ids("""
            select i.id from intake.delivery i join weather.source s on s.key = i.source_key where s.kind = 'history' and i.completed_at is not null order by i.id
            """, cancellationToken))
        {
            if (_unusable.ContainsKey(intake))
            {
                continue;
            }

            try
            {
                await sealer.Seal(intake, ForecastPublisher.Actor, cancellationToken);
                await PublishChecked(cancellationToken);
            }
            catch (ProblemException problem) when (problem.Status == StatusCodes.Status409Conflict)
            {
                _unusable[intake] = true;
                log.LogWarning("The delivery {Intake} in the intake cannot be used: {Reason}", intake, problem.Message);
            }
            catch (ProblemException problem) when (problem.Status == StatusCodes.Status404NotFound)
            {
                // Somebody was faster.
            }
        }
    }

    private async Task PublishChecked(CancellationToken cancellationToken)
    {
        foreach (var delivery in await Ids("""
            select d.id from weather.delivery d join weather.source s on s.key = d.source_key
            where s.kind = 'history' and d.status = 'checked' and d.compared_with = (
              select p.id from weather.delivery p where p.source_key = d.source_key and p.published_revision is not null order by p.published_revision desc limit 1)
            order by d.id desc limit 1
            """, cancellationToken))
        {
            await publisher.Publish(delivery, ForecastPublisher.Actor, force: false, null, cancellationToken);
        }
    }

    private async Task<List<long>> Ids(string sql, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        return await connection.Query(sql, row => row.GetInt64(0), cancellationToken);
    }
}
