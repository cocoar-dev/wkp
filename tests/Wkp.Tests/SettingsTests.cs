using Wkp.Platform.Hosting;
using Wkp.Platform.Identity;
using Serilog.Events;

namespace Wkp.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("wkp-settings").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Need_no_file()
    {
        using var settings = Settings.Load(Path.Combine(_folder, "missing"));
        Assert.Null(settings.GetConfig<ConnectionStrings>()!.Weather);
        Assert.False(settings.GetConfig<AuthSettings>()!.HasProvider);
    }

    [Fact]
    public void Of_the_local_file_replace_single_values()
    {
        Write("configuration.json", """
            {
              "Auth": { "Authority": "https://id.example", "Audience": "wkp", "Permissions": { "Edit": "editor" } },
              "Logging": { "LogLevel": { "Default": "Warning", "Microsoft.AspNetCore": "Error" } }
            }
            """);
        Write("configuration.local.json", """{ "Auth": { "Audience": "local", "ClientSecret": "12345" }, "Logging": { "LogLevel": { "Default": "Debug" } } }""");
        using var settings = Settings.Load(_folder);
        var auth = settings.GetConfig<AuthSettings>()!;
        Assert.Equal(("https://id.example", "local", "12345"), (auth.Authority, auth.Audience, auth.ClientSecret));
        Assert.Equal(("wkp:read", "editor"), (auth.Permissions.Read, auth.Permissions.Edit));
        var levels = settings.GetConfig<LoggingSettings>()!.LogLevel;
        Assert.Equal((LogEventLevel.Debug, LogEventLevel.Error), (levels["Default"], levels["Microsoft.AspNetCore"]));
    }

    [Fact]
    public void Of_a_broken_file_are_refused()
    {
        Write("configuration.json", """{ "Auth": { "Audience": "wkp" """);
        Assert.Contains("configuration.json is no valid JSON", Assert.Throws<InvalidOperationException>(() => Settings.Load(_folder)).Message);
    }

    private void Write(string file, string content) => File.WriteAllText(Path.Combine(_folder, file), content);
}
