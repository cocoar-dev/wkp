using System.Security.Cryptography;
using System.Text;
using Wkp.Platform.Store;
using Npgsql;

namespace Wkp.Platform.Hosting;

/// <summary>The database does not fit this version, and waiting will not change that.</summary>
public sealed class MigrationException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record Migration(string Name, string Script)
{
    // Line endings depend on how the repository was checked out.
    public string Checksum { get; } = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Script.ReplaceLineEndings("\n"))));

    /// <summary>The files of <c>database/migrations</c> in their order.</summary>
    public static IReadOnlyList<Migration> All { get; } =
        [.. typeof(Migration).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("migrations/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(name =>
            {
                using var reader = new StreamReader(typeof(Migration).Assembly.GetManifestResourceStream(name)!);
                return new Migration(Path.GetFileNameWithoutExtension(name), reader.ReadToEnd());
            })];
}

public static class Migrator
{
    private const long Lock = 0x776B70_0002;

    /// <summary>Applies what is missing, all of it or nothing. Several processes that start together take turns.</summary>
    public static async Task Migrate(NpgsqlDataSource database, IReadOnlyList<Migration> migrations, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var command = connection.Command("select pg_advisory_xact_lock($1)", Lock))
        {
            command.CommandTimeout = 0;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await connection.Execute("""
            create table if not exists public.wkp_migration (
              name text primary key, checksum text not null, applied_at timestamptz not null default now())
            """, cancellationToken);
        var applied = (await connection.Query(
            "select name, checksum from public.wkp_migration order by name", row => (Name: row.GetString(0), Checksum: row.GetString(1)), cancellationToken))
            .ToDictionary(m => m.Name, m => m.Checksum);
        if (applied.Keys.Except(migrations.Select(m => m.Name)).FirstOrDefault() is { } unknown)
        {
            throw new MigrationException($"The database has the migration '{unknown}' of a newer version. Start that version instead.");
        }

        foreach (var migration in migrations)
        {
            if (applied.TryGetValue(migration.Name, out var checksum))
            {
                if (checksum != migration.Checksum)
                {
                    throw new MigrationException(
                        $"The migration '{migration.Name}' was changed after it was applied. Restore it and add another one instead.");
                }

                continue;
            }

            try
            {
                await using var command = connection.Command(migration.Script);
                command.CommandTimeout = 0;
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (PostgresException exception) when (!Api.ApiErrors.IsUnavailable(exception))
            {
                throw new MigrationException($"The migration '{migration.Name}' failed: {exception.MessageText} ({exception.SqlState})");
            }

            await connection.Execute(
                "insert into public.wkp_migration (name, checksum) values ($1, $2)", cancellationToken, migration.Name, migration.Checksum);
        }

        await transaction.CommitAsync(cancellationToken);
    }
}
