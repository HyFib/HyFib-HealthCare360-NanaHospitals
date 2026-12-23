using HyFib.HealthCare360.Modules.SupportServices.Services;

namespace HyFib.HealthCare360.Modules.SupportServices.Features.Canteen;

/// <summary>
/// /api/v1/canteen/room-orders — the kitchen's side of the food ordered from the beds (CAN-05): take an order on, send it,
/// hand it over (which charges the patient's stay) or cancel it.
/// </summary>
internal static class RoomOrderEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/canteen/room-orders").WithTags("Canteen")
            .RequireFeature(FeatureKeys.Canteen)
            .RequirePermission(SupportServicesPermissions.CanteenRoomOrders);

        group.MapGet("/", async (RoomOrderView? view, DateOnly? date, RoomOrderService orders, CancellationToken ct) =>
            TypedResults.Ok(await orders.ListAsync(view ?? RoomOrderView.Open, date, ct)));
        group.MapGet("/{id:guid}", async (Guid id, RoomOrderService orders, CancellationToken ct) => (await orders.GetAsync(id, ct)).ToOk());
        group.MapPost("/{id:guid}/accept", async (Guid id, RoomOrderStepRequest request, RoomOrderService orders, CancellationToken ct) =>
                (await orders.AcceptAsync(id, request.Version, ct)).ToOk())
            .WithValidation<RoomOrderStepRequest>();
        group.MapPost("/{id:guid}/dispatch", async (Guid id, RoomOrderStepRequest request, RoomOrderService orders, CancellationToken ct) =>
                (await orders.DispatchAsync(id, request.Version, ct)).ToOk())
            .WithValidation<RoomOrderStepRequest>();
        group.MapPost("/{id:guid}/deliver", async (Guid id, RoomOrderStepRequest request, RoomOrderService orders, CancellationToken ct) =>
                (await orders.DeliverAsync(id, request.Version, ct)).ToOk())
            .WithValidation<RoomOrderStepRequest>();
        group.MapPost("/{id:guid}/cancel", async (Guid id, CancelRoomOrderRequest request, RoomOrderService orders, CancellationToken ct) =>
                (await orders.CancelAsync(id, request.Reason, request.NotAccepted, request.Version, ct)).ToOk())
            .WithValidation<CancelRoomOrderRequest>();
    }
}
