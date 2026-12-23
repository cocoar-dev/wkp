using System.Data;
using Npgsql;

namespace Wkp.Platform.Store;

/// <summary>One state of the store. Everything an answer says is read from the same one.</summary>
/// <param name="CancellationToken">Ends the reading. Whatever is read here has to use it instead of the token of the request.</param>
public sealed record WeatherSnapshot(NpgsqlConnection Connection, CancellationToken CancellationToken);

public sealed class WeatherReader(NpgsqlDataSource database)
{
    /// <summary>
    /// Returns as soon as the token is cancelled. The driver asks the database to stop and waits until it did, which is as long as
    /// the database hangs. So the reading ends on its own.
    /// </summary>
    public async Task<T> Read<T>(Func<WeatherSnapshot, Task<T>> read, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Not disposed, because the reading may outlast this call.
        var end = new CancellationTokenSource();
        try
        {
            return await ReadSnapshot(read, end.Token).WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // On a thread of its own: some of them that wait would keep the pool from answering anything.
            _ = Task.Factory.StartNew(end.Cancel, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            throw;
        }
    }

    private async Task<T> ReadSnapshot<T>(Func<WeatherSnapshot, Task<T>> read, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        // Compiling a statement takes longer than any of the short ones here.
        await connection.Execute("set transaction read only; set local jit = off", cancellationToken);
        var result = await read(new(connection, cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
