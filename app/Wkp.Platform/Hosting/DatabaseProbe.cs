using Npgsql;

namespace Wkp.Platform.Hosting;

/// <summary>Asks the database whether it answers.</summary>
internal sealed class DatabaseProbe(NpgsqlDataSource database)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    private readonly Lock _lock = new();
    private Task _question = Task.CompletedTask;

    /// <summary>
    /// Says so within some seconds in any case. Cancelling a question to a database that hangs can take much longer, so this one goes on
    /// alone. Until it ends, nobody asks another one: each would take a connection.
    /// </summary>
    public async Task<bool> Answers(CancellationToken cancellationToken)
    {
        Task question;
        lock (_lock)
        {
            question = _question = _question.IsCompleted ? Ask() : _question;
        }

        try
        {
            await question.WaitAsync(Patience, cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException)
        {
            return false;
        }
    }

    private async Task Ask()
    {
        await using var command = database.CreateCommand("select 1");
        await command.ExecuteScalarAsync();
    }
}
