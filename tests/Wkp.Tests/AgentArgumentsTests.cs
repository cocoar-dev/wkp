using System.Text.Json;
using ModelContextProtocol.Protocol;
using Wkp.Platform.Agents;
using Wkp.Platform.Api;

namespace Wkp.Tests;

public sealed class AgentArgumentsTests
{
    private static readonly Tool Example = new()
    {
        Name = "example",
        InputSchema = JsonDocument.Parse("""
            { "type": "object", "properties": { "lat": { "type": "number" }, "limit": { "type": ["integer", "null"] } }, "required": ["lat"] }
            """).RootElement,
    };

    [Theory]
    [InlineData("""{ "lat": 1.5 }""", null)]
    [InlineData("""{ "lat": 1, "limit": null }""", null)]
    [InlineData("""{ "lat": 1, "limit": 2 }""", null)]
    [InlineData("""{ "lat": 1, "month": 2 }""", "'example' has no argument 'month'. There are: lat, limit.")]
    [InlineData("""{ "lat": "secret" }""", "'lat' must be of the type number.")]
    [InlineData("""{ "lat": 1, "limit": 1.5 }""", "'limit' must be of the type integer or null.")]
    [InlineData("""{ "limit": 1 }""", "'example' needs the argument 'lat'.")]
    public void Says_what_is_wrong_without_repeating_a_value(string arguments, string? problem)
    {
        var failure = Record.Exception(() => AgentArguments.Check(Example, JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)));
        Assert.Equal(problem, (failure as ProblemException)?.Message);
    }
}
