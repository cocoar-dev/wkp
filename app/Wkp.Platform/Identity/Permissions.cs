using System.Security.Claims;
using System.Text.Json;

namespace Wkp.Platform.Identity;

/// <summary>What a user may do. The names are those of the policies and of <c>/me</c>.</summary>
public sealed class Permissions(AuthSettings settings)
{
    public const string Read = "read";
    public const string Edit = "edit";
    public const string Publish = "publish";

    /// <summary>What a user may do in each service, by its audience: <c>{"wkp": {"permissions": ["wkp:read"]}}</c>.</summary>
    public const string AccessClaim = "resource_access";

    public static IReadOnlyList<string> All { get; } = [Read, Edit, Publish];

    /// <summary>The values the provider granted for this service, in a claim of their own or in <see cref="AccessClaim"/>.</summary>
    public IReadOnlySet<string> Granted(ClaimsPrincipal user) =>
        // A list of claims or, as in a scope, one text with spaces.
        user.FindAll(settings.PermissionClaim).SelectMany(c => c.Value.Split(' '))
            .Concat(user.FindAll(AccessClaim).SelectMany(c => ForThisService(c.Value)))
            .ToHashSet(StringComparer.Ordinal);

    public IReadOnlyList<string> Of(ClaimsPrincipal user)
    {
        var values = Granted(user);
        var edit = values.Contains(settings.Permissions.Edit);
        var publish = values.Contains(settings.Permissions.Publish);
        var read = edit || publish || values.Contains(settings.Permissions.Read);
        return [.. All.Where(p => p switch { Read => read, Edit => edit, _ => publish })];
    }

    public bool Has(ClaimsPrincipal user, string permission) => Of(user).Contains(permission);

    private string[] ForThisService(string access)
    {
        try
        {
            using var services = JsonDocument.Parse(access);
            return [.. new[] { settings.Audience, settings.Agents.Address }.OfType<string>()
                .Select(audience => Member(Member(services.RootElement, audience), "permissions"))
                .Where(granted => granted is { ValueKind: JsonValueKind.Array })
                .SelectMany(granted => granted!.Value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!))];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static JsonElement? Member(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } parent && parent.TryGetProperty(name, out var member) ? member : null;
}

internal static class UserExtensions
{
    /// <summary>The name that goes into the history of the data.</summary>
    public static string Actor(this ClaimsPrincipal user) => First(user, "name", "preferred_username", "sub", "client_id");

    /// <summary>What stays the same when the name changes.</summary>
    public static string Identifier(this ClaimsPrincipal user) => First(user, "sub", "client_id");

    private static string First(ClaimsPrincipal user, params string[] claims) =>
        claims.Select(user.FindFirstValue).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? throw new InvalidOperationException("The token names no user.");
}
