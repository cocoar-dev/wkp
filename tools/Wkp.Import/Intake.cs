using Npgsql;
using NpgsqlTypes;

namespace Wkp.Import;

/// <param name="Release">The name of this state of the data, such as the years it describes.</param>
internal sealed record Delivery(string Source, string Release, DateTimeOffset RetrievedAt);

internal static class Intake
{
    /// <summary>
    /// Delivers everything in one transaction, or nothing: an import tool may not delete, so whatever an aborted run left behind would stay.
    /// </summary>
    public static async Task<(long Id, int Points, int Values)> Deliver(string connectionString, Delivery delivery, IReadOnlyList<Station> stations)
    {
        if (stations.Count == 0)
        {
            throw new InvalidDataException("The source has no station with enough years.");
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var open = new NpgsqlCommand(
            "insert into intake.delivery (source_key, release, tool, retrieved_at) values ($1, $2, $3, $4) returning id", connection)
        {
            Parameters =
            {
                new() { Value = delivery.Source },
                new() { Value = delivery.Release },
                new() { Value = $"Wkp.Import {typeof(Intake).Assembly.GetName().Version!.ToString(3)}" },
                new() { Value = delivery.RetrievedAt },
            },
        };
        var id = (long)(await open.ExecuteScalarAsync())!;

        await using (var copy = await connection.BeginBinaryImportAsync(
            "copy intake.point (delivery_id, external_id, kind, name, lat, lon, elevation) from stdin (format binary)"))
        {
            foreach (var station in stations)
            {
                await copy.StartRowAsync();
                await copy.WriteAsync(id, NpgsqlDbType.Bigint);
                await copy.WriteAsync(station.Id, NpgsqlDbType.Text);
                await copy.WriteAsync("station", NpgsqlDbType.Text);
                await WriteOptional(copy, station.Name, NpgsqlDbType.Text);
                await copy.WriteAsync(station.Lat, NpgsqlDbType.Double);
                await copy.WriteAsync(station.Lon, NpgsqlDbType.Double);
                await WriteOptional(copy, station.Elevation, NpgsqlDbType.Real);
            }

            await copy.CompleteAsync();
        }

        var values = 0;
        await using (var copy = await connection.BeginBinaryImportAsync(
            "copy intake.typical (delivery_id, external_id, quantity, months, from_year, until_year, years) from stdin (format binary)"))
        {
            foreach (var (station, typical) in stations.SelectMany(s => s.Typical.Select(t => (s.Id, t))))
            {
                await copy.StartRowAsync();
                await copy.WriteAsync(id, NpgsqlDbType.Bigint);
                await copy.WriteAsync(station, NpgsqlDbType.Text);
                await copy.WriteAsync(typical.Quantity, NpgsqlDbType.Text);
                await copy.WriteAsync(typical.Months, NpgsqlDbType.Array | NpgsqlDbType.Real);
                await copy.WriteAsync(typical.FromYear, NpgsqlDbType.Integer);
                await copy.WriteAsync(typical.UntilYear, NpgsqlDbType.Integer);
                await copy.WriteAsync(typical.Count, NpgsqlDbType.Integer);
                values++;
            }

            await copy.CompleteAsync();
        }

        await using var complete = new NpgsqlCommand(
            "update intake.delivery set completed_at = now(), point_count = $2, value_count = $3 where id = $1", connection)
        {
            Parameters = { new() { Value = id }, new() { Value = stations.Count }, new() { Value = values } },
        };
        await complete.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
        return (id, stations.Count, values);
    }

    /// <summary>Fails before a long download when the delivery could not be made anyway.</summary>
    public static async Task Check(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select from intake.delivery limit 0", connection);
        await command.ExecuteNonQueryAsync();
    }

    private static Task WriteOptional<T>(NpgsqlBinaryImporter copy, T? value, NpgsqlDbType type) =>
        value is null ? copy.WriteNullAsync() : copy.WriteAsync(value, type);
}
