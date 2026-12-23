using Npgsql;
using Wkp.Platform.Store;

namespace Wkp.Platform.Hosting;

internal static class StoreServices
{
    public static IServiceCollection AddStore(this IServiceCollection services) => services
        .AddSingleton(TimeProvider.System)
        .AddSingleton(provider => Database(provider.GetRequiredService<ConnectionStrings>().Weather, provider.GetRequiredService<LoadSettings>()))
        .AddSingleton(Migration.All)
        .AddSingleton<WeatherReader>()
        .AddSingleton<Sources>();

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
