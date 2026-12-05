using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Features.Rostering;

/// <summary>
/// Swap and change requests (ROS-06): /api/v1/hr/me/roster — a member of staff's colleagues' published duties, and their own
/// requests, asked for, agreed to, declined or withdrawn; /api/v1/hr/roster/swaps — the facility's requests for HR, who decide
/// them in the approvals inbox.
/// </summary>
internal static class RosterSwapEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var me = app.MapGroup("/api/v1/hr/me/roster").WithTags("HR self-service").RequirePermission(HRPermissions.Self);
        me.MapGet("/colleagues", async (DateOnly? from, DateOnly? to, RosterSwapService swaps, CancellationToken ct) =>
            (await swaps.ColleaguesAsync(from, to, ct)).ToOk());
        me.MapGet("/swaps", async (RosterSwapService swaps, CancellationToken ct) => (await swaps.MineAsync(ct)).ToOk());
        me.MapPost("/swaps", async (CreateRosterSwapRequest r, RosterSwapService swaps, CancellationToken ct) =>
                (await swaps.CreateAsync(r, ct)).ToCreated(id => $"/api/v1/hr/me/roster/swaps/{id}"))
            .WithValidation<CreateRosterSwapRequest>();
        me.MapPost("/swaps/{id:guid}/accept", async (Guid id, RespondRosterSwapRequest r, RosterSwapService swaps, CancellationToken ct) =>
                (await swaps.AcceptAsync(id, r, ct)).ToOk())
            .WithValidation<RespondRosterSwapRequest>();
        me.MapPost("/swaps/{id:guid}/decline", async (Guid id, RespondRosterSwapRequest r, RosterSwapService swaps, CancellationToken ct) =>
                (await swaps.DeclineAsync(id, r, ct)).ToOk())
            .WithValidation<RespondRosterSwapRequest>();
        me.MapPost("/swaps/{id:guid}/cancel", async (Guid id, RespondRosterSwapRequest r, RosterSwapService swaps, CancellationToken ct) =>
                (await swaps.CancelAsync(id, r, ct)).ToOk())
            .WithValidation<RespondRosterSwapRequest>();

        app.MapGet("/api/v1/hr/roster/swaps", async (RosterSwapStatus? status, RosterSwapService swaps, CancellationToken ct) =>
                TypedResults.Ok(await swaps.ListAsync(status, ct)))
            .WithTags("HR").RequirePermission(HRPermissions.RosterManage);
    }
}
