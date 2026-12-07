using HyFib.HealthCare360.Modules.Diagnostics.Documents;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Diagnostics.Features.LabReports;

/// <summary>/api/v1/lab/reports: report lists, the printable report with QR verification, release and amendment (LIS-02, LIS-07).</summary>
internal static class LabReportEndpoints
{
    private static readonly string[] DepartmentPermissions = [DiagnosticsPermissions.LabResultsEnter, DiagnosticsPermissions.LabResultsVerify];

    public static void Map(IEndpointRouteBuilder app)
    {
        var reports = app.MapGroup("/api/v1/lab/reports").WithTags("Laboratory");
        reports.MapGet("/", List).RequirePermission(DiagnosticsPermissions.LabOrdersRead);
        reports.MapGet("/{id:guid}", Get).RequirePermission(DiagnosticsPermissions.LabOrdersRead);
        reports.MapGet("/{id:guid}/document", Document).RequirePermission(DiagnosticsPermissions.LabOrdersRead);
        reports.MapGet("/{id:guid}/pdf", Pdf).RequirePermission(DiagnosticsPermissions.LabOrdersRead);
        reports.MapPost("/{id:guid}/release", Release).RequirePermission(DiagnosticsPermissions.LabResultsVerify);
        reports.MapPost("/{id:guid}/amend", Amend).RequirePermission(DiagnosticsPermissions.LabResultsVerify).WithValidation<AmendReportRequest>();
    }

    private static async Task<IResult> List(
        [AsParameters] PageQuery query,
        LabReportStatus? status,
        DateOnly? from,
        DateOnly? to,
        HospitalDbContext db,
        DiagnosticsLookups lookups,
        WorkListPrivacy privacy,
        IFieldProtector protector,
        TimeProvider time,
        CancellationToken ct)
    {
        var page = query.ToRequest();
        var (start, end) = DiagnosticsTime.Range(from, to, time);
        var rows =
            from r in db.Set<LabReport>().AsNoTracking()
            join o in db.Set<LabOrder>() on r.LabOrderId equals o.Id
            where o.OrderedAt >= start && o.OrderedAt < end
            select new { r.Id, r.ReportNumber, r.LabOrderId, r.PatientId, r.Status, r.IsPartial, r.Revision, o.OrderedAt, r.ReleasedAt };
        if (status is not null)
        {
            rows = rows.Where(r => r.Status == status);
        }

        if (page.SearchTerm is { } term)
        {
            var number = term.ToUpperInvariant();
            var matching = db.Set<Patient>().Search(term, protector).Select(p => p.Id);
            rows = rows.Where(r => r.ReportNumber == number || matching.Contains(r.PatientId));
        }

        var paged = await rows.OrderByDescending(r => r.OrderedAt).ToPagedResultAsync(page, ct);
        var patients = await lookups.PatientsAsync(paged.Items.Select(r => r.PatientId).Distinct().ToList(), ct);

        // A patient whose chart the user may not open is shown as the bed board shows them (WorkListPrivacy).
        var withheld = await privacy.WithheldAsync(paged.Items.Select(r => r.PatientId), ct);
        await privacy.ListedAsync("lab.reports.searched", "lab reports", page.SearchTerm, new { status, from, to }, page.Page, paged.TotalCount,
            paged.Items.Select(r => r.PatientId), ct);
        return TypedResults.Ok(paged.Map(r => new LabReportListItem(
            r.Id, r.ReportNumber, r.LabOrderId, r.PatientId, patients.GetValueOrDefault(r.PatientId)?.Uhid ?? string.Empty,
            withheld.Name(r.PatientId, patients.GetValueOrDefault(r.PatientId)?.FullName ?? string.Empty), r.Status, r.IsPartial, r.Revision, r.OrderedAt,
            r.ReleasedAt)
        {
            IsRestricted = withheld.IsRestricted(r.PatientId),
            IsConfidential = withheld.IsConfidential(r.PatientId),
        }));
    }

    /// <summary>The report's content. Clinicians with read-only access see released tests only.</summary>
    private static async Task<IResult> Get(
        Guid id, LabReportBuilder builder, PatientAccessGuard guard, IAuditLogger audit, ICurrentUser user, IPermissionService permissions, CancellationToken ct)
    {
        var (view, _, problem) = await OpenAsync(id, n => $"Viewed lab report {n}", builder, guard, audit, user, permissions, ct);
        return problem ?? TypedResults.Ok(view);
    }

    /// <summary>The A4 report as the staff app prints it: the same document as the PDF and the patient's copy.</summary>
    private static async Task<IResult> Document(
        Guid id, [AsParameters] DocumentChoice choice, LabReportBuilder builder, ReportDocumentFrame frame, DocumentPrinter printer, PatientAccessGuard guard,
        IAuditLogger audit, ICurrentUser user, IPermissionService permissions, CancellationToken ct)
    {
        var (view, releasedOnly, problem) = await OpenAsync(id, n => $"Printed lab report {n}", builder, guard, audit, user, permissions, ct);
        return problem ?? (await printer.PrintOrProblemAsync(PrintTemplateCatalog.LabReport, view!.Letterhead.FacilityId, choice,
            token => LabReportDocument.BuildAsync(view, releasedOnly, frame, DocumentText.English, token), ct)).ToDocumentResult();
    }

    private static async Task<IResult> Pdf(
        Guid id, [AsParameters] DocumentChoice choice, LabReportBuilder builder, ReportDocumentFrame frame, DocumentPrinter printer, IPdfRenderer renderer,
        PatientAccessGuard guard, IAuditLogger audit, ICurrentUser user, IPermissionService permissions, CancellationToken ct)
    {
        var (view, releasedOnly, problem) = await OpenAsync(id, n => $"Downloaded lab report {n} as a PDF", builder, guard, audit, user, permissions, ct);
        return problem ?? await (await printer.PrintOrProblemAsync(PrintTemplateCatalog.LabReport, view!.Letterhead.FacilityId, choice,
            token => LabReportDocument.BuildAsync(view, releasedOnly, frame, DocumentText.English, token), ct)).ToPdfResultAsync(renderer, ct);
    }

    // Every way of opening a report applies the same rules: released content only for read-only users, the restricted
    // record guard, and an entry in the PHI access audit saying what was done with it.
    private static async Task<(LabReportView? View, bool ReleasedOnly, IResult? Problem)> OpenAsync(
        Guid id, Func<string, string> action, LabReportBuilder builder, PatientAccessGuard guard, IAuditLogger audit, ICurrentUser user,
        IPermissionService permissions, CancellationToken ct)
    {
        var releasedOnly = await ReportAccess.ReleasedOnlyAsync(user, permissions, DepartmentPermissions, ct);
        var view = await builder.BuildAsync(id, releasedOnly, ct);
        if (view is null)
        {
            return (null, releasedOnly, Error.NotFound(nameof(LabReport), id).ToProblem());
        }

        var access = await guard.EnsureCanOpenAsync(view.Patient.Id, ct);
        if (access.IsFailure)
        {
            return (null, releasedOnly, access.Error!.ToProblem());
        }

        await audit.PatientRecordAccessedAsync(view.Patient.Id, action(view.ReportNumber), ct);
        return (view, releasedOnly, null);
    }

    // Releasing or amending a report works on the patient's record and sends it to them: a user who may not open the record
    // (restricted) is refused as opening the report refuses them (EHR-07).
    private static async Task<IResult> Release(Guid id, LabReportService reports, PatientAccessGuard guard, CancellationToken ct) =>
        await RefusedAsync(reports, guard, id, ct) is { } refused
            ? refused
            : (await reports.ReleaseAsync(id, ct)).ToOk();

    /// <summary>
    /// 204 when the correction is made; 202 with the request when it waits for another pathologist's approval (the lab
    /// requires a separate verifier).
    /// </summary>
    private static async Task<IResult> Amend(Guid id, AmendReportRequest request, LabReportService reports, PatientAccessGuard guard, CancellationToken ct) =>
        await RefusedAsync(reports, guard, id, ct) is { } refused
            ? refused
            : (await reports.AmendAsync(id, request, ct)).ToHttpResult(outcome => outcome.Approval is { } approval
                ? TypedResults.Accepted($"/api/v1/approvals/{approval.Id}", approval)
                : TypedResults.NoContent());

    /// <summary>The refusal for a report of a patient whose record the user may not open; null when they may, or there is no such report.</summary>
    private static async Task<IResult?> RefusedAsync(LabReportService reports, PatientAccessGuard guard, Guid reportId, CancellationToken ct)
    {
        if (await reports.PatientOfAsync(reportId, ct) is not { } patientId)
        {
            return null;
        }

        var access = await guard.EnsureCanOpenAsync(patientId, ct);
        return access.IsFailure ? access.Error!.ToProblem() : null;
    }
}
