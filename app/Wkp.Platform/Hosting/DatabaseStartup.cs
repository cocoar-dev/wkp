using Npgsql;

namespace Wkp.Platform.Hosting;

/// <summary>
/// Brings the database to the schema of this version. It may be missing for a while: the process lives, is not ready
/// and tries again. A database that does not fit ends the process.
/// </summary>
internal sealed class DatabaseStartup(
    NpgsqlDataSource database, IReadOnlyList<Migration> migrations, DatabaseState state, IHostApplicationLifetime lifetime, ILogger<DatabaseStartup> log)
    : BackgroundService
{
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        for (var delay = TimeSpan.FromSeconds(1); ; delay = delay * 2 < MaxDelay ? delay * 2 : MaxDelay)
        {
            try
            {
                await Migrator.Migrate(database, migrations, stoppingToken);
                state.SetReady();
                log.LogInformation("The database is ready.");
                return;
            }
            catch (NpgsqlException exception) when (Api.ApiErrors.IsUnavailable(exception))
            {
                // The message would name host and user.
                log.LogWarning(
                    "The database is not available ({Kind}). Next try in {Seconds} s.",
                    exception.SqlState ?? exception.InnerException?.GetType().Name, delay.TotalSeconds);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                log.LogCritical("The service cannot start: {Reason}", exception is MigrationException ? exception.Message : exception.ToString());
                Environment.ExitCode = 1;
                lifetime.StopApplication();
                return;
            }

            await Task.Delay(delay, stoppingToken);
        }
    }
}
