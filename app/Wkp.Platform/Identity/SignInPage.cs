using System.Net;
using System.Text.Json;
using Wkp.Platform.Api;
using Microsoft.AspNetCore.Authentication;

namespace Wkp.Platform.Identity;

/// <param name="OwnPage">Whether the user interface asks for a code or a passkey itself. Otherwise <c>/auth/sign-in</c> leads to the provider.</param>
public sealed record SignInOptions(bool OwnPage);

public sealed record CodeRequest(string Email);

public sealed record CodeProof(string Email, string Code);

/// <param name="Credential">What the browser made of the options that came with the identifier.</param>
public sealed record PasskeyProof(string CeremonyId, JsonElement Credential);

/// <param name="Options">For <c>navigator.credentials</c>, in the JSON of WebAuthn.</param>
public sealed record PasskeyCeremony(string CeremonyId, JsonElement Options);

/// <summary>
/// What the sign-in page of the user interface calls. The service passes codes and passkeys on to Modgud and keeps none of them, and the
/// browser never gets a token.
/// </summary>
internal static class SignInPage
{
    /// <summary>Longer than any address that a mail reaches.</summary>
    private const int MaxLength = 320;

    /// <summary>Nobody waits longer for a page. What was entered is spent all the same.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How long after a sign-in somebody may set up a passkey. Otherwise a browser that was left open for a moment would let in for good
    /// whoever adds one there.
    /// </summary>
    private static readonly TimeSpan Recent = TimeSpan.FromMinutes(15);

    /// <summary>Marks the steps that open a session. The one a browser has does not count for them.</summary>
    private sealed record Opens;

    public static bool SignsIn(HttpContext http) => http.GetEndpoint()?.Metadata.GetMetadata<Opens>() is not null;

    public static void MapSignInPage(this WebApplication app, AuthSettings settings)
    {
        app.MapGet("/auth/options", () => new SignInOptions(settings.OwnPage)).AllowAnonymous().ExcludeFromDescription();
        if (!settings.OwnPage)
        {
            return;
        }

        var steps = app.MapGroup("/auth").AllowAnonymous().ExcludeFromDescription().WithMetadata(new Opens());
        steps.AddEndpointFilter((context, next) =>
        {
            context.HttpContext.RequestServices.GetRequiredService<SignInLimits>().Step(context.HttpContext);
            return next(context);
        });
        steps.MapPost("/code", async (HttpContext http, ProviderClient provider, SignInLimits limits, CodeRequest request) =>
        {
            var email = Entered(request.Email);
            limits.Code(http);
            Granted(http, "code_invalid", await Ask(http, end => provider.SendCode(email, http.Connection.RemoteIpAddress, end)));
            return Results.NoContent();
        });
        steps.MapPost("/code/redeem", (HttpContext http, ProviderClient provider, CodeProof proof) =>
        {
            var (email, code) = (Entered(proof.Email), Entered(proof.Code));
            return Open(http, provider, "code_invalid", end => provider.Redeem(
                "urn:cocoar:otp", http.Connection.RemoteIpAddress, end, new("username", email), new("otp_code", code)));
        });
        steps.MapPost("/passkey/begin", async (HttpContext http, ProviderClient provider) =>
            Ceremony(Granted(http, "passkey_refused", await Ask(http, end => provider.BeginPasskey(http.Connection.RemoteIpAddress, end)))));
        steps.MapPost("/passkey", (HttpContext http, ProviderClient provider, PasskeyProof proof) => Open(http, provider, "passkey_refused", end => provider.Redeem(
            "urn:cocoar:passkey", http.Connection.RemoteIpAddress, end, new("ceremony_id", proof.CeremonyId), new("assertion", proof.Credential.GetRawText()))));

        // Everybody with a session, whatever that person may do.
        var passkeys = app.MapGroup("/auth/passkeys").ExcludeFromDescription()
            .RequireAuthorization(p => p.AddAuthenticationSchemes(IdentitySetup.Cookie).RequireAuthenticatedUser());
        passkeys.MapPost("/begin", async (HttpContext http, ProviderClient provider, Sessions sessions) =>
        {
            if (!sessions.IsRecent((await http.AuthenticateAsync(IdentitySetup.Cookie)).Properties, Recent))
            {
                throw SignInAgain();
            }

            var token = await Token(http);
            return Ceremony(Granted(http, "passkey_refused", await Ask(http, end => provider.BeginEnrolment(token, end))));
        });
        passkeys.MapPost("", async (HttpContext http, ProviderClient provider, PasskeyProof proof) =>
        {
            var token = await Token(http);
            Granted(http, "passkey_refused", await Ask(http, end => provider.Enrol(token, proof, end)));
            return Results.NoContent();
        });
    }

    /// <summary>Redeems a proof and opens the session of the person it belongs to.</summary>
    private static async Task<IResult> Open(HttpContext http, ProviderClient provider, string refused, Func<CancellationToken, Task<ProviderAnswer>> redeem)
    {
        http.RequestServices.GetRequiredService<SignInLimits>().Proof();
        var answer = Granted(http, refused, await Ask(http, redeem));
        var (access, refresh) = (answer.Text(ProviderClient.AccessToken) ?? "", answer.Text(ProviderClient.RefreshToken) ?? "");
        try
        {
            var user = await Ask(http, end => provider.Person(access, end));
            await http.RequestServices.GetRequiredService<Sessions>().Leave(http);
            var properties = new AuthenticationProperties();
            properties.StoreTokens([new() { Name = ProviderClient.AccessToken, Value = access }, new() { Name = ProviderClient.RefreshToken, Value = refresh }]);
            await http.SignInAsync(IdentitySetup.Cookie, user, properties);
            return Results.NoContent();
        }
        catch
        {
            await provider.Revoke(refresh);
            throw;
        }
    }

    /// <summary>The access token of the session. It is at most as old as the last answer of the provider.</summary>
    private static async Task<string> Token(HttpContext http) =>
        await http.GetTokenAsync(IdentitySetup.Cookie, ProviderClient.AccessToken) is { Length: > 0 } token ? token : throw IdentitySetup.ProviderUnavailable();

    private static string Entered(string? text) =>
        text?.Trim() is { Length: > 0 and <= MaxLength } entered ? entered : throw ProblemException.Invalid("Something is missing or too long.");

    /// <summary>Goes on when the browser is gone, because the provider takes each proof only once.</summary>
    private static async Task<T> Ask<T>(HttpContext http, Func<CancellationToken, Task<T>> question)
    {
        using var end = new CancellationTokenSource(Patience);
        try
        {
            return await question(end.Token);
        }
        catch (Exception exception) when (ProviderClient.IsMissing(exception))
        {
            Log(http).LogWarning("The provider does not answer the sign-in page ({Kind}).", exception.GetType().Name);
            throw IdentitySetup.ProviderUnavailable();
        }
    }

    /// <param name="refused">What to call it when the provider does not accept the proof.</param>
    private static ProviderAnswer Granted(HttpContext http, string refused, ProviderAnswer answer)
    {
        if (answer.IsSuccess)
        {
            return answer;
        }

        switch (answer)
        {
            case { Status: HttpStatusCode.TooManyRequests }:
                throw ProblemException.RateLimited(answer.RetryAfter);
            case { Error: "invalid_grant" } or { Status: HttpStatusCode.BadRequest, Error: null }:
                throw new ProblemException(StatusCodes.Status400BadRequest, refused, "The provider did not accept this. It may be used or too old.");
            case { Error: "mfa_required" or "interaction_required" }:
                throw new ProblemException(StatusCodes.Status400BadRequest, "second_factor", "This account needs a second factor. The page of the provider asks for it.");
            case { Error: "insufficient_user_authentication" }:
                throw SignInAgain();
            default:
                // Mostly a missing permission of the client. The code names no person.
                Log(http).LogWarning("The provider refuses the sign-in page ({Status} {Error}).", (int)answer.Status, answer.Error);
                throw IdentitySetup.ProviderUnavailable();
        }
    }

    private static ProblemException SignInAgain() => new(StatusCodes.Status400BadRequest, "sign_in_again", "This needs a recent sign-in.");

    private static PasskeyCeremony Ceremony(ProviderAnswer answer) =>
        answer.Text("ceremonyId") is { } id && answer.Body.TryGetProperty("options", out var options) ? new(id, options) : throw IdentitySetup.ProviderUnavailable();

    private static ILogger Log(HttpContext http) => http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SignInPage));
}
