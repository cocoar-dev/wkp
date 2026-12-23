using System.ComponentModel;
using System.Security.Claims;
using Wkp.Platform.Editing;
using Wkp.Platform.Hosting;
using Wkp.Platform.Identity;

namespace Wkp.Platform.Api;

/// <summary>The endpoints for the values that people enter.</summary>
internal static class EntryEndpoints
{
    public static void MapEntries(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1");
        var read = api.MapGroup("").RequireAuthorization(Permissions.Read).LimitQuestions();
        read.MapGet("/values", (
            double lat, double lon, [Description("Metres above sea level.")] double? elevation,
            [Description("The name of the value in an answer, such as 'temperatureMax'.")] string field,
            [Description("1 to 12, for a value of the typical weather. Otherwise 'date' is needed.")] int? month, DateOnly? date,
            ClaimsPrincipal user, Permissions permissions, ValueInspection values, CancellationToken cancellationToken) =>
            values.Explain(lat, lon, elevation, field, month, date, permissions.Has(user, Permissions.Edit), cancellationToken))
            .AddEndpointFilter(WeatherEndpoints.PlainQuery);
        read.MapGet("/entries", (
            [Description("Those that are retracted or expired instead of those that count.")] bool? past,
            ClaimsPrincipal user, Permissions permissions, EntryReader entries, CancellationToken cancellationToken) =>
            entries.List(past ?? false, permissions.Has(user, Permissions.Edit), cancellationToken));

        var edit = api.MapGroup("/entries").RequireAuthorization(Permissions.Edit);
        edit.MapPost("", async (EnterValue request, ClaimsPrincipal user, EntryEditor editor, CancellationToken cancellationToken) =>
            TypedResults.Created((string?)null, await editor.Enter(user.Actor(), request, cancellationToken)));
        edit.MapPost("/{id:guid}/retract", (Guid id, RetractEntry request, ClaimsPrincipal user, EntryEditor editor, CancellationToken cancellationToken) =>
            editor.Retract(user.Actor(), id, request.Note, cancellationToken));
        edit.MapPost("/{id:guid}/keep", (Guid id, ClaimsPrincipal user, EntryEditor editor, CancellationToken cancellationToken) =>
            editor.Keep(user.Actor(), id, cancellationToken));
    }
}
