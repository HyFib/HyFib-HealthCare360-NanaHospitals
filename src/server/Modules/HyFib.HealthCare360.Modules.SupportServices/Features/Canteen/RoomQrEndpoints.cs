using HyFib.HealthCare360.Modules.SupportServices.Services;

namespace HyFib.HealthCare360.Modules.SupportServices.Features.Canteen;

/// <summary>/api/v1/canteen/room-qr — the food-ordering QR codes at the beds: make them for many beds at once, renew or retire one (CAN-05).</summary>
internal static class RoomQrEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/canteen/room-qr").WithTags("Canteen")
            .RequireFeature(FeatureKeys.Canteen)
            .RequirePermission(SupportServicesPermissions.CanteenRoomQr);

        group.MapGet("/", async (Guid? wardId, RoomQrService codes, CancellationToken ct) => (await codes.ListAsync(wardId, ct)).ToOk());
        group.MapPost("/generate", async (GenerateRoomQrRequest request, RoomQrService codes, CancellationToken ct) =>
                (await codes.GenerateAsync(request.BedIds, ct)).ToOk())
            .WithValidation<GenerateRoomQrRequest>();
        group.MapPost("/{id:guid}/rotate", async (Guid id, RoomQrChangeRequest request, RoomQrService codes, CancellationToken ct) =>
                (await codes.RotateAsync(id, request.Version, ct)).ToOk())
            .WithValidation<RoomQrChangeRequest>();
        group.MapPost("/{id:guid}/activate", async (Guid id, RoomQrChangeRequest request, RoomQrService codes, CancellationToken ct) =>
                (await codes.ActivateAsync(id, request.Version, ct)).ToOk())
            .WithValidation<RoomQrChangeRequest>();
        group.MapPost("/{id:guid}/deactivate", async (Guid id, RoomQrChangeRequest request, RoomQrService codes, CancellationToken ct) =>
                (await codes.DeactivateAsync(id, request.Version, ct)).ToOk())
            .WithValidation<RoomQrChangeRequest>();
    }
}
