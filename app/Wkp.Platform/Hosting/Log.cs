using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Sinks.SystemConsole.Themes;

namespace Wkp.Platform.Hosting;

/// <summary>What the service writes to its log, which goes to the console.</summary>
internal static class Log
{
    private const string Default = "Default";

    /// <summary>The settings can change each of them.</summary>
    private static readonly Dictionary<string, LogEventLevel> Levels = new()
    {
        [Default] = LogEventLevel.Information,
        ["Microsoft"] = LogEventLevel.Warning,
        ["Microsoft.Hosting.Lifetime"] = LogEventLevel.Information,
        // Its failures name the identity provider and quote from tokens.
        ["Microsoft.AspNetCore.Authentication"] = LevelAlias.Off,
        // It would name what an agent sends, which says what somebody looked for.
        ["ModelContextProtocol"] = LevelAlias.Off,
        ["System"] = LogEventLevel.Warning,
    };

    public static IServiceCollection AddLog(this IServiceCollection services) => services
        // A service of its own, so that the tests can read the log instead of printing it.
        .AddSingleton<ILogEventSink>(_ => new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Console(theme: AnsiConsoleTheme.Code).CreateLogger())
        .AddSerilog(
            (provider, log) =>
            {
                foreach (var (source, level) in Levels.Concat(provider.GetRequiredService<LoggingSettings>().LogLevel))
                {
                    _ = source == Default ? log.MinimumLevel.Is(level) : log.MinimumLevel.Override(source, level);
                }

                log.ReadFrom.Services(provider);
            },
            // Several services may run in one process, as in the tests. Each keeps its own log.
            preserveStaticLogger: true);

    /// <summary>One line for each request. It has no query, because that says what somebody looked for or holds a code of the sign-in.</summary>
    public static void UseRequestLog(this WebApplication app) => app.UseSerilogRequestLogging(options =>
    {
        options.Logger = app.Services.GetRequiredService<Serilog.ILogger>();
        options.GetLevel = (http, _, exception) => http.Request.Path.StartsWithSegments("/health") ? LogEventLevel.Debug
            // Nothing is broken here: the database is away, or there are too many requests.
            : http.Response.StatusCode == StatusCodes.Status503ServiceUnavailable ? LogEventLevel.Warning
            : exception is not null || http.Response.StatusCode >= StatusCodes.Status500InternalServerError ? LogEventLevel.Error
            : LogEventLevel.Information;
    });
}
