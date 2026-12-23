using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Wkp.Tests;

/// <summary>An identity provider that exists only in this process, with the additions of Modgud for a sign-in page of the service.</summary>
internal sealed class IdentityProvider : HttpMessageHandler
{
    private readonly ECDsaSecurityKey _key = new(ECDsa.Create(ECCurve.NamedCurves.nistP256)) { KeyId = "ec" };

    public OpenIdConnectConfiguration Configuration => new()
    {
        Issuer = PlatformHost.Issuer,
        AuthorizationEndpoint = $"{PlatformHost.Issuer}/authorize",
        TokenEndpoint = $"{PlatformHost.Issuer}/token",
        UserInfoEndpoint = $"{PlatformHost.Issuer}/me",
        RevocationEndpoint = $"{PlatformHost.Issuer}/revoke",
        SigningKeys = { _key },
    };

    public string Nonce { get; set; } = "";

    public string Challenge { get; set; } = "";

    public object User { get; set; } = new { sub = "u2", name = "Browser User", permission = new[] { "wkp:edit", "other:all" } };

    /// <summary>The refresh token that counts now. Each one counts once.</summary>
    public string? Refresh { get; set; }

    public int Refreshed { get; private set; }

    public List<string?> Revoked { get; } = [];

    /// <summary>New tokens come only after this.</summary>
    public Task Turn { get; set; } = Task.CompletedTask;

    /// <summary>What it answers instead, except to the question who somebody is.</summary>
    public (HttpStatusCode Status, string Error)? Failure { get; set; }

    /// <summary>What the service asked it for a browser: the path or the grant, and the address of the browser.</summary>
    public ConcurrentQueue<(string What, string? Browser)> ForBrowsers { get; } = [];

    public void Serve(IServiceCollection services) => services.Configure<OpenIdConnectOptions>("oidc", o =>
    {
        o.Configuration = Configuration;
        o.BackchannelHttpHandler = this;
    });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/me")
        {
            Assert.Equal("Bearer opaque", request.Headers.Authorization!.ToString());
            return Answer(User);
        }

        if (Failure is { } failure)
        {
            var refused = new HttpResponseMessage(failure.Status) { Content = JsonContent.Create(new { error = failure.Error }) };
            refused.Headers.RetryAfter = failure.Status == HttpStatusCode.TooManyRequests ? new(TimeSpan.FromSeconds(90)) : null;
            return refused;
        }

        await Turn;
        var text = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        return path switch
        {
            "/token" => Tokens(request, HttpUtility.ParseQueryString(text)),
            "/revoke" => Revoke(HttpUtility.ParseQueryString(text)),
            "/api/account/native/otp/request" => Code(request, JsonDocument.Parse(text).RootElement),
            "/connect/passkey/begin" => Begin(request, HttpUtility.ParseQueryString(text)),
            "/connect/passkey/enroll/begin" => Enrol(request, null),
            "/connect/passkey/enroll" => Enrol(request, JsonDocument.Parse(text).RootElement),
            _ => new(HttpStatusCode.NotFound),
        };
    }

    private HttpResponseMessage Tokens(HttpRequestMessage request, System.Collections.Specialized.NameValueCollection form)
    {
        Assert.Equal("wkp-ui", form["client_id"]);
        switch (form["grant_type"])
        {
            case "refresh_token":
                Assert.Equal((Refresh, "not-a-secret"), (form["refresh_token"], form["client_secret"]));
                Refresh = $"after {++Refreshed}";
                return Granted();
            case "urn:cocoar:otp":
                ForBrowser(request, "code");
                return (form["username"], form["otp_code"]) == ("somebody@example.com", "123456") ? Granted() : Refused("invalid_grant");
            case "urn:cocoar:passkey":
                ForBrowser(request, "passkey");
                var signed = JsonDocument.Parse(form["assertion"]!).RootElement.GetProperty("response").GetProperty("signature").GetString();
                return (form["ceremony_id"], signed) == ("c1", "good") ? Granted() : Refused("invalid_grant");
        }

        Assert.Equal(Challenge, Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!))));
        return Granted(new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = PlatformHost.Issuer,
            Audience = "wkp-ui",
            Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object> { ["sub"] = "u2", ["nonce"] = Nonce },
            SigningCredentials = new(_key, SecurityAlgorithms.EcdsaSha256),
        }));
    }

    private HttpResponseMessage Revoke(System.Collections.Specialized.NameValueCollection form)
    {
        Assert.Equal(("wkp-ui", "not-a-secret"), (form["client_id"], form["client_secret"]));
        Revoked.Add(form["token"]);
        return Answer(new { });
    }

    private HttpResponseMessage Code(HttpRequestMessage request, JsonElement body)
    {
        ForBrowser(request, "mail");
        Assert.Equal("somebody@example.com", body.GetProperty("Email").GetString());
        return Answer(new { Message = "If your email is registered, you will receive a verification code." });
    }

    private HttpResponseMessage Begin(HttpRequestMessage request, System.Collections.Specialized.NameValueCollection form)
    {
        ForBrowser(request, "begin");
        Assert.Equal("wkp-ui", form["client_id"]);
        return Answer(new { ceremonyId = "c1", options = new { challenge = "AAAA", rpId = "localhost" } });
    }

    private static HttpResponseMessage Enrol(HttpRequestMessage request, JsonElement? body)
    {
        Assert.Equal("Bearer opaque", request.Headers.Authorization!.ToString());
        return body is not { } proof ? Answer(new { ceremonyId = "e1", options = new { challenge = "BBBB", rp = new { id = "localhost" } } })
            : (proof.GetProperty("ceremonyId").GetString(), proof.GetProperty("attestation").GetProperty("id").GetString()) == ("e1", "new") ? new(HttpStatusCode.NoContent)
            : Answer(new { Message = "Enrollment session expired. Please try again." }, HttpStatusCode.BadRequest);
    }

    private void ForBrowser(HttpRequestMessage request, string what)
    {
        Assert.Equal("Basic " + Convert.ToBase64String("wkp-ui:not-a-secret"u8), request.Headers.Authorization!.ToString());
        ForBrowsers.Enqueue((what, request.Headers.TryGetValues("Modgud-Forwarded-For", out var address) ? address.Single() : null));
    }

    private HttpResponseMessage Granted(string? idToken = null) =>
        Answer(new { id_token = idToken, access_token = "opaque", token_type = "Bearer", expires_in = 300, refresh_token = Refresh });

    private static HttpResponseMessage Refused(string error) => Answer(new { error }, HttpStatusCode.BadRequest);

    private static HttpResponseMessage Answer(object body, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(body) };
}
