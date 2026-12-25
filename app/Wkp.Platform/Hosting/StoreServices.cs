using Npgsql;
using Wkp.Platform.Importing;
using Wkp.Platform.Store;

namespace Wkp.Platform.Hosting;

/// <summary>What the service and the command line share.</summary>
internal static class StoreServices
{
    public static IServiceCollection AddStore(this IServiceCollection services) => services
        .AddSingleton(TimeProvider.System)
        .AddSingleton(provider => Database(provider.GetRequiredService<ConnectionStrings>().Weather, provider.GetRequiredService<LoadSettings>()))
        .AddSingleton(Migration.All)
        .AddSingleton<WeatherReader>()
        .AddSingleton<WeatherWriter>()
        .AddSingleton<Sources>()
        .AddSingleton<SourceHistory>()
        .AddSingleton<Deliveries>()
        .AddSingleton<DeliveryComparison>()
        .AddSingleton<DeliverySealer>()
        .AddSingleton<DeliveryPublisher>()
        .AddSingleton<ForecastPublisher>()
        .AddSingleton<HistoryPublisher>();

    private static NpgsqlDataSource Database(string? connection, LoadSettings load)
    {
        if (string.IsNullOrWhiteSpace(connection))
        {
            throw new InvalidOperationException("ConnectionStrings:Weather is missing.");
        }

        try
        {
            // The default of the driver is all that the database accepts, and then neither an import nor a backup gets one.
            return NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connection) { MaxPoolSize = load.Connections });
        }
        catch (ArgumentException)
        {
            // The message would repeat a part of the value.
            throw new InvalidOperationException("ConnectionStrings:Weather is no valid connection string.");
        }
    }
}
