using System.ComponentModel;
using System.Security.Claims;
using Wkp.Platform.Climate;
using Wkp.Platform.Forecasts;
using Wkp.Platform.Hosting;
using Wkp.Platform.Identity;
using Wkp.Platform.Store;

namespace Wkp.Platform.Api;

/// <param name="SignIn"><c>oidc</c>, or <c>development</c> where everybody at this computer is signed in.</param>
/// <param name="AgentAddress">Where agents connect to, if the settings name it.</param>
public sealed record MeAnswer(string Name, IReadOnlyList<string> Permissions, string SignIn, string? AgentAddress);

/// <summary>What the answers of the service refer to.</summary>
public sealed record ReferenceAnswer(IReadOnlyList<SourceInfo> Sources, TraitSteps Traits);

/// <summary>The endpoints of <c>/api/v1</c>. Each one names the permission it needs.</summary>
internal static class WeatherEndpoints
{
    private const string Elevation = "Metres above sea level. Without it a station at another height may be used.";
    private const string Languages = "The language of the texts: 'en' or 'de'.";

    public static void MapWeather(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1");
        api.MapGet("/me", (ClaimsPrincipal user, Permissions permissions, AuthSettings auth) =>
            new MeAnswer(user.Actor(), permissions.Of(user), auth.HasProvider ? "oidc" : "development", auth.Agents.Address))
            .RequireAuthorization();

        var read = api.MapGroup("").RequireAuthorization(Permissions.Read).LimitQuestions();
        read.MapGet("/reference", async (Sources sources, CancellationToken cancellationToken) =>
            new ReferenceAnswer([.. (await sources.Read(cancellationToken)).Select(s => s.Source)], Traits.Steps));

        read.MapGet("/weather", (
            double lat, double lon, [Description(Elevation)] double? elevation,
            [Description("The first day at the place, such as 2027-05-01.")] DateOnly from,
            [Description("The last day. A period has at most 62 days.")] DateOnly until,
            [Description(Languages)] string? lang, PlaceWeather weather, CancellationToken cancellationToken) =>
            weather.Answer(new(lat, lon, elevation, from, until), Spoken(lang), cancellationToken)).AddEndpointFilter(PlainNumbers);

        read.MapPost("/weather/query", (WeatherQuery query, ClaimsPrincipal user, WeatherQuestions questions, CancellationToken cancellationToken) =>
            questions.Answer(query, Spoken(query.Lang), user, cancellationToken)).LimitEachQuestion();

        read.MapGet("/climate", (
            double lat, double lon, [Description(Elevation)] double? elevation, [Description(Languages)] string? lang, TypicalWeather typical, CancellationToken cancellationToken) =>
            typical.Year(lat, lon, elevation, Spoken(lang), cancellationToken)).AddEndpointFilter(PlainNumbers);
    }

    private static Language Spoken(string? lang) => lang switch
    {
        null or "en" => Language.En,
        "de" => Language.De,
        _ => throw ProblemException.Invalid("'lang' must be 'en' or 'de'."),
    };

    /// <summary>A comma would count as a separator of thousands: <c>4,8</c> would silently become 48, a place far away.</summary>
    private static ValueTask<object?> PlainNumbers(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        foreach (var name in (string[])["lat", "lon", "elevation"])
        {
            if (context.HttpContext.Request.Query[name].ToString().Contains(','))
            {
                throw ProblemException.Invalid($"'{name}' must be one number with a point for the decimals.");
            }
        }

        return next(context);
    }
}
