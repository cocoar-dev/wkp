using Npgsql;
using Wkp.Platform.Api;
using Wkp.Platform.Hosting;

namespace Wkp.Platform.Importing;

/// <summary>Seals and publishes a delivery from the command line, with the code of the service but without its web server.</summary>
internal static class PublishCommand
{
    private const string Actor = "command line";

    private const string Usage = """
        Usage: dotnet Wkp.Platform.dll publish --source <key> [--force <reason>]

        Seals the latest complete delivery of the source and publishes it. Without a new delivery it takes the latest
        one that is neither published nor rejected.

          --force  Publish although the findings forbid it. The reason is kept with the delivery.

        ConnectionStrings__Weather holds the connection string of PostgreSQL.
        """;

    /// <returns>0 when the delivery is published, 1 when not, 2 when the arguments are wrong.</returns>
    public static async Task<int> Run(string[] args, TextWriter output)
    {
        if (args is not (["--source", _] or ["--source", _, "--force", _]))
        {
            await output.WriteLineAsync(Usage);
            return 2;
        }

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        try
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddSettings();
            builder.Services.AddLog().AddStore();
            using var host = builder.Build();
            await Migrator.Migrate(
                host.Services.GetRequiredService<NpgsqlDataSource>(), host.Services.GetRequiredService<IReadOnlyList<Migration>>(), stop.Token);
            await Publish(host.Services, args[1], args.ElementAtOrDefault(3), output, stop.Token);
            return 0;
        }
        catch (Exception exception) when (exception is ProblemException or MigrationException or InvalidOperationException)
        {
            await output.WriteLineAsync($"Not published. {exception.Message}");
        }
        catch (NpgsqlException exception) when (ApiErrors.IsUnavailable(exception))
        {
            // The message would name host and user.
            await output.WriteLineAsync($"Not published. The database is not available ({exception.SqlState ?? exception.InnerException?.GetType().Name}).");
        }
        catch (OperationCanceledException)
        {
            await output.WriteLineAsync("Cancelled. Nothing is published.");
        }

        return 1;
    }

    private static async Task Publish(IServiceProvider services, string source, string? reason, TextWriter output, CancellationToken cancellationToken)
    {
        var deliveries = services.GetRequiredService<Deliveries>();
        var delivered = (await deliveries.Intake(cancellationToken)).FirstOrDefault(i => i.Complete && i.Source == source);
        var id = delivered is not null
            ? await services.GetRequiredService<DeliverySealer>().Seal(delivered.Id, Actor, cancellationToken)
            : (await deliveries.All(cancellationToken)).FirstOrDefault(d => d.Source == source && d.Status is DeliveryStatus.Checked or DeliveryStatus.Blocked)?.Id
                ?? throw ProblemException.NotFound($"There is no complete delivery of '{source}'.");
        var delivery = await deliveries.One(id, cancellationToken);
        await output.WriteLineAsync($"Delivery {id}: {source} {delivery.Release}, {delivery.Points} points, {delivery.Values} values.");
        foreach (var finding in delivery.Findings)
        {
            await output.WriteLineAsync($"  {finding.Severity} {finding.Code} {finding.Count} {finding.Detail}");
        }

        await services.GetRequiredService<DeliveryPublisher>().Publish(id, Actor, force: reason is not null, reason, cancellationToken);
        await output.WriteLineAsync("Published.");
    }
}
