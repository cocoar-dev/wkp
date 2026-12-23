using System.Security.Claims;
using Wkp.Platform.Agents;
using Wkp.Platform.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.Tokens;

namespace Wkp.Platform.Identity;

internal static class IdentitySetup
{
    public const string Bearer = JwtBearerDefaults.AuthenticationScheme;
    public const string Cookie = "cookie";
    public const string Provider = "oidc";

    /// <summary>The cookie of a session in the browser.</summary>
    public const string SessionName = "__Host-wkp";

    /// <summary>Bearer tokens at the endpoint for agents, which may have been issued for its address alone.</summary>
    private const string Agent = "agent";

    /// <summary>Chooses between bearer token and session.</summary>
    private const string Any = "any";

    private const string ChangeHeader = "X-WKP-Request";

    private static readonly string[] Algorithms = [SecurityAlgorithms.RsaSha256, SecurityAlgorithms.EcdsaSha256];

    /// <summary>How long a session holds after its last use when the provider is asked in between.</summary>
    private static readonly TimeSpan Lasting = TimeSpan.FromDays(30);

    /// <summary>How long a session holds whose permissions nobody can ask for again. Whoever leaves the browser open signs in again on the next day.</summary>
    private static readonly TimeSpan Unasked = TimeSpan.FromHours(8);

    public static void AddIdentity(this WebApplicationBuilder builder, AuthSettings settings)
    {
        settings.Validate(builder.Environment);
        var permissions = new Permissions(settings);
        builder.Services.AddSingleton(permissions);
        // For the way to the provider and back. A session needs no key of the service, see SessionStore.
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();

        var authorization = builder.Services.AddAuthorizationBuilder();
        foreach (var permission in Permissions.All)
        {
            authorization.AddPolicy(permission, p => p.RequireAuthenticatedUser().RequireAssertion(c => permissions.Has(c.User, permission)));
        }

        authorization.AddPolicy(AgentSignIn.Policy, p =>
        {
            p.RequireAuthenticatedUser().RequireAssertion(c => permissions.Has(c.User, Permissions.Read));
            if (settings.HasProvider)
            {
                // Never the session: a browser sends it along with requests that other sites cause.
                p.AddAuthenticationSchemes(Agent);
            }
        });

        // An endpoint that names no permission needs one nevertheless.
        authorization.SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser().RequireAssertion(c => permissions.Has(c.User, Permissions.Read)).Build());

        if (!settings.HasProvider)
        {
            builder.Services.AddAuthentication(DevelopmentHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, DevelopmentHandler>(DevelopmentHandler.SchemeName, null);
            return;
        }

        var authentication = builder.Services.AddAuthentication(Any)
            .AddPolicyScheme(Any, null, o => o.ForwardDefaultSelector = http => settings.HasSignIn && !HasToken(http) && !SignInPage.SignsIn(http) ? Cookie : Bearer)
            .AddJwtBearer(Bearer, o =>
            {
                AcceptTokens(o, settings.Authority, settings.Audience);
                o.Events = new() { OnAuthenticationFailed = SayWhenKeysAreMissing };
            })
            .AddJwtBearer(Agent, o =>
            {
                AcceptTokens(o, settings.Authority, settings.Audience, settings.Agents.Address);
                o.Events = AgentSignIn.Answers(settings);
                o.Events.OnAuthenticationFailed = SayWhenKeysAreMissing;
            });
        if (settings.HasSignIn)
        {
            authentication.AddCookie(Cookie, KeepSession).AddOpenIdConnect(Provider, o => SignIn(o, settings, permissions));
            builder.Services.AddSingleton<ProviderClient>().AddSingleton<SessionStore>().AddSingleton<Sessions>().AddSingleton<SignInLimits>();
            builder.Services.AddOptions<CookieAuthenticationOptions>(Cookie).Configure<Sessions>((o, sessions) => o.SessionStore = sessions);
        }
    }

    /// <summary>
    /// A browser sends the session along with requests that other sites cause, but no site can add this header to them.
    /// A bearer token is never sent on its own.
    /// </summary>
    public static void UseChangeHeader(this WebApplication app) => app.Use(async (http, next) =>
    {
        var changes = !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method) || HttpMethods.IsOptions(http.Request.Method));
        if (changes && !HasToken(http) && http.Request.Headers[ChangeHeader] != "1")
        {
            throw new ProblemException(StatusCodes.Status403Forbidden, "forbidden", $"Without a token this request needs the header '{ChangeHeader}: 1'.");
        }

        await next(http);
    });

    public static void MapIdentity(this WebApplication app)
    {
        var settings = app.Services.GetRequiredService<AuthSettings>();
        app.MapGet("/auth/sign-in", async (HttpContext http, string? returnUrl) =>
        {
            var target = IsLocal(returnUrl) ? returnUrl! : "/";
            if (!settings.HasProvider)
            {
                http.Response.Redirect(target);
                return;
            }

            if (!settings.HasSignIn)
            {
                throw ProblemException.NotFound("This service has no sign-in. Use a bearer token.");
            }

            try
            {
                await http.ChallengeAsync(Provider, new() { RedirectUri = target });
            }
            catch (InvalidOperationException) when (!http.Response.HasStarted)
            {
                throw ProviderUnavailable();
            }
        }).AllowAnonymous().ExcludeFromDescription();

        app.MapPost("/auth/sign-out", async (HttpContext http) =>
        {
            if (settings.HasSignIn)
            {
                await http.SignOutAsync(Cookie);
            }

            return Results.NoContent();
        }).AllowAnonymous().ExcludeFromDescription();

        app.MapSignInPage(settings);
    }

    /// <summary>Only a path of this site, so that a link to the sign-in cannot lead somewhere else.</summary>
    internal static bool IsLocal(string? url) =>
        url is ['/', ..] && !url.StartsWith("//", StringComparison.Ordinal) && !url.Contains('\\') && !url.Any(char.IsControl);

    private static bool HasToken(HttpContext http) =>
        http.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Without the keys of the provider nobody knows whether a token is good. A client that hears 401 takes it for refused and may sign its
    /// person out.
    /// </summary>
    private static async Task SayWhenKeysAreMissing(Microsoft.AspNetCore.Authentication.JwtBearer.AuthenticationFailedContext context)
    {
        // Which check fails first without them depends on the library. With the keys at hand this asks nobody.
        if (context.Exception is ProblemException || context.Options.ConfigurationManager is not { } provider)
        {
            return;
        }

        try
        {
            await provider.GetConfigurationAsync(context.HttpContext.RequestAborted).WaitAsync(TimeSpan.FromSeconds(3), context.HttpContext.RequestAborted);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or HttpRequestException or TimeoutException)
        {
            throw ProviderUnavailable();
        }
    }

    private static void AcceptTokens(JwtBearerOptions options, string? authority, params string?[] audiences)
    {
        options.Authority = authority;
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new()
        {
            ValidAudiences = audiences.OfType<string>(),
            ValidAlgorithms = Algorithms,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "name",
        };
    }

    private static void KeepSession(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = SessionName;
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.Path = "/";
        options.TicketDataFormat = new SessionCookie();
        options.ExpireTimeSpan = Unasked;
        options.SlidingExpiration = true;
        options.Events.OnCheckSlidingExpiration = context =>
        {
            context.ShouldRenew = context.ElapsedTime >= TimeSpan.FromDays(1);
            return Task.CompletedTask;
        };
        options.Events.OnSigningIn = context =>
        {
            var lasts = context.Properties.GetTokenValue(ProviderClient.RefreshToken) is { Length: > 0 };
            (context.Properties.IsPersistent, context.Properties.AllowRefresh) = (lasts, lasts);
            context.Properties.ExpiresUtc = context.Properties.IssuedUtc + (lasts ? Lasting : Unasked);
            return Task.CompletedTask;
        };
        // The API answers with a status, the user interface decides when to sign in.
        options.Events.OnRedirectToLogin = context => Status(context, StatusCodes.Status401Unauthorized);
        options.Events.OnRedirectToAccessDenied = context => Status(context, StatusCodes.Status403Forbidden);

        static Task Status(RedirectContext<CookieAuthenticationOptions> context, int status)
        {
            context.Response.StatusCode = status;
            return Task.CompletedTask;
        }
    }

    private static void SignIn(OpenIdConnectOptions options, AuthSettings settings, Permissions permissions)
    {
        options.Authority = settings.Authority;
        options.ClientId = settings.ClientId;
        options.ClientSecret = settings.ClientSecret;
        options.SignInScheme = Cookie;
        options.CallbackPath = "/auth/callback";
        options.ResponseType = "code";
        options.ResponseMode = "query";
        options.UsePkce = true;
        // For the session, which takes the two it needs.
        options.SaveTokens = true;
        options.GetClaimsFromUserInfoEndpoint = true;
        options.MapInboundClaims = false;
        options.NonceCookie.SameSite = SameSiteMode.Lax;
        options.CorrelationCookie.SameSite = SameSiteMode.Lax;
        options.TokenValidationParameters.ValidAlgorithms = Algorithms;
        options.TokenValidationParameters.NameClaimType = "name";
        options.ClaimActions.MapUniqueJsonKey("name", "name");
        options.ClaimActions.MapUniqueJsonKey("preferred_username", "preferred_username");
        options.ClaimActions.MapJsonKey(settings.PermissionClaim, settings.PermissionClaim);
        options.ClaimActions.MapCustomJson(Permissions.AccessClaim, user => user.TryGetProperty(Permissions.AccessClaim, out var access) ? access.GetRawText() : null);
        options.Scope.Clear();
        foreach (var scope in settings.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            options.Scope.Add(scope);
        }

        options.Events = new()
        {
            OnTicketReceived = async context =>
            {
                context.Principal = Used(context.Principal!, settings, permissions);
                await context.HttpContext.RequestServices.GetRequiredService<Sessions>().Leave(context.HttpContext);
            },
            OnRemoteFailure = context =>
            {
                context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(IdentitySetup))
                    .LogWarning("A sign-in failed ({Kind}).", context.Failure?.GetType().Name);
                context.Response.Redirect("/?signIn=failed");
                context.HandleResponse();
                return Task.CompletedTask;
            },
        };
    }

    /// <summary>A session holds what this service uses and nothing else the provider said.</summary>
    internal static ClaimsPrincipal Used(ClaimsPrincipal user, AuthSettings settings, Permissions permissions)
    {
        string[] used = ["sub", "name", "preferred_username"];
        return new(new ClaimsIdentity(
            [.. user.Claims.Where(c => used.Contains(c.Type)), .. permissions.Granted(user).Select(value => new Claim(settings.PermissionClaim, value))],
            Provider, "name", null));
    }

    internal static ProblemException ProviderUnavailable() => ProblemException.Unavailable("The identity provider is not available.");
}
