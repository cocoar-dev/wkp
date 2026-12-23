using System.Security.Claims;
using Wkp.Platform.Hosting;
using Wkp.Platform.Identity;
using Wkp.Platform.Store;

namespace Wkp.Platform.Api;

/// <param name="SignIn"><c>oidc</c>, or <c>development</c> where everybody at this computer is signed in.</param>
/// <param name="AgentAddress">Where agents connect to, if the settings name it.</param>
public sealed record MeAnswer(string Name, IReadOnlyList<string> Permissions, string SignIn, string? AgentAddress);

/// <summary>What the answers of the service refer to.</summary>
public sealed record ReferenceAnswer(IReadOnlyList<SourceInfo> Sources);

/// <summary>The endpoints of <c>/api/v1</c>. Each one names the permission it needs.</summary>
internal static class WeatherEndpoints
{
    public static void MapWeather(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1");
        api.MapGet("/me", (ClaimsPrincipal user, Permissions permissions, AuthSettings auth) =>
            new MeAnswer(user.Actor(), permissions.Of(user), auth.HasProvider ? "oidc" : "development", auth.Agents.Address))
            .RequireAuthorization();

        var read = api.MapGroup("").RequireAuthorization(Permissions.Read).LimitQuestions();
        read.MapGet("/reference", async (Sources sources, CancellationToken cancellationToken) =>
            new ReferenceAnswer([.. (await sources.Read(cancellationToken)).Select(s => s.Source)]));
    }
}
