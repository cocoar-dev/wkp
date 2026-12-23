using Npgsql;
using Wkp.Platform.Api;

namespace Wkp.Platform.Store;

/// <param name="Actor">Who is responsible for the change.</param>
/// <param name="Action">What was done, such as <c>import</c>.</param>
public sealed record ChangeReason(string Actor, string Action, string? Note = null);

/// <summary>A change that is being made. Everything runs on its connection and inside its transaction.</summary>
public sealed record WeatherChange(NpgsqlConnection Connection, long Revision);

/// <summary>
/// The only way to change the published weather. The changes of a queue run one after the other, so what each one checks stays true until it is
/// committed.
/// </summary>
public sealed class WeatherWriter(NpgsqlDataSource database, TimeProvider clock)
{
    /// <summary>What people change, one after the other.</summary>
    private const long Lock = 0x776B70_0001;

    /// <summary>Forecasts take long and touch nothing that people change, so nobody has to wait for them.</summary>
    public const long Forecasts = 0x776B70_0002;

    /// <summary>How long a change waits for the one before it.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    /// <param name="change">An exception undoes everything.</param>
    /// <param name="queue">Changes with the same one wait for each other.</param>
    public async Task<T> Write<T>(ChangeReason reason, Func<WeatherChange, Task<T>> change, CancellationToken cancellationToken, long queue = Lock)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        // Read committed: every statement after the lock sees what the previous change committed.
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        await connection.Execute("select set_config('lock_timeout', $1, true)", cancellationToken, $"{Patience.TotalMilliseconds:0}ms");
        try
        {
            await connection.ExecuteLong("select pg_advisory_xact_lock($1)", cancellationToken, queue);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw ProblemException.Unavailable("Another change is still running. Try again in a moment.");
        }

        var revision = (await connection.Query(
            "insert into weather.revision (created_at, actor, action, note) values ($1, $2, $3, nullif($4, '')) returning id", row => row.GetInt64(0),
            cancellationToken, clock.GetUtcNow(), reason.Actor, reason.Action, reason.Note ?? ""))[0];
        var result = await change(new(connection, revision));
        // Not cancelled half way: the caller could not tell whether the change happened.
        await transaction.CommitAsync(CancellationToken.None);
        return result;
    }
}
