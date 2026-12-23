using HyFib.HealthCare360.Modules.SupportServices.Services;

namespace HyFib.HealthCare360.Modules.SupportServices.Features.Canteen;

/// <summary>
/// /api/v1/public/room-orders — the page a bed's food-ordering QR code opens (CAN-05), anonymous and under the "public" rate
/// limit. The token names the bed, never a person; an unknown or retired one gets one generic 404, so codes cannot be
/// probed. Responses say nothing of the patient. Placing an order asks for a proof of work (SRS SEC-06), checked after
/// validation so an order filled in wrongly neither spends its proof nor counts as a failure; reading an order, or
/// cancelling one the kitchen has not taken on, does not. GET never changes anything.
/// </summary>
internal static class PublicRoomOrderEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/public/room-orders").WithTags("Public")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Public)
            .RequireFeature(FeatureKeys.Canteen);

        // The token is the bed's card: logs record the route template instead of the path.
        group.MapGet("/{token}", async (string token, RoomOrderService orders, CancellationToken ct) =>
                (await orders.MenuAsync(token, ct)).ToOk())
            .WithSensitivePath();
        group.MapPost("/{token}/orders", async (string token, PlaceRoomOrderRequest request, RoomOrderService orders, CancellationToken ct) =>
                (await orders.PlaceAsync(token, request, ct)).ToOk())
            .WithValidation<PlaceRoomOrderRequest>()
            .RequireProofOfWork(AntiAutomationActions.RoomOrder)
            .WithSensitivePath();
        group.MapGet("/{token}/orders/{orderId:guid}", async (string token, Guid orderId, RoomOrderService orders, CancellationToken ct) =>
                (await orders.OrderAsync(token, orderId, ct)).ToOk())
            .WithSensitivePath();
        group.MapPost("/{token}/orders/{orderId:guid}/cancel", async (string token, Guid orderId, RoomOrderService orders, CancellationToken ct) =>
                (await orders.CancelFromRoomAsync(token, orderId, ct)).ToOk())
            .WithSensitivePath();
    }
}
