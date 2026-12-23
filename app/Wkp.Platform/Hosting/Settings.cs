using System.Text.Json;
using Cocoar.Configuration.Core;
using Cocoar.Configuration.DI;
using Cocoar.Configuration.DI.Extensions;
using Cocoar.Configuration.Fluent;
using Cocoar.Configuration.Providers;
using Cocoar.Configuration.Rules;
using Wkp.Platform.Api;
using Wkp.Platform.Identity;
using Wkp.Platform.Places;
using Serilog.Events;

namespace Wkp.Platform.Hosting;

/// <summary>Where the settings of the service come from. What comes later wins.</summary>
internal static class Settings
{
    /// <returns>The settings as they are at the start, for what is built before the services exist.</returns>
    public static ConfigManager AddSettings(this IServiceCollection services)
    {
        var settings = Load(Path.Combine(AppContext.BaseDirectory, "data"));
        services.AddCocoarConfiguration(settings);
        return settings;
    }

    /// <summary>Reads the files of the folder, which may be missing, and then the environment.</summary>
    internal static ConfigManager Load(string folder)
    {
        string[] files = [Path.Combine(folder, "configuration.json"), Path.Combine(folder, "configuration.local.json")];
        foreach (var file in files.Where(File.Exists))
        {
            RequireJson(file);
        }

        return ConfigManager.Create(c => c.UseConfiguration(
            rule =>
            [
                .. Section<ConnectionStrings>(rule, files, "ConnectionStrings"),
                .. Section<LoggingSettings>(rule, files, "Logging"),
                .. Section<AuthSettings>(rule, files, "Auth"),
                .. Section<LoadSettings>(rule, files, "Load"),
                .. Section<MapSettings>(rule, files, "Map"),
                .. Section<PlaceCatalogSettings>(rule, files, "Places"),
            ],
            // The service is built with these once.
            setup =>
            [
                setup.ConcreteType<ConnectionStrings>().AsSingleton(),
                setup.ConcreteType<LoggingSettings>().AsSingleton(),
                setup.ConcreteType<AuthSettings>().AsSingleton(),
                setup.ConcreteType<LoadSettings>().AsSingleton(),
                setup.ConcreteType<MapSettings>().AsSingleton(),
                setup.ConcreteType<PlaceCatalogSettings>().AsSingleton(),
            ]));
    }

    private static ConfigRule[] Section<T>(RulesBuilder rule, string[] files, string name) where T : class =>
    [
        .. files.Select(file => (ConfigRule)rule.For<T>().FromFile(file).Select(name)),
        rule.For<T>().FromEnvironment($"{name}__"),
    ];

    /// <summary>A file that may be missing is also skipped when it cannot be read, and the service would run with other settings than meant.</summary>
    private static void RequireJson(string file)
    {
        try
        {
            using var _ = JsonDocument.Parse(File.ReadAllBytes(file));
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"{file} is no valid JSON: {exception.Message}");
        }
    }
}

/// <summary>The section <c>ConnectionStrings</c> of the configuration.</summary>
public sealed record ConnectionStrings
{
    /// <summary>PostgreSQL with PostGIS.</summary>
    public string? Weather { get; init; }
}

/// <summary>The section <c>Logging</c> of the configuration.</summary>
public sealed record LoggingSettings
{
    /// <summary>The least level to log, by the start of the name of its source. <c>Default</c> is for all others.</summary>
    public IReadOnlyDictionary<string, LogEventLevel> LogLevel { get; init; } = new Dictionary<string, LogEventLevel>();
}
