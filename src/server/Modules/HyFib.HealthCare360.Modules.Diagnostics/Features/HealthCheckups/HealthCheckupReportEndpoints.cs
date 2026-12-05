using HyFib.HealthCare360.Modules.Clinical;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Modules.Diagnostics.Documents;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Modules.Diagnostics.Features.HealthCheckups;

/// <summary>
/// /api/v1/health-checkups/bookings/{id}/report/document and /pdf: the full health check-up report (MHC-04), with the
/// reviewing doctor's summary and every released result of the package. Bookings belong to the Clinical module, which
/// serves the report's data at <c>/report</c>; the document is made here because it includes the diagnostics results.
/// The rules are those of Clinical's <c>/report</c>: the same permissions, the chart's guard and an entry in the PHI access
/// audit. The report carries every released result of the package, an HIV test's among them, so it opens as the chart
/// does (DX-3): not for a restricted (VIP) record, nor for one in a sensitive category (HIV, mental health, MTP, sexual
/// violence) the user holds no permission of, without break-the-glass. The desk, which books check-ups, is refused in
/// words that name no category (<see cref="PatientAccessGuard.EnsureCanOpenDocumentsAsync"/>).
/// </summary>
internal static class HealthCheckupReportEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var bookings = app.MapGroup("/api/v1/health-checkups/bookings").WithTags("Health Checkups");
        bookings.MapGet("/{id:guid}/report/document", Document).RequireAnyPermission(ClinicalPermissions.HealthCheckManage, ClinicalPermissions.EmrRead);
        bookings.MapGet("/{id:guid}/report/pdf", Pdf).RequireAnyPermission(ClinicalPermissions.HealthCheckManage, ClinicalPermissions.EmrRead);
    }

    /// <summary>The A4 report as the staff app prints it: the same document as the PDF.</summary>
    private static async Task<IResult> Document(
        Guid id, [AsParameters] DocumentChoice choice, HealthCheckupService checkups, HealthCheckupResultsBuilder results, ReportDocumentFrame frame,
        DocumentPrinter printer, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var (document, problem) = await BuildAsync(id, n => $"Printed health check-up report {n}", choice, checkups, results, frame, printer, guard, audit, ct);
        return problem ?? TypedResults.Ok(document!.ToDto());
    }

    private static async Task<IResult> Pdf(
        Guid id, [AsParameters] DocumentChoice choice, HealthCheckupService checkups, HealthCheckupResultsBuilder results, ReportDocumentFrame frame,
        DocumentPrinter printer, IPdfRenderer renderer, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var (document, problem) = await BuildAsync(
            id, n => $"Downloaded health check-up report {n} as a PDF", choice, checkups, results, frame, printer, guard, audit, ct);
        return problem ?? await document!.ToPdfAsync(renderer, ct);
    }

    // The booking is checked and the access recorded before any result is read.
    private static async Task<(PrintableDocument? Document, IResult? Problem)> BuildAsync(
        Guid id, Func<string, string> action, DocumentChoice choice, HealthCheckupService checkups, HealthCheckupResultsBuilder results,
        ReportDocumentFrame frame, DocumentPrinter printer, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var report = await checkups.ReportAsync(id, ct);
        if (report.IsFailure)
        {
            return (null, report.Error!.ToProblem());
        }

        var checkup = report.Value;
        var access = await guard.EnsureCanOpenDocumentsAsync(checkup.Booking.PatientId, ct);
        if (access.IsFailure)
        {
            return (null, access.Error!.ToProblem());
        }

        await audit.PatientRecordAccessedAsync(checkup.Booking.PatientId, action(checkup.Booking.BookingNumber), ct);
        var lines = await results.BuildAsync(checkup.Booking.Id, ct);
        return await printer.PrintOrProblemAsync(PrintTemplateCatalog.CheckupReport, checkup.Letterhead?.FacilityId, choice,
            token => HealthCheckupReportDocument.BuildAsync(checkup, lines, frame, token), ct);
    }
}
