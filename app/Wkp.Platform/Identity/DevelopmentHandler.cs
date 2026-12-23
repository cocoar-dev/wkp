using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Wkp.Platform.Identity;

/// <summary>
/// Signs in everybody who sits at this computer, with all permissions. Only registered in development and without
/// an identity provider.
/// </summary>
internal sealed class DevelopmentHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, AuthSettings settings)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "development";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // The name of the host keeps out pages whose own name resolves to this computer, and a proxy that serves the network.
        var local = Context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address)
            && (Request.Host.Host == "localhost" || (IPAddress.TryParse(Request.Host.Host, out var host) && IPAddress.IsLoopback(host)));
        if (!local)
        {
            return Task.FromResult(AuthenticateResult.Fail("Development serves this computer only."));
        }

        var identity = new ClaimsIdentity(
        [
            new("sub", "developer"),
            new("name", "Developer"),
            new(settings.PermissionClaim, settings.Permissions.Edit),
            new(settings.PermissionClaim, settings.Permissions.Publish),
        ], SchemeName, "name", null);
        return Task.FromResult(AuthenticateResult.Success(new(new(identity), SchemeName)));
    }
}
