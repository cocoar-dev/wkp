using System.Diagnostics;
using Wkp.Import;

const string Usage = """
    Usage: dotnet run --project tools/Wkp.Import -c Release -- <source>

    Reads a source and delivers it into the intake.

    What is typical for each month, once a year:
      dwd-climat       Monthly values of the Deutscher Wetterdienst
      ghcn-daily       Daily values of NOAA. Reads about 6 GB.

    What was measured on each day of the last ten years and the running one, once a month:
      ghcn-days        Daily values of NOAA. Reads about 2 GB the first time, and then the last two years with about 300 MB.

    Forecasts, every hour. Nothing happens until the source has a newer one:
      dwd-mosmix       Places of the Deutscher Wetterdienst. Reads about 85 MB.
      ecmwf-open-data  The grid of ECMWF for the whole world. Reads about 200 MB.

    WKP_IMPORT_CONNECTION holds the connection string of PostgreSQL.
    """;

if (args is not [DwdClimat.Key or GhcnDaily.Key or GhcnDays.Key or DwdMosmix.Key or EcmwfOpenData.Key])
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
    // Fails before a long download when nothing could be delivered.
    var seen = await Intake.Newest(connection, args[0]);
    var retrievedAt = DateTimeOffset.UtcNow;
    using var web = new Web();
    if (args[0] is DwdMosmix.Key or EcmwfOpenData.Key)
    {
        IForecastSource source = args[0] == DwdMosmix.Key ? new DwdMosmix(web) : new EcmwfOpenData(web, TimeProvider.System);
        var issued = await source.Newest();
        if (issued <= seen)
        {
            Console.WriteLine($"{args[0]} has nothing newer than {seen:yyyy-MM-dd HH:mm} UTC.");
            return 0;
        }

        Console.WriteLine($"Reading {args[0]} of {issued:yyyy-MM-dd HH:mm} UTC ...");
        var forecasts = await source.Read(issued);
        Console.WriteLine($"Read after {watch.Elapsed.TotalSeconds:F0} s. Delivering ...");
        var delivered = await Intake.Deliver(connection, new(args[0], $"{issued:yyyy-MM-ddTHH}Z", retrievedAt, issued), forecasts);
        Console.WriteLine($"Delivery {delivered.Id} is complete: {delivered.Points} points, {watch.Elapsed.TotalSeconds:F0} s.");
        return 0;
    }

    if (args[0] == GhcnDays.Key)
    {
        var wanted = GhcnDays.Wanted(retrievedAt.Year, await Intake.KnownYears(connection, GhcnDays.Key));
        Console.WriteLine($"Reading {args[0]} for {string.Join(", ", wanted)} ...");
        var (measuring, days) = await new GhcnDays(web, DateOnly.FromDateTime(retrievedAt.UtcDateTime)).Read(wanted);
        Console.WriteLine($"Read after {watch.Elapsed.TotalSeconds:F0} s. Delivering ...");
        var measured = await Intake.Deliver(connection, new(args[0], $"{retrievedAt:yyyy-MM-dd}", retrievedAt), measuring, days);
        Console.WriteLine($"Delivery {measured.Id} is complete: {measured.Points} stations, {measured.Values} years of a station, {watch.Elapsed.TotalSeconds:F0} s.");
        return 0;
    }

    var years = new Years(retrievedAt.Year - 1);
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
