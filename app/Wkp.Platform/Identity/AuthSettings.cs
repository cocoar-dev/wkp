using Wkp.Platform.Agents;

namespace Wkp.Platform.Identity;

/// <summary>The section <c>Auth</c> of the configuration.</summary>
public sealed record AuthSettings
{
    /// <summary>The issuer of the OpenID Connect provider. Without it the service only runs in development.</summary>
    public string? Authority { get; init; }

    /// <summary>What access tokens for this API must be issued for.</summary>
    public string? Audience { get; init; }

    /// <summary>For the sign-in of the user interface. Without it the API takes bearer tokens only.</summary>
    public string? ClientId { get; init; }
    public string? ClientSecret { get; init; }

    /// <summary>Scopes to ask for at the sign-in, separated by spaces.</summary>
    public string Scope { get; init; } = "openid profile";

    /// <summary>
    /// Whether people sign in on a page of this service, with a code by e-mail or a passkey, instead of the page of the provider. Only
    /// Modgud offers what this needs.
    /// </summary>
    public bool OwnPage { get; init; }

    /// <summary>The claim with the permissions. Those in <c>resource_access</c> for the audience count as well.</summary>
    public string PermissionClaim { get; init; } = "permission";
    public PermissionValues Permissions { get; init; } = new();
    public AgentSettings Agents { get; init; } = new();

    public bool HasProvider => !string.IsNullOrWhiteSpace(Authority);

    /// <summary>Whether people can sign in with a browser.</summary>
    public bool HasSignIn => HasProvider && !string.IsNullOrWhiteSpace(ClientId);

    /// <summary>Refuses to start rather than to run without protection.</summary>
    public void Validate(IHostEnvironment environment)
    {
        if (!HasProvider)
        {
            if (!environment.IsDevelopment())
            {
                throw new InvalidOperationException("Auth:Authority is missing. Only the environment 'Development' runs without an identity provider.");
            }

            return;
        }

        if (!Uri.TryCreate(Authority, UriKind.Absolute, out var authority) || authority.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException("Auth:Authority must be an address that starts with https://.");
        }

        if (string.IsNullOrWhiteSpace(Audience))
        {
            throw new InvalidOperationException("Auth:Audience is missing. Without it a token for any other service would be accepted.");
        }

        if (OwnPage && (string.IsNullOrWhiteSpace(ClientId) || string.IsNullOrWhiteSpace(ClientSecret)))
        {
            throw new InvalidOperationException("Auth:OwnPage needs Auth:ClientId and Auth:ClientSecret.");
        }

        if (Agents.Address is not null && !Agents.HasValidAddress)
        {
            throw new InvalidOperationException(
                $"Auth:Agents:Address must be the address of {AgentEndpoint.Path}, such as https://weather.example{AgentEndpoint.Path}. Only this computer may do without https.");
        }
    }
}

/// <summary>How agents sign in, where that differs from the sign-in of people.</summary>
public sealed record AgentSettings
{
    /// <summary>
    /// The address under which agents reach their endpoint. Providers that follow RFC 8707 issue a token for exactly this address, and it
    /// opens nothing but that endpoint. Without it agents need a token for <see cref="AuthSettings.Audience"/>.
    /// </summary>
    public string? Address { get; init; }

    /// <summary>Scopes for agents to ask for, separated by spaces. Without it those of <see cref="AuthSettings.Scope"/>.</summary>
    public string? Scope { get; init; }

    internal bool HasValidAddress =>
        Uri.TryCreate(Address, UriKind.Absolute, out var address)
        && (address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && address.IsLoopback))
        && Address.EndsWith(AgentEndpoint.Path, StringComparison.Ordinal);
}

/// <summary>The values of the permission claim that stand for the permissions of this service.</summary>
public sealed record PermissionValues
{
    public string Read { get; init; } = "wkp:read";
    public string Edit { get; init; } = "wkp:edit";
    public string Publish { get; init; } = "wkp:publish";
}
