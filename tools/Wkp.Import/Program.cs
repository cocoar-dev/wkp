using System.Diagnostics;
using Wkp.Import;

const string Usage = """
    Usage: dotnet run --project tools/Wkp.Import -c Release -- <source>

    Computes what is typical for each month at the stations of a source and delivers it into the intake.

      dwd-climat  Monthly values of the Deutscher Wetterdienst
      ghcn-daily  Daily values of NOAA. Reads about 6 GB.

    WKP_IMPORT_CONNECTION holds the connection string of PostgreSQL.
    """;

if (args is not [DwdClimat.Key or GhcnDaily.Key])
{
    Console.Error.WriteLine(Usage);
    return 2;
}

if (Environment.GetEnvironmentVariable("WKP_IMPORT_CONNECTION") is not { Length: > 0 } connection)
{
    Console.Error.WriteLine($"WKP_IMPORT_CONNECTION is not set.\n\n{Usage}");
    return 2;
}

try
{
    var watch = Stopwatch.StartNew();
    await Intake.Check(connection);
    var retrievedAt = DateTimeOffset.UtcNow;
    var years = new Years(retrievedAt.Year - 1);
    using var web = new Web();
    Console.WriteLine($"Reading {args[0]} for {years.First} to {years.Last} ...");
    var stations = args[0] == DwdClimat.Key ? await new DwdClimat(web, years).Read() : await new GhcnDaily(web, years).Read();
    Console.WriteLine($"Read after {watch.Elapsed.TotalSeconds:F0} s. Delivering ...");
    var (id, points, values) = await Intake.Deliver(connection, new(args[0], $"{years.FirstRecent}-{years.Last}", retrievedAt), stations);
    Console.WriteLine($"Delivery {id} is complete: {points} stations, {values} series, {watch.Elapsed.TotalSeconds:F0} s.");
    foreach (var quantity in stations.SelectMany(s => s.Typical).GroupBy(t => t.Quantity).OrderBy(g => g.Key, StringComparer.Ordinal))
    {
        Console.WriteLine($"  {quantity.Key}: {quantity.Count()}, of them {quantity.Count(t => t.FromYear == years.FirstRecent && t.UntilYear == years.Last)} recent");
    }

    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Nothing was delivered. {exception.Message}");
    return 1;
}
