using Wkp.Platform.Identity;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using ModelContextProtocol.Authentication;

namespace Wkp.Platform.Agents;

/// <summary>
/// Tells an agent where it can sign in, as the Model Context Protocol asks: a refusal names a document (RFC 9728), and that names
/// the identity provider.
/// </summary>
internal static class AgentSignIn
{
    /// <summary>The permission to read, with a bearer token only.</summary>
    public const string Policy = "agent";

    private const string Metadata = "/.well-known/oauth-protected-resource" + AgentEndpoint.Path;

    public static void MapAgentSignIn(this WebApplication app)
    {
        var settings = app.Services.GetRequiredService<AuthSettings>();
        if (!settings.HasProvider)
        {
            return;
        }

        app.MapGet(Metadata, (HttpContext http) => new ProtectedResourceMetadata
        {
            Resource = settings.Agents.Address ?? Address(http, AgentEndpoint.Path),
            ResourceName = AgentEndpoint.Title,
            AuthorizationServers = [settings.Authority!],
            ScopesSupported = Scopes(settings),
        }).AllowAnonymous().ExcludeFromDescription();
    }

    /// <summary>What an agent hears without a valid token, and with one that does not hold the permission to read.</summary>
    public static JwtBearerEvents Answers(AuthSettings settings) => new()
    {
        OnChallenge = context =>
        {
            Answer(context.HttpContext, settings, StatusCodes.Status401Unauthorized, null);
            context.HandleResponse();
            return Task.CompletedTask;
        },
        OnForbidden = context =>
        {
            Answer(context.HttpContext, settings, StatusCodes.Status403Forbidden, "error=\"insufficient_scope\", error_description=\"The account may not read the weather data.\", ");
            return Task.CompletedTask;
        },
    };

    private static void Answer(HttpContext http, AuthSettings settings, int status, string? error)
    {
        http.Response.StatusCode = status;
        http.Response.Headers.WWWAuthenticate = $"Bearer {error}scope=\"{string.Join(' ', Scopes(settings))}\", resource_metadata=\"{Address(http, Metadata)}\"";
    }

    /// <summary>They decide which permissions the provider puts into a token.</summary>
    private static string[] Scopes(AuthSettings settings) => (settings.Agents.Scope ?? settings.Scope).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>As the client sees it. Behind a proxy the forwarded headers have already changed the request.</summary>
    private static string Address(HttpContext http, string path) => $"{http.Request.Scheme}://{http.Request.Host.ToUriComponent()}{http.Request.PathBase}{path}";
}
