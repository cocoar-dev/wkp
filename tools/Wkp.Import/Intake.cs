using Npgsql;
using NpgsqlTypes;

namespace Wkp.Import;

/// <param name="Release">The name of this state of the data, such as the years it describes or the run of a model.</param>
/// <param name="IssuedAt">When the source computed its forecast. Null for typical weather.</param>
internal sealed record Delivery(string Source, string Release, DateTimeOffset RetrievedAt, DateTimeOffset? IssuedAt = null);

/// <summary>
/// Delivers everything in one transaction, or nothing: an import tool may not delete, so whatever an aborted run left behind would stay.
/// </summary>
internal static class Intake
{
    public static Task<(long Id, int Points, int Values)> Deliver(string connectionString, Delivery delivery, IReadOnlyList<Station> stations) => Deliver(
        connectionString, delivery, stations.Count, [.. stations.Select(s => new Point(s.Id, "station", s.Name, s.Lat, s.Lon, s.Elevation))],
        async (connection, id) =>
        {
            var values = 0;
            await using var copy = await connection.BeginBinaryImportAsync(
                "copy intake.typical (delivery_id, external_id, quantity, months, from_year, until_year, years) from stdin (format binary)");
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
            return values;
        });

    public static Task<(long Id, int Points, int Values)> Deliver(string connectionString, Delivery delivery, IReadOnlyList<ForecastPoint> forecasts) => Deliver(
        connectionString, delivery, forecasts.Count, forecasts.Select(f => new Point(f.Id, f.Kind, f.Name, f.Lat, f.Lon, f.Elevation)),
        async (connection, id) =>
        {
            await using var copy = await connection.BeginBinaryImportAsync("""
                copy intake.forecast (delivery_id, external_id, first_day, condition, temperature_max, temperature_min, rain_probability, rain_amount, gust_max)
                from stdin (format binary)
                """);
            foreach (var forecast in forecasts)
            {
                await copy.StartRowAsync();
                await copy.WriteAsync(id, NpgsqlDbType.Bigint);
                await copy.WriteAsync(forecast.Id, NpgsqlDbType.Text);
                await copy.WriteAsync(forecast.FirstDay, NpgsqlDbType.Date);
                await copy.WriteAsync(forecast.Condition, NpgsqlDbType.Array | NpgsqlDbType.Text);
                foreach (var values in new[] { forecast.TemperatureMax, forecast.TemperatureMin, forecast.RainProbability, forecast.RainAmount, forecast.GustMax })
                {
                    await copy.WriteAsync(values, NpgsqlDbType.Array | NpgsqlDbType.Real);
                }
            }

            await copy.CompleteAsync();
            return forecasts.Count;
        });

    /// <param name="days">What each station measured, one row for each year.</param>
    public static Task<(long Id, int Points, int Values)> Deliver(
        string connectionString, Delivery delivery, IReadOnlyList<Station> stations, IEnumerable<DaysOfYear> days) => Deliver(
        connectionString, delivery, stations.Count, stations.Select(s => new Point(s.Id, "station", s.Name, s.Lat, s.Lon, s.Elevation)),
        async (connection, id) =>
        {
            var rows = 0;
            await using var copy = await connection.BeginBinaryImportAsync(
                "copy intake.daily (delivery_id, external_id, year, temperature_max, temperature_min, rain_amount, snow_depth) from stdin (format binary)");
            foreach (var year in days)
            {
                await copy.StartRowAsync();
                await copy.WriteAsync(id, NpgsqlDbType.Bigint);
                await copy.WriteAsync(year.Station, NpgsqlDbType.Text);
                await copy.WriteAsync(year.Year, NpgsqlDbType.Integer);
                foreach (var values in year.Values)
                {
                    await copy.WriteAsync(Array.ConvertAll(values, v => v == DaysOfYear.Unknown ? (short?)null : v), NpgsqlDbType.Array | NpgsqlDbType.Smallint);
                }

                rows++;
            }

            await copy.CompleteAsync();
            return rows;
        });

    /// <summary>The years of a source with published days.</summary>
    public static async Task<IReadOnlySet<int>> KnownYears(string connectionString, string source)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select year from intake.known_year where source_key = $1", connection) { Parameters = { new() { Value = source } } };
        await using var reader = await command.ExecuteReaderAsync();
        var years = new HashSet<int>();
        while (await reader.ReadAsync())
        {
            years.Add(reader.GetInt32(0));
        }

        return years;
    }

    /// <summary>When the newest forecast of a source was computed that the store has seen, whatever became of it. Fails when nobody could deliver anyway.</summary>
    public static async Task<DateTimeOffset?> Newest(string connectionString, string source)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select max(issued_at) from intake.seen where source_key = $1", connection) { Parameters = { new() { Value = source } } };
        return await command.ExecuteScalarAsync() is DateTime issued ? new(issued) : null;
    }

    private sealed record Point(string Id, string Kind, string? Name, double Lat, double Lon, float? Elevation);

    /// <param name="fill">Writes the values and says how many rows they have.</param>
    private static async Task<(long Id, int Points, int Values)> Deliver(
        string connectionString, Delivery delivery, int count, IEnumerable<Point> points, Func<NpgsqlConnection, long, Task<int>> fill)
    {
        if (count == 0)
        {
            throw new InvalidDataException("The source has no usable values.");
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var open = new NpgsqlCommand(
            "insert into intake.delivery (source_key, release, tool, retrieved_at, issued_at) values ($1, $2, $3, $4, $5) returning id", connection)
        {
            Parameters =
            {
                new() { Value = delivery.Source },
                new() { Value = delivery.Release },
                new() { Value = $"Wkp.Import {typeof(Intake).Assembly.GetName().Version!.ToString(3)}" },
                new() { Value = delivery.RetrievedAt },
                new() { Value = delivery.IssuedAt ?? (object)DBNull.Value, NpgsqlDbType = NpgsqlDbType.TimestampTz },
            },
        };
        var id = (long)(await open.ExecuteScalarAsync())!;

        await using (var copy = await connection.BeginBinaryImportAsync(
            "copy intake.point (delivery_id, external_id, kind, name, lat, lon, elevation) from stdin (format binary)"))
        {
            foreach (var point in points)
            {
                await copy.StartRowAsync();
                await copy.WriteAsync(id, NpgsqlDbType.Bigint);
                await copy.WriteAsync(point.Id, NpgsqlDbType.Text);
                await copy.WriteAsync(point.Kind, NpgsqlDbType.Text);
                await WriteOptional(copy, point.Name, NpgsqlDbType.Text);
                await copy.WriteAsync(point.Lat, NpgsqlDbType.Double);
                await copy.WriteAsync(point.Lon, NpgsqlDbType.Double);
                await WriteOptional(copy, point.Elevation, NpgsqlDbType.Real);
            }

            await copy.CompleteAsync();
        }

        var values = await fill(connection, id);
        await using var complete = new NpgsqlCommand(
            "update intake.delivery set completed_at = now(), point_count = $2, value_count = $3 where id = $1", connection)
        {
            Parameters = { new() { Value = id }, new() { Value = count }, new() { Value = values } },
        };
        await complete.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
        return (id, count, values);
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
