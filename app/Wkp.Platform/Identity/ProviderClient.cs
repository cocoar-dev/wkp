using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Wkp.Platform.Identity;

/// <summary>What the service asks the provider itself, as the client of the user interface. No answer of it goes to the log.</summary>
internal sealed class ProviderClient(
    IOptionsMonitor<OpenIdConnectOptions> provider, AuthSettings settings, Permissions permissions, ILogger<ProviderClient> log)
{
    public const string AccessToken = "access_token";
    public const string RefreshToken = "refresh_token";

    /// <summary>How long the provider may take to take back a token. Nobody has to wait for it.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private OpenIdConnectOptions Options => provider.Get(IdentitySetup.Provider);

    /// <summary>Asks for new tokens. A refresh token counts only once.</summary>
    public async Task<ProviderAnswer> Refresh(string token, CancellationToken cancellationToken) =>
        await Send(new(HttpMethod.Post, (await Addresses(cancellationToken)).TokenEndpoint)
        {
            Content = Form([new("grant_type", "refresh_token"), new("refresh_token", token), new("client_secret", settings.ClientSecret ?? "")]),
        }, cancellationToken);

    /// <summary>Makes a refresh token worthless, when the provider offers that. It never fails: no session has the token any more.</summary>
    public async Task Revoke(string? token)
    {
        using var end = new CancellationTokenSource(Limit);
        try
        {
            if (token is { Length: > 0 } && (await Addresses(end.Token)).RevocationEndpoint is { Length: > 0 } address)
            {
                (await Send(new(HttpMethod.Post, address)
                {
                    Content = Form([new("token", token), new("token_type_hint", "refresh_token"), new("client_secret", settings.ClientSecret ?? "")]),
                }, end.Token)).EnsureSuccess();
            }
        }
        catch (Exception exception) when (IsMissing(exception))
        {
            log.LogWarning("The provider did not take back a refresh token ({Kind}).", exception.GetType().Name);
        }
    }

    /// <summary>Whether a question failed because the provider does not answer it properly.</summary>
    public static bool IsMissing(Exception exception) =>
        exception is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException;

    /// <summary>Who a token was issued for, and what that person may do now.</summary>
    public async Task<ClaimsPrincipal> Person(string accessToken, CancellationToken cancellationToken)
    {
        var said = await Send(new(HttpMethod.Get, (await Addresses(cancellationToken)).UserInfoEndpoint)
        {
            Headers = { Authorization = new(IdentitySetup.Bearer, accessToken) },
        }, cancellationToken);
        said.EnsureSuccess();
        var identity = new ClaimsIdentity();
        foreach (var action in Options.ClaimActions)
        {
            action.Run(said.Body, identity, IdentitySetup.Provider);
        }

        return IdentitySetup.Used(new(identity), settings, permissions);
    }

    /// <summary>Redeems what somebody entered or signed on the sign-in page of this service. Only Modgud knows these grants.</summary>
    /// <param name="browser">Modgud limits attempts by it. Without it all people would share the limits of this service.</param>
    public async Task<ProviderAnswer> Redeem(string grant, IPAddress? browser, CancellationToken cancellationToken, params KeyValuePair<string, string>[] proof) =>
        await Send(ForBrowser(new(HttpMethod.Post, (await Addresses(cancellationToken)).TokenEndpoint)
        {
            Content = Form([new("grant_type", grant), new("scope", settings.Scope), .. proof]),
        }, browser), cancellationToken);

    /// <summary>Has Modgud mail a code. The answer never says whether the address has an account.</summary>
    public Task<ProviderAnswer> SendCode(string email, IPAddress? browser, CancellationToken cancellationToken) =>
        Send(ForBrowser(new(HttpMethod.Post, Address("/api/account/native/otp/request")) { Content = JsonContent.Create(new Dictionary<string, string> { ["Email"] = email }) }, browser), cancellationToken);

    /// <summary>What a passkey has to sign.</summary>
    public Task<ProviderAnswer> BeginPasskey(IPAddress? browser, CancellationToken cancellationToken) =>
        Send(ForBrowser(new(HttpMethod.Post, Address("/connect/passkey/begin")) { Content = Form([]) }, browser), cancellationToken);

    /// <summary>What a new passkey of the person has to look like.</summary>
    public Task<ProviderAnswer> BeginEnrolment(string accessToken, CancellationToken cancellationToken) =>
        Send(new(HttpMethod.Post, Address("/connect/passkey/enroll/begin")) { Headers = { Authorization = new(IdentitySetup.Bearer, accessToken) } }, cancellationToken);

    public Task<ProviderAnswer> Enrol(string accessToken, PasskeyProof proof, CancellationToken cancellationToken) =>
        Send(new(HttpMethod.Post, Address("/connect/passkey/enroll"))
        {
            Headers = { Authorization = new(IdentitySetup.Bearer, accessToken) },
            Content = JsonContent.Create(new { ceremonyId = proof.CeremonyId, attestation = proof.Credential }),
        }, cancellationToken);

    private string Address(string path) => settings.Authority!.TrimEnd('/') + path;

    private Task<OpenIdConnectConfiguration> Addresses(CancellationToken cancellationToken) => Options.ConfigurationManager!.GetConfigurationAsync(cancellationToken);

    private FormUrlEncodedContent Form(IEnumerable<KeyValuePair<string, string>> fields) => new([.. fields, new("client_id", settings.ClientId!)]);

    private HttpRequestMessage ForBrowser(HttpRequestMessage request, IPAddress? browser)
    {
        var client = $"{Uri.EscapeDataString(settings.ClientId!)}:{Uri.EscapeDataString(settings.ClientSecret!)}";
        request.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(client)));
        if (browser is not null)
        {
            request.Headers.Add("Modgud-Forwarded-For", (browser.IsIPv4MappedToIPv6 ? browser.MapToIPv4() : browser).ToString());
        }

        return request;
    }

    private async Task<ProviderAnswer> Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using (request)
        {
            using var response = await Options.Backchannel.SendAsync(request, cancellationToken);
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            using var body = JsonDocument.Parse(text.Length > 0 && (int)response.StatusCode < 500 ? text : "{}");
            return new(response.StatusCode, body.RootElement.Clone(), (int?)response.Headers.RetryAfter?.Delta?.TotalSeconds);
        }
    }
}

/// <param name="RetryAfter">In seconds, when there were too many attempts.</param>
internal sealed record ProviderAnswer(HttpStatusCode Status, JsonElement Body, int? RetryAfter)
{
    public bool IsSuccess => (int)Status is >= 200 and < 300;

    /// <summary>OAuth has its codes in <c>error</c>, the other endpoints of Modgud in <c>title</c>.</summary>
    public string? Error => IsSuccess ? null : Text("error") ?? Text("title");

    public string? Text(string name) =>
        Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public void EnsureSuccess()
    {
        if (!IsSuccess)
        {
            throw new HttpRequestException($"The provider answered {(int)Status}.", null, Status);
        }
    }
}
