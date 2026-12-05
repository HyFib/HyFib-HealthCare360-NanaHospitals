using HyFib.HealthCare360.Modules.Billing.Documents;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Modules.Billing.Features.Tariffs;

/// <summary>
/// /api/v1/billing/rate-list — the rates a self-paying patient is charged at the signed-in facility today, and the list
/// to print for display in English and the local language (Clinical Establishments Rules 2012, r.9(i)).
/// </summary>
internal static class RateListEndpoints
{
    private static readonly string[] Readers =
        [BillingPermissions.TariffsManage, BillingPermissions.ChargesRead, BillingPermissions.OpCreate, BillingPermissions.IpManage, BillingPermissions.PaymentsCollect];

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/billing/rate-list").WithTags("Billing - Rate list");

        group.MapGet("/", Get).RequireAnyPermission(Readers);
        group.MapGet("/document", Document).RequireAnyPermission(Readers);
        group.MapGet("/pdf", Pdf).RequireAnyPermission(Readers);
    }

    private static async Task<IResult> Get(RateListService rates, ICurrentUser currentUser, CancellationToken ct)
    {
        var (view, problem) = await OpenAsync(rates, currentUser, ct);
        return problem ?? TypedResults.Ok(view);
    }

    private static async Task<IResult> Document(
        [AsParameters] DocumentChoice choice, RateListService rates, DocumentAssets assets, DocumentPrinter printer, ICurrentUser currentUser,
        CancellationToken ct)
    {
        var (view, problem) = await OpenAsync(rates, currentUser, ct);
        if (problem is not null)
        {
            return problem;
        }

        var facilityId = currentUser.FacilityId!.Value;
        return (await printer.PrintOrProblemAsync(PrintTemplateCatalog.RateList, facilityId, choice,
            token => RateListDocument.BuildAsync(facilityId, view!.Rates, view.Language, assets, token), ct)).ToDocumentResult();
    }

    private static async Task<IResult> Pdf(
        [AsParameters] DocumentChoice choice, RateListService rates, DocumentAssets assets, DocumentPrinter printer, IPdfRenderer renderer,
        ICurrentUser currentUser, CancellationToken ct)
    {
        var (view, problem) = await OpenAsync(rates, currentUser, ct);
        if (problem is not null)
        {
            return problem;
        }

        var facilityId = currentUser.FacilityId!.Value;
        return await (await printer.PrintOrProblemAsync(PrintTemplateCatalog.RateList, facilityId, choice,
            token => RateListDocument.BuildAsync(facilityId, view!.Rates, view.Language, assets, token), ct)).ToPdfResultAsync(renderer, ct);
    }

    private static async Task<(RateListView? View, IResult? Problem)> OpenAsync(RateListService rates, ICurrentUser currentUser, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return (null, BillingDb.FacilityRequired.ToProblem());
        }

        return await rates.ForFacilityAsync(facilityId, ct) is { } view
            ? (view, null)
            : (null, Error.NotFound("Facility", facilityId).ToProblem());
    }
}
