using System.Security.Claims;
using System.Threading.RateLimiting;
using Wkp.Platform.Api;
using Npgsql;

namespace Wkp.Platform.Hosting;

/// <summary>The section <c>Load</c> of the configuration.</summary>
public sealed record LoadSettings
{
    /// <summary>How many requests to the store run at the same time. More of them only make each other slower.</summary>
    public int Parallel { get; init; } = 16;

    /// <summary>How many more requests wait for their turn. All others are refused at once.</summary>
    public int Waiting { get; init; } = 100;

    /// <summary>How long a question may take, together with the time it waits for its turn.</summary>
    public int TimeoutSeconds { get; init; } = 10;

    /// <summary>One caller never gets everything, so that a consumer that asks too much does not keep the others out.</summary>
    internal int ParallelOfCaller => Math.Max(1, Parallel * 3 / 4);

    internal int WaitingOfCaller => Waiting / 2;

    /// <summary>Connections to the database. Some are left for what is not limited, such as the health.</summary>
    internal int Connections => Parallel + 14;

    internal LoadSettings Validate() => Parallel > 0 && Waiting >= 0 && TimeoutSeconds > 0
        ? this
        : throw new InvalidOperationException("Load:Parallel and Load:TimeoutSeconds must be at least 1, and Load:Waiting at least 0.");
}

/// <summary>Limits how much the service does at the same time. It refuses what it cannot do soon instead of doing everything too late.</summary>
internal static class Load
{
    /// <summary>For endpoints that only read. They end after the time of the settings.</summary>
    public static RouteGroupBuilder LimitQuestions(this RouteGroupBuilder group) => group.WithMetadata(new Limit());

    /// <summary>
    /// For endpoints that only read, but begin their answer before the work: it is too late for another status then. They get the
    /// <see cref="Deadline"/> and have to say themselves that their time is over.
    /// </summary>
    public static RouteGroupBuilder LimitCalls(this RouteGroupBuilder group) => group.WithMetadata(new Limit(EndsItself: true));

    /// <summary>For endpoints that answer several questions at once. Each question takes one of the <see cref="Turns"/>, so the request takes none.</summary>
    public static RouteHandlerBuilder LimitEachQuestion(this RouteHandlerBuilder endpoint) => endpoint.WithMetadata(new Limit(TakesTurnsItself: true));

    /// <summary>Comes after the authorization: only who may ask gets a turn.</summary>
    public static void UseLoadLimit(this WebApplication app)
    {
        var settings = app.Services.GetRequiredService<LoadSettings>().Validate();
        var turns = app.Services.GetRequiredService<Turns>();
        app.Use(async (http, next) =>
        {
            if (http.GetEndpoint()?.Metadata.GetMetadata<Limit>() is not { } limit)
            {
                await next(http);
                return;
            }

            var gone = http.RequestAborted;
            using var end = CancellationTokenSource.CreateLinkedTokenSource(gone);
            var deadline = new Deadline(end.Token, gone);
            end.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
            try
            {
                using var turn = limit.TakesTurnsItself ? null : await turns.Take(http.User, end.Token);
                if (limit.EndsItself)
                {
                    http.Features.Set(deadline);
                }
                else
                {
                    http.RequestAborted = end.Token;
                }

                await next(http);
            }
            catch (Exception exception) when (deadline.Ended(exception))
            {
                throw Deadline.Problem();
            }
            finally
            {
                http.RequestAborted = gone;
            }
        });
    }

    private sealed record Limit(bool EndsItself = false, bool TakesTurnsItself = false);
}

/// <summary>The right to ask the store something. There are only so many at the same time.</summary>
public sealed class Turns(LoadSettings settings) : IDisposable
{
    /// <summary>First the caller and then all: who waits for its own requests does not hold a turn of the others.</summary>
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.CreateChained(
        Limiter(caller => caller, settings.ParallelOfCaller, settings.WaitingOfCaller), Limiter(_ => "", settings.Parallel, settings.Waiting));

    /// <returns>The turn, which ends when it is disposed.</returns>
    public async Task<IDisposable> Take(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var turn = await _limiter.AcquireAsync(user.FindFirstValue("sub") ?? "", cancellationToken: cancellationToken);
        if (turn.IsAcquired)
        {
            return turn;
        }

        turn.Dispose();
        throw ProblemException.Unavailable("Too many requests at the same time. Try again in a moment.");
    }

    public void Dispose() => _limiter.Dispose();

    private static PartitionedRateLimiter<string> Limiter(Func<string, string> share, int parallel, int waiting) =>
        PartitionedRateLimiter.Create<string, string>(caller => RateLimitPartition.GetConcurrencyLimiter(
            share(caller), _ => new() { PermitLimit = parallel, QueueLimit = waiting, QueueProcessingOrder = QueueProcessingOrder.OldestFirst }));
}

/// <param name="Token">Ends the work, because its time is over or because nobody waits for it any more.</param>
/// <param name="Gone">Only the latter.</param>
internal sealed record Deadline(CancellationToken Token, CancellationToken Gone)
{
    /// <summary>Whether the work failed because its time is over.</summary>
    public bool Ended(Exception failure) =>
        failure is OperationCanceledException or NpgsqlException && Token.IsCancellationRequested && !Gone.IsCancellationRequested;

    public static ProblemException Problem() => ProblemException.Unavailable("The answer takes too long. Try again in a moment.");
}
