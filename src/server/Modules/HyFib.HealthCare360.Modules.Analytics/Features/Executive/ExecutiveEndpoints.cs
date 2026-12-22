using HyFib.HealthCare360.Modules.Analytics.Services;
using HyFib.HealthCare360.Platform.Features;

namespace HyFib.HealthCare360.Modules.Analytics.Features.Executive;

/// <summary>
/// /api/v1/executive — the executive dashboard's API, answered on its own address (<see cref="Listener.Executive"/>): the
/// hospital's KPIs and the facilities they can be shown for, to read only. Each endpoint needs the dashboard
/// (<see cref="PlatformPermissions.ExecutiveDashboard"/>) as well as what the staff app's Executive dashboard needs, so the
/// figures are the ones the person sees at the hospital, and no more.
/// </summary>
internal static class ExecutiveEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/executive").WithTags("Executive dashboard")
            .RequirePermission(PlatformPermissions.ExecutiveDashboard)
            .RequireAnyPermission(AnalyticsPermissions.KpiRead)
            .RequireFeature(FeatureKeys.Mis);

        group.MapGet("/kpis", Kpis);
        group.MapGet("/facilities", Facilities);
    }

    /// <summary>The KPIs of a period and a facility (or all of them), as the staff app's dashboard shows them.</summary>
    private static async Task<IResult> Kpis(DateOnly? from, DateOnly? to, string? facilityId, ReportActors actors, KpiService kpis, CancellationToken ct) =>
        await actors.CurrentAsync(ct) is { } actor ? (await kpis.GetAsync(actor, from, to, facilityId, ct)).ToOk() : SignInRequired();

    /// <summary>The facilities the person may see figures for, and whether all of them together.</summary>
    private static async Task<IResult> Facilities(ReportActors actors, FacilityAccess facilities, CancellationToken ct)
    {
        if (await actors.CurrentAsync(ct) is not { } actor)
        {
            return SignInRequired();
        }

        var allowed = await facilities.AllowedAsync(actor, ct);
        return TypedResults.Ok(new ExecutiveFacilitiesDto(allowed, await facilities.CanConsolidateAsync(actor, ct), actor.FacilityId));
    }

    private static IResult SignInRequired() => Error.Forbidden("auth.required", "Sign in to use the executive dashboard.").ToProblem();
}

/// <summary>
/// The facilities the executive dashboard can show, whether it can show all of them together (<c>facilityId=all</c>), and
/// the one signed in to, which it shows unless another is chosen.
/// </summary>
public sealed record ExecutiveFacilitiesDto(IReadOnlyList<LookupItem> Facilities, bool AllFacilities, Guid? CurrentFacilityId);
