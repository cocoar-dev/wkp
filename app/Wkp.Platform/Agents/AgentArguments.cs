using System.Text.Json;
using Wkp.Platform.Api;
using ModelContextProtocol.Protocol;

namespace Wkp.Platform.Agents;

/// <summary>
/// The arguments of a tool. The library ignores one that it does not know, so that a question would silently be another one, and does
/// not say which one has the wrong type.
/// </summary>
internal static class AgentArguments
{
    public static void Check(Tool tool, IDictionary<string, JsonElement>? arguments)
    {
        var known = tool.InputSchema.TryGetProperty("properties", out var properties) ? properties.EnumerateObject().ToDictionary(p => p.Name, p => p.Value) : [];
        foreach (var (name, value) in arguments ?? new Dictionary<string, JsonElement>())
        {
            if (!known.TryGetValue(name, out var schema))
            {
                throw ProblemException.Invalid($"'{tool.Name}' has no argument '{name}'. {(known.Count == 0 ? "It takes none." : $"There are: {string.Join(", ", known.Keys)}.")}");
            }

            var type = schema.GetProperty("type");
            string[] types = type.ValueKind == JsonValueKind.Array ? [.. type.EnumerateArray().Select(t => t.GetString()!)] : [type.GetString()!];
            if (!types.Any(t => Is(value, t)))
            {
                throw ProblemException.Invalid($"'{name}' must be of the type {string.Join(" or ", types)}.");
            }
        }

        if (tool.InputSchema.TryGetProperty("required", out var required)
            && required.EnumerateArray().Select(r => r.GetString()!).FirstOrDefault(r => arguments?.ContainsKey(r) != true) is { } missing)
        {
            throw ProblemException.Invalid($"'{tool.Name}' needs the argument '{missing}'.");
        }
    }

    private static bool Is(JsonElement value, string type) => type switch
    {
        "string" => value.ValueKind == JsonValueKind.String,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => true,
    };
}
