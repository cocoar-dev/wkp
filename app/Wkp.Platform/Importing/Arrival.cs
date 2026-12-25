using Npgsql;
using Wkp.Platform.Api;
using Wkp.Platform.Hosting;

namespace Wkp.Platform.Importing;

/// <summary>Looks for new deliveries as long as the service runs.</summary>
/// <param name="what">For the log.</param>
/// <param name="publish">Does what the service decides alone. What it leaves stays until the next look.</param>
internal abstract class Arrival(string what, Func<CancellationToken, Task> publish, DatabaseState state, ILogger log) : BackgroundService
{
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await state.Ready.WaitAsync(stoppingToken);
        while (true)
        {
            try
            {
                await publish(stoppingToken);
            }
            catch (NpgsqlException exception) when (ApiErrors.IsUnavailable(exception))
            {
                log.LogWarning("The {What} wait: the database is not available ({Kind}).", what, exception.SqlState ?? exception.InnerException?.GetType().Name);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // What is published stays, and the health says when it is overdue.
                log.LogError(exception, "A delivery of the {What} could not be published.", what);
            }

            await Task.Delay(Pause, stoppingToken);
        }
    }
}

internal sealed class ForecastArrival(ForecastPublisher publisher, DatabaseState state, ILogger<ForecastArrival> log)
    : Arrival("forecasts", publisher.PublishAll, state, log);

/// <summary>On its own, because its deliveries take minutes, and no forecast should wait for them.</summary>
internal sealed class HistoryArrival(HistoryPublisher publisher, DatabaseState state, ILogger<HistoryArrival> log)
    : Arrival("measured days", publisher.PublishAll, state, log);
