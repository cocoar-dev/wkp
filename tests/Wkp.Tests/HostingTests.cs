using System.Net;
using System.Text.Json;
using Wkp.Platform.Hosting;
using Wkp.Platform.Identity;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Wkp.Tests;

public sealed class HostingTests(DatabaseServer server)
{
    [Fact]
    public async Task Lives_without_a_database_and_continues_once_it_is_there()
    {
        var name = DatabaseServer.NewName();
        await using var host = new PlatformHost(server.Name(name));
        using var client = host.User("read");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        var waiting = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, waiting.StatusCode);
        var checks = JsonDocument.Parse(await waiting.Content.ReadAsStringAsync()).RootElement.GetProperty("checks");
        Assert.Equal((false, false), (checks.GetProperty("database").GetBoolean(), checks.GetProperty("migrations").GetBoolean()));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/v1/reference")).StatusCode);

        await server.Create(name);
        Assert.Equal(HttpStatusCode.OK, (await host.WaitUntilReady()).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/reference")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/data")).StatusCode);
        Assert.Contains("not available", host.Log.All);
        Assert.DoesNotContain(name, host.Log.All);
    }

    [Fact]
    public async Task Keeps_the_connection_and_what_somebody_looks_for_out_of_the_log()
    {
        await using var host = new PlatformHost("Host=127.0.0.1;Port=9;Username=somebody;Password=not-a-secret;Database=somewhere");
        using var client = host.User("read");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/v1/reference?query=searched")).StatusCode);
        Assert.Contains("not available", host.Log.All);
        Assert.Contains("HTTP GET /api/v1/reference responded 503", host.Log.All);
        Assert.DoesNotContain("/health/ready", host.Log.All);
        foreach (var value in new[] { "127.0.0.1", "somebody", "not-a-secret", "somewhere", "searched" })
        {
            Assert.DoesNotContain(value, host.Log.All);
        }
    }

    [Fact]
    public async Task Lets_nobody_in_while_the_provider_is_not_reachable()
    {
        const string Missing = "https://127.0.0.1:9";
        await using var host = new PlatformHost("Host=127.0.0.1;Port=9")
        {
            Auth = new() { Authority = Missing, Audience = PlatformHost.Audience, ClientId = "wkp-ui" },
            Configure = services => services.ConfigureAll<JwtBearerOptions>(o => o.Configuration = null),
        };
        // Nobody knows whether this token is good. With 401 its owner would take it for refused.
        using var client = host.User("read");
        foreach (var answer in new[] { await client.GetAsync("/api/v1/me"), await client.PostAsync("/mcp", null) })
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
            Assert.Contains("The identity provider is not available.", await answer.Content.ReadAsStringAsync());
        }

        using var nobody = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/auth/sign-in")).StatusCode);
        Assert.DoesNotContain(Missing, host.Log.All);
    }

    [Fact]
    public async Task Several_processes_can_start_together()
    {
        await using var source = await NewDatabase();
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Migrator.Migrate(source, Migration.All, default)));
        await using var command = source.CreateCommand("select count(*) from public.wkp_migration");
        Assert.Equal((long)Migration.All.Count, await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task Refuses_a_migration_that_was_changed_later()
    {
        await using var source = await NewDatabase();
        await Migrator.Migrate(source, [new("0001_a", "create table a ();\r\n")], default);
        await Migrator.Migrate(source, [new("0001_a", "create table a ();\n")], default);
        var changed = await Assert.ThrowsAsync<MigrationException>(() => Migrator.Migrate(source, [new("0001_a", "create table b ();\n")], default));
        Assert.Contains("0001_a", changed.Message);
        await Assert.ThrowsAsync<MigrationException>(() => Migrator.Migrate(source, [], default));
    }

    [Fact]
    public async Task A_failed_migration_leaves_nothing_behind()
    {
        await using var source = await NewDatabase();
        await Assert.ThrowsAsync<MigrationException>(() =>
            Migrator.Migrate(source, [new("0001_a", "create table a ()"), new("0002_b", "create table a ()")], default));
        await using var command = source.CreateCommand("select to_regclass('a') is null and to_regclass('wkp_migration') is null");
        Assert.True((bool)(await command.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task Ends_when_the_database_does_not_fit()
    {
        var name = DatabaseServer.NewName();
        await server.Create(name);
        await using (var source = NpgsqlDataSource.Create(server.Name(name)))
        {
            await Migrator.Migrate(source, [new("0001_weather", "select 1")], default);
        }

        await using var host = new PlatformHost(server.Name(name));
        CancellationToken stopping;
        try
        {
            stopping = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        }
        catch (Exception exception) when (exception is ObjectDisposedException or OperationCanceledException)
        {
            stopping = new(canceled: true); // it ended before anybody could ask
        }

        await Task.Delay(TimeSpan.FromSeconds(20), stopping).ContinueWith(_ => { }, TaskScheduler.Default);
        Assert.True(stopping.IsCancellationRequested);
        Assert.Contains("Fatal The service cannot start: The migration '0001_weather' was changed", host.Log.All);
        Assert.Equal(1, Environment.ExitCode);
        Environment.ExitCode = 0;
    }

    [Theory]
    [InlineData(null, "wkp", "Auth:Authority is missing")]
    [InlineData("http://id.example", "wkp", "https://")]
    [InlineData("https://id.example", null, "Auth:Audience is missing")]
    public async Task Does_not_start_without_protection(string? authority, string? audience, string reason)
    {
        await using var host = new PlatformHost("Host=localhost") { Auth = new() { Authority = authority, Audience = audience } };
        Assert.Contains(reason, Assert.Throws<InvalidOperationException>(() => host.Server).Message);
    }

    [Theory]
    [InlineData("https://weather.example/mcp", true)]
    [InlineData("https://example.org/weather/mcp", true)]
    [InlineData("http://localhost:5190/mcp", true)]
    [InlineData("http://weather.example/mcp", false)]
    [InlineData("https://weather.example/", false)]
    [InlineData("https://weather.example/mcp?a=b", false)]
    [InlineData("/mcp", false)]
    [InlineData("", false)]
    public void The_address_for_agents_is_the_one_they_use(string address, bool valid) => Assert.Equal(valid, new AgentSettings { Address = address }.HasValidAddress);

    [Theory]
    [InlineData("127.0.0.1", "localhost:5190", 503)]
    [InlineData("::1", "[::1]:5190", 503)]
    [InlineData("192.0.2.1", "localhost:5190", 401)]
    [InlineData("127.0.0.1", "rebound.example", 401)]
    public async Task Development_serves_this_computer_only(string address, string name, int status)
    {
        await using var host = new PlatformHost("Host=127.0.0.1;Port=9", "Development") { Auth = new() };
        var answer = await host.Server.SendAsync(http =>
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse(address);
            http.Request.Host = new(name);
            http.Request.Path = "/api/v1/reference";
        });
        // Whoever gets past the sign-in meets the missing database.
        Assert.Equal(status, answer.Response.StatusCode);
    }

    private async Task<NpgsqlDataSource> NewDatabase()
    {
        var name = DatabaseServer.NewName();
        await server.Create(name);
        return NpgsqlDataSource.Create(server.Name(name));
    }
}
