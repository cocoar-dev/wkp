using System.Net;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using Wkp.Platform.Agents;
using Wkp.Platform.Api;
using Wkp.Platform.Store;

namespace Wkp.Tests;

/// <summary>What the service says about its sources, through the API, to agents and for the operation.</summary>
public sealed class SourceTests(DatabaseServer server)
{
    [Fact]
    public async Task An_empty_store_says_that_it_knows_nothing()
    {
        await using var platform = new Platform(server);
        await platform.InitializeAsync();
        var health = await Health(platform);
        // The store knows its sources before they deliver.
        Assert.Equal(("empty", 4), (health.GetProperty("status").GetString(), health.GetProperty("sources").GetArrayLength()));
        Assert.Equal([AgentTools.NoData], Notes(await Coverage(platform)));
    }

    [Fact]
    public async Task Tells_the_sources_with_their_rights_and_the_age_of_their_data()
    {
        await using var platform = new Platform(server);
        await platform.InitializeAsync();
        await platform.Execute("delete from weather.source");
        await platform.Deliver("climate", "typical", ageHours: 2);
        await platform.Deliver("forecast", "forecast", ageHours: 30, issuedHours: 31, release: "old");
        await platform.Deliver("forecast", "forecast", ageHours: 1, issuedHours: 5, release: "new");
        // Delivered, but not published.
        await platform.Execute("insert into weather.delivery (source_key, release, retrieved_at) values ('forecast', 'unchecked', now())");

        var reference = JsonSerializer.Deserialize<ReferenceAnswer>(await platform.Reader.GetStringAsync("/api/v1/reference"), PlatformTests.Json)!;
        Assert.Equal(["climate", "forecast"], reference.Sources.Select(s => s.Key));
        Assert.Equal(
            new SourceInfo("forecast", "Source forecast", SourceKind.Forecast, "Example-1.0", "https://license.example", "Data: forecast", null), reference.Sources[1]);

        var health = await Health(platform);
        Assert.Equal("current", health.GetProperty("status").GetString());
        Assert.Equal("new", health.GetProperty("sources")[1].GetProperty("release").GetString());

        var coverage = await Coverage(platform);
        Assert.Equal([AgentTools.NotKnown], Notes(coverage));
        var forecast = coverage.GetProperty("sources")[1];
        Assert.Equal(("forecast", "Data: forecast", "new", false),
            (forecast.GetProperty("kind").GetString(), forecast.GetProperty("attribution").GetString(), forecast.GetProperty("release").GetString(),
             forecast.GetProperty("overdue").GetBoolean()));
        // What is not known is missing.
        Assert.False(coverage.GetProperty("sources")[0].TryGetProperty("issuedAt", out _));
    }

    [Fact]
    public async Task An_overdue_source_is_a_warning_and_no_failure()
    {
        await using var platform = new Platform(server);
        await platform.InitializeAsync();
        await platform.Execute("delete from weather.source");
        await platform.Deliver("climate", "typical", ageHours: 2);
        // Fetched a moment ago, but computed long before.
        await platform.Deliver("forecast", "forecast", ageHours: 0, issuedHours: 23);
        Assert.Equal("current", (await Health(platform)).GetProperty("status").GetString());

        platform.Host.Clock.Ahead = TimeSpan.FromHours(2);
        var health = await Health(platform);
        Assert.Equal("overdue", health.GetProperty("status").GetString());
        Assert.Equal([false, true], health.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("overdue").GetBoolean()));
        Assert.Equal(HttpStatusCode.OK, (await platform.Reader.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task A_source_that_never_delivered_is_overdue()
    {
        await using var platform = new Platform(server);
        await platform.InitializeAsync();
        await platform.Execute("delete from weather.source");
        await platform.Deliver("climate", "typical", ageHours: 0);
        await platform.Execute("update weather.delivery set status = 'checked', published_revision = null");
        var health = await Health(platform);
        Assert.Equal(("empty", true), (health.GetProperty("status").GetString(), health.GetProperty("sources")[0].GetProperty("overdue").GetBoolean()));
        var coverage = await Coverage(platform);
        Assert.Equal([AgentTools.NoData], Notes(coverage));
        Assert.False(coverage.GetProperty("sources")[0].TryGetProperty("release", out _));

        await platform.Deliver("forecast", "forecast", ageHours: 0);
        Assert.Equal("overdue", (await Health(platform)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task An_agent_that_asks_wrongly_learns_what_is_wrong()
    {
        await using var platform = new Platform(server);
        await platform.InitializeAsync();
        await using var agent = await platform.Host.Agent(platform.Reader);
        var answer = await agent.CallToolAsync("get_coverage", new Dictionary<string, object?> { ["region"] = "x" });
        Assert.True(answer.IsError);
        Assert.Equal("'get_coverage' has no argument 'region'. It takes none.", Assert.IsType<TextContentBlock>(Assert.Single(answer.Content)).Text);
    }

    private static async Task<JsonElement> Health(Platform platform) =>
        JsonDocument.Parse(await platform.Reader.GetStringAsync("/health/data")).RootElement;

    private static async Task<JsonElement> Coverage(Platform platform)
    {
        await using var agent = await platform.Host.Agent(platform.Reader);
        return JsonSerializer.SerializeToElement((await agent.CallToolAsync("get_coverage")).StructuredContent);
    }

    private static IEnumerable<string?> Notes(JsonElement coverage) => coverage.GetProperty("notes").EnumerateArray().Select(n => n.GetString());
}
