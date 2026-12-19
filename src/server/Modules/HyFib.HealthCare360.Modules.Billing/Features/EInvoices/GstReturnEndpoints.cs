using System.Text;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Services;

namespace HyFib.HealthCare360.Modules.Billing.Features.EInvoices;

/// <summary>
/// /api/v1/billing/gst-returns — GSTR-1 and GSTR-3B of the signed-in facility's GSTIN for a month (<c>?month=2026-10</c>),
/// the GSTN offline tool's JSON of GSTR-1, and the record of its filing.
/// </summary>
internal static class GstReturnEndpoints
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/billing/gst-returns").WithTags("Billing").RequirePermission(BillingPermissions.GstReturns);
        // ?registration=pharmacy: the returns of the pharmacy's own GSTIN, apart from the hospital's (the default).
        group.MapGet("/gstr1", async (string? month, GstRegistrationKind? registration, GstReturnService returns, CancellationToken ct) =>
            Month(month) is not { } m ? BadMonth() : (await returns.Gstr1Async(m.Year, m.Month, ct, registration ?? GstRegistrationKind.Hospital)).ToOk());
        group.MapGet("/gstr3b", async (string? month, GstRegistrationKind? registration, GstReturnService returns, CancellationToken ct) =>
            Month(month) is not { } m ? BadMonth() : (await returns.Gstr3bAsync(m.Year, m.Month, ct, registration ?? GstRegistrationKind.Hospital)).ToOk());
        // Whether the month's GSTR-1 was filed on the portal, as the accountant records it: once, then corrected with a reason.
        group.MapGet("/gstr1/filing", async (string? month, GstRegistrationKind? registration, GstFilingService filings, CancellationToken ct) =>
            Month(month) is not { } m ? BadMonth() : (await filings.GetAsync(m.Year, m.Month, ct, registration ?? GstRegistrationKind.Hospital)).ToOk());
        group.MapPost("/gstr1/filing", async (MarkGstr1FiledRequest request, GstFilingService filings, CancellationToken ct) =>
            (await filings.MarkFiledAsync(request, ct)).ToOk()).WithValidation<MarkGstr1FiledRequest>();
        group.MapPut("/gstr1/filing", async (CorrectGstr1FilingRequest request, GstFilingService filings, CancellationToken ct) =>
            (await filings.CorrectAsync(request, ct)).ToOk()).WithValidation<CorrectGstr1FilingRequest>();
        group.MapGet("/gstr1/json", async (string? month, GstRegistrationKind? registration, GstReturnService returns, CancellationToken ct) =>
        {
            if (Month(month) is not { } m)
            {
                return BadMonth();
            }

            var built = await returns.Gstr1JsonAsync(m.Year, m.Month, ct, registration ?? GstRegistrationKind.Hospital);
            return built.IsFailure
                ? built.Error!.ToProblem()
                : TypedResults.File(Encoding.UTF8.GetBytes(built.Value.Json.ToJsonString(Indented)), "application/json", built.Value.FileName);
        });
    }

    private static (int Year, int Month)? Month(string? month) =>
        DateOnly.TryParseExact($"{month}-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
        && date.Year >= 2017
            ? (date.Year, date.Month)
            : null;

    private static IResult BadMonth() => Error.Field("month", "Choose the month, as 2026-10 (GST began in July 2017).").ToProblem();
}
