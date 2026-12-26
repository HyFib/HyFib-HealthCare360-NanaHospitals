using HyFib.HealthCare360.Modules.Analytics.Domain;
using HyFib.HealthCare360.Modules.Analytics.Features.Reports;
using HyFib.HealthCare360.Modules.Analytics.Reports;
using HyFib.HealthCare360.Modules.Analytics.Services;
using HyFib.HealthCare360.Platform.Features;

namespace HyFib.HealthCare360.Modules.Analytics.Features.Executive;

/// <summary>
/// /api/v1/executive — the executive dashboard's API, answered on its own address (<see cref="Listener.Executive"/>), to
/// read only: the hospital's KPIs, the reports of its catalogue that name no patient, and the monthly report. Each endpoint
/// needs the dashboard (<see cref="PlatformPermissions.ExecutiveDashboard"/>), and one of the two that say what is shown
/// there (<see cref="ExecutiveAccess"/>); the figures and reports need what the staff app needs for them as well, so they
/// are the ones the person sees at the hospital, and no more.
/// </summary>
internal static class ExecutiveEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/executive").WithTags("Executive dashboard")
            .RequirePermission(PlatformPermissions.ExecutiveDashboard)
            .RequireFeature(FeatureKeys.Mis);

        group.MapGet("/access", Access);
        group.MapGet("/facilities", Facilities).RequireAnyPermission(AnalyticsPermissions.ExecutiveRead);
        group.MapGet("/monthly", Monthly).RequireAnyPermission(AnalyticsPermissions.ExecutiveRead);
        group.MapGet("/lookups/{kind}", Lookups).RequireAnyPermission(AnalyticsPermissions.ExecutiveRead);
        group.MapGet("/kpis", Kpis).RequirePermission(AnalyticsPermissions.ExecutiveReports).RequireAnyPermission(AnalyticsPermissions.KpiRead);
        group.MapGet("/reports", Catalogue).RequirePermission(AnalyticsPermissions.ExecutiveReports).RequireAnyPermission(AnalyticsPermissions.AnyRead);
        group.MapGet("/reports/{id}/run", Run).RequirePermission(AnalyticsPermissions.ExecutiveReports).RequireAnyPermission(AnalyticsPermissions.AnyRead);
    }

    /// <summary>What the dashboard shows the person: nothing, when they were given its sign-in and no more.</summary>
    private static Task<IResult> Access(ReportActors actors, CancellationToken ct) =>
        ForAsync(actors, _ => true, actor => Task.FromResult<IResult>(TypedResults.Ok(ExecutiveAccess.Of(actor))), ct);

    /// <summary>The KPIs of a period and a facility (or all of them), as the staff app's dashboard shows them.</summary>
    private static Task<IResult> Kpis(DateOnly? from, DateOnly? to, string? facilityId, ReportActors actors, KpiService kpis, CancellationToken ct) =>
        ForAsync(actors, access => access.Reports, async actor => (await kpis.GetAsync(actor, from, to, facilityId, ct)).ToOk(), ct);

    /// <summary>The facilities the person may see figures for, and whether all of them together.</summary>
    private static Task<IResult> Facilities(ReportActors actors, FacilityAccess facilities, CancellationToken ct) =>
        ForAsync(actors, _ => true, async actor =>
        {
            var allowed = await facilities.AllowedAsync(actor, ct);
            return TypedResults.Ok(new ExecutiveFacilitiesDto(allowed, await facilities.CanConsolidateAsync(actor, ct), actor.FacilityId));
        }, ct);

    /// <summary>OPD, IPD and discharges of a month (<paramref name="month"/>: any day of it).</summary>
    private static Task<IResult> Monthly(
        DateOnly? month, string? facilityId, string? departmentId, ReportActors actors, MonthlyReportService monthly, CancellationToken ct) =>
        ForAsync(actors, access => access.Monthly, async actor => (await monthly.GetAsync(actor, month, facilityId, departmentId, ct)).ToOk(), ct);

    /// <summary>The reports the person may open here, with the filters each takes.</summary>
    private static Task<IResult> Catalogue(ReportActors actors, ReportCatalog catalog, FacilityAccess facilities, CancellationToken ct) =>
        ForAsync(actors, access => access.Reports, async actor =>
        {
            var reports = ExecutiveReports.VisibleTo(catalog, actor).Select(ExecutiveReports.Item).ToList();
            return TypedResults.Ok(new ExecutiveCatalogueDto(reports, ReportPeriods.All, await facilities.CanConsolidateAsync(actor, ct)));
        }, ct);

    /// <summary>One page of a report, its filters in the query string as the staff app sends them.</summary>
    private static Task<IResult> Run(
        string id, int? page, int? pageSize, string? sort, bool? desc, HttpContext http, ReportActors actors, ReportCatalog catalog, ReportRunner runner,
        ReportPresenter presenter, CancellationToken ct) =>
        ForAsync(actors, access => access.Reports, async actor =>
        {
            // A report that stays at the hospital is answered as one that does not exist: nothing here says that it does.
            if (catalog.Find(id)?.Descriptor is not { } report || !ExecutiveReports.IsShown(report))
            {
                return Error.NotFound("Report", id).ToProblem();
            }

            var request = ReportEndpoints.FromQuery(http.Request.Query, page, pageSize, sort, desc, chart: null);
            var execution = await runner.RunAsync(actor, report.Id, request.Parameters, ct);
            if (execution.IsFailure)
            {
                return execution.Error!.ToProblem();
            }

            var filters = await presenter.DescribeAsync(execution.Value, ct);
            var (result, _) = presenter.Present(execution.Value, filters, request.Page, request.PageSize, request.Sort, request.Desc, request.Chart);
            return TypedResults.Ok(ExecutiveReports.Shape(result, other => catalog.Find(other)?.Descriptor is { } to && ExecutiveReports.CanOpen(to, actor)));
        }, ct);

    /// <summary>The choices of a filter: every kind for the reports, the departments alone for the monthly report.</summary>
    private static Task<IResult> Lookups(
        string kind, string? search, string? facilityId, ReportActors actors, FacilityAccess facilities, ReportingDbContextFactory contexts, CancellationToken ct) =>
        ForAsync(
            actors,
            access => access.Reports || (access.Monthly && string.Equals(kind, "departments", StringComparison.OrdinalIgnoreCase)),
            actor => ReportEndpoints.LookupAsync(actor, kind, search, facilityId, facilities, contexts, ct),
            ct);

    /// <summary>
    /// Answers someone the dashboard shows this to. The endpoints' permissions let a Super Admin through, who holds every one;
    /// what was given for outside the hospital is read by name here (<see cref="ExecutiveAccess"/>).
    /// </summary>
    private static async Task<IResult> ForAsync(
        ReportActors actors, Func<ExecutiveAccess, bool> allowed, Func<ReportActor, Task<IResult>> answer, CancellationToken ct)
    {
        if (await actors.CurrentAsync(ct) is not { } actor)
        {
            return Error.Forbidden("auth.required", "Sign in to use the executive dashboard.").ToProblem();
        }

        return allowed(ExecutiveAccess.Of(actor))
            ? await answer(actor)
            : Error.Forbidden("analytics.executive_not_given", "The hospital has not given your account this part of the dashboard.").ToProblem();
    }
}

/// <summary>
/// The facilities the executive dashboard can show, whether it can show all of them together (<c>facilityId=all</c>), and
/// the one signed in to, which it shows unless another is chosen.
/// </summary>
public sealed record ExecutiveFacilitiesDto(IReadOnlyList<LookupItem> Facilities, bool AllFacilities, Guid? CurrentFacilityId);

/// <summary>GET /api/v1/executive/reports: the reports the person may open outside the hospital, and the periods to choose from.</summary>
public sealed record ExecutiveCatalogueDto(IReadOnlyList<ReportCatalogueItem> Reports, IReadOnlyList<PeriodPreset> Periods, bool CanConsolidate);
