using Wkp.Platform.Identity;
using Wkp.Platform.Store;

namespace Wkp.Platform.Hosting;

internal static class HealthEndpoints
{
    public static void MapHealth(this WebApplication app)
    {
        app.MapGet("/health/live", () => new { status = "live" }).AllowAnonymous().ExcludeFromDescription();

        app.MapGet("/health/ready", async (DatabaseProbe database, DatabaseState state, CancellationToken cancellationToken) =>
        {
            var checks = new { database = await database.Answers(cancellationToken), migrations = state.IsReady };
            var ready = checks.database && checks.migrations;
            return Results.Json(
                new { status = ready ? "ready" : "not_ready", checks },
                statusCode: ready ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        }).AllowAnonymous().ExcludeFromDescription();

        // Old data is a warning. A restart would not help, so the status stays 200.
        app.MapGet("/health/data", async (Sources sources, CancellationToken cancellationToken) =>
        {
            var states = await sources.Read(cancellationToken);
            return new
            {
                status = states.All(s => s.Delivery is null) ? "empty" : states.Any(s => s.Overdue) ? "overdue" : states.Any(s => s.Refused) ? "refused" : "current",
                sources = states.Select(s => new { s.Source.Key, s.Delivery?.Release, s.Delivery?.IssuedAt, s.Delivery?.RetrievedAt, s.Overdue, s.Refused }),
            };
        }).RequireAuthorization(Permissions.Read).ExcludeFromDescription();
    }
}
