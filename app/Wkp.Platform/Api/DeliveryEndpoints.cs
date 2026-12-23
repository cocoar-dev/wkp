using System.ComponentModel;
using System.Security.Claims;
using Wkp.Platform.Identity;
using Wkp.Platform.Importing;

namespace Wkp.Platform.Api;

/// <param name="Force">Publishes although the findings forbid it.</param>
/// <param name="Note">Why. Needed against the findings.</param>
public sealed record PublishDelivery(bool Force = false, string? Note = null);

public sealed record RejectDelivery(string? Note = null);

/// <summary>The endpoints for what import tools deliver.</summary>
internal static class DeliveryEndpoints
{
    public static void MapDeliveries(this IEndpointRouteBuilder app)
    {
        var publish = app.MapGroup("/api/v1").RequireAuthorization(Permissions.Publish);

        publish.MapGet("/intake", (Deliveries deliveries, CancellationToken cancellationToken) => deliveries.Intake(cancellationToken));
        publish.MapPost("/intake/{id:long}/seal", async (
            long id, ClaimsPrincipal user, DeliverySealer sealer, Deliveries deliveries, CancellationToken cancellationToken) =>
        {
            var delivery = await sealer.Seal(id, user.Actor(), cancellationToken);
            return TypedResults.Created($"/api/v1/deliveries/{delivery}", await deliveries.One(delivery, cancellationToken));
        });

        publish.MapGet("/deliveries", (Deliveries deliveries, CancellationToken cancellationToken) => deliveries.All(cancellationToken));
        publish.MapGet("/deliveries/{id:long}", (long id, Deliveries deliveries, CancellationToken cancellationToken) => deliveries.One(id, cancellationToken));
        publish.MapGet("/deliveries/{id:long}/changes", (
            long id, [Description("The name of a value, such as 'rainDayShare'. Without it the one that changed at the most stations.")] string? field,
            DeliveryComparison comparison, CancellationToken cancellationToken) => comparison.Changes(id, field, cancellationToken));
        publish.MapPost("/deliveries/{id:long}/publish", async (
            long id, PublishDelivery request, ClaimsPrincipal user, DeliveryPublisher publisher, Deliveries deliveries, CancellationToken cancellationToken) =>
        {
            await publisher.Publish(id, user.Actor(), request.Force, request.Note, cancellationToken);
            return await deliveries.One(id, cancellationToken);
        });
        publish.MapPost("/deliveries/{id:long}/reject", async (
            long id, RejectDelivery request, ClaimsPrincipal user, DeliveryPublisher publisher, Deliveries deliveries, CancellationToken cancellationToken) =>
        {
            await publisher.Reject(id, user.Actor(), request.Note, cancellationToken);
            return await deliveries.One(id, cancellationToken);
        });
    }
}
