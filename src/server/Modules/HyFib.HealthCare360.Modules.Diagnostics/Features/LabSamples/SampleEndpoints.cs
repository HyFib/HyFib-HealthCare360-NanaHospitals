using System.Linq.Expressions;
using HyFib.HealthCare360.Modules.Diagnostics.Domain;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Diagnostics.Features.LabSamples;

/// <summary>
/// /api/v1/lab/samples: the phlebotomy worklist, collection with label data, receipt by barcode scan, rejection and
/// recollection (LIS-02, LIS-03).
/// </summary>
internal static class SampleEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var samples = app.MapGroup("/api/v1/lab/samples").WithTags("Laboratory");
        samples.MapGet("/pending-collection", PendingCollection).RequireAnyPermission(DiagnosticsPermissions.LabSamplesCollect, DiagnosticsPermissions.LabOrdersRead);
        samples.MapGet("/by-barcode/{barcode}", ByBarcode)
            .RequireAnyPermission(DiagnosticsPermissions.LabSamplesReceive, DiagnosticsPermissions.LabResultsEnter, DiagnosticsPermissions.LabOrdersRead);
        samples.MapPost("/receive", Receive).RequirePermission(DiagnosticsPermissions.LabSamplesReceive).WithValidation<ReceiveSamplesRequest>();
        samples.MapPost("/{id:guid}/reject", Reject).RequirePermission(DiagnosticsPermissions.LabSamplesReceive).WithValidation<RejectSampleRequest>();
        samples.MapPost("/{id:guid}/recollect", Recollect).RequirePermission(DiagnosticsPermissions.LabSamplesReceive);

        var orders = app.MapGroup("/api/v1/lab/orders").WithTags("Laboratory");
        orders.MapPost("/{id:guid}/collect", Collect).RequirePermission(DiagnosticsPermissions.LabSamplesCollect).WithValidation<CollectSamplesRequest>();
        orders.MapGet("/{id:guid}/labels", Labels).RequireAnyPermission(DiagnosticsPermissions.LabSamplesCollect, DiagnosticsPermissions.LabSamplesReceive);
    }

    /// <summary>
    /// Tubes waiting to be drawn: STAT first, then oldest first. Recollections are marked. A patient whose chart the user may
    /// not open is shown as the bed board shows them (<see cref="WorkListPrivacy"/>): the UHID and the order number stay, so
    /// the phlebotomist still finds the patient and draws the right tubes.
    /// </summary>
    private static async Task<IResult> PendingCollection(
        [AsParameters] PageQuery query,
        LabSection? section,
        OrderPriority? priority,
        PatientClass? patientClass,
        HospitalDbContext db,
        DiagnosticsLookups lookups,
        WorkListPrivacy privacy,
        IFieldProtector protector,
        TubeNumbers tubeNumbers,
        TimeProvider time,
        CancellationToken ct)
    {
        var page = query.ToRequest();
        var tubes = db.Set<LabSample>().AsNoTracking().Where(s => s.Status == SampleStatus.Pending);
        if (section is not null)
        {
            tubes = tubes.Where(s => s.Section == section);
        }

        if (priority is not null)
        {
            tubes = tubes.Where(s => s.Priority == priority);
        }

        if (patientClass is not null)
        {
            tubes = tubes.Where(s => db.Set<LabOrder>().Any(o => o.Id == s.LabOrderId && o.PatientClass == patientClass));
        }

        if (page.SearchTerm is { } term)
        {
            tubes = tubes.Where(SearchFilter(term, await tubeNumbers.MatchingAsync(term, ct), db, protector));
        }

        var paged = await tubes.OrderByUrgency(s => s.Priority).ThenBy(s => s.CreatedAt)
            .Select(s => new { s.Id, s.Barcode, s.LabOrderId, s.PatientId, s.Priority, s.Container, s.SpecimenType, s.Section, s.RecollectionOfSampleId })
            .ToPagedResultAsync(page, ct);

        var orderIds = paged.Items.Select(s => s.LabOrderId).Distinct().ToList();
        var tubeIds = paged.Items.Select(s => s.Id).ToList();
        var orders = await db.Set<LabOrder>().AsNoTracking().Where(o => orderIds.Contains(o.Id))
            .Select(o => new { o.Id, o.AccessionNumber, o.PatientClass, o.OrderedAt }).ToDictionaryAsync(o => o.Id, ct);
        var items = await (
                from i in db.Set<LabOrderItem>().AsNoTracking()
                join t in db.Set<LabTest>() on i.LabTestId equals t.Id
                where i.SampleId != null && tubeIds.Contains(i.SampleId.Value) && i.Status != LabOrderItemStatus.Cancelled
                select new { SampleId = i.SampleId!.Value, i.TestName, t.Preparation })
            .ToListAsync(ct);
        var patients = await lookups.PatientsAsync(paged.Items.Select(s => s.PatientId).Distinct().ToList(), ct);
        var withheld = await privacy.WithheldAsync(paged.Items.Select(s => s.PatientId), ct);
        await privacy.ListedAsync("lab.collection.searched", "the tubes to draw", page.SearchTerm, new { section, priority, patientClass }, page.Page,
            paged.TotalCount, paged.Items.Select(s => s.PatientId), ct);
        var today = DiagnosticsTime.Today(time);

        return TypedResults.Ok(paged.Map(s =>
        {
            var patient = patients.GetValueOrDefault(s.PatientId);
            var order = orders.GetValueOrDefault(s.LabOrderId);
            var tests = items.Where(i => i.SampleId == s.Id).ToList();
            return new PendingCollectionItem(
                s.Id, s.Barcode, s.LabOrderId, order?.AccessionNumber ?? string.Empty, s.PatientId, patient?.Uhid ?? string.Empty,
                withheld.Name(s.PatientId, patient?.FullName ?? string.Empty), patient?.Gender ?? Gender.Unknown, patient?.AgeOn(today),
                order?.PatientClass ?? PatientClass.OutPatient, s.Priority, s.Container, s.SpecimenType, s.Section, tests.Select(t => t.TestName).ToList(),
                tests.Select(t => t.Preparation).OfType<string>().Distinct().ToList(), order?.OrderedAt ?? default, s.RecollectionOfSampleId is not null)
            {
                IsRestricted = withheld.IsRestricted(s.PatientId),
                IsConfidential = withheld.IsConfidential(s.PatientId),
            };
        }));
    }

    /// <summary>
    /// The tubes waiting to be drawn that <paramref name="term"/> finds: by tube number (<paramref name="byNumber"/>, from
    /// <see cref="TubeNumbers"/>), by the patient's name or number, or by the order number. A tube number whose check digit
    /// does not match finds no tube; a patient's name or number still does. One condition on the tube, translated in the
    /// list's own query.
    /// </summary>
    internal static Expression<Func<LabSample, bool>> SearchFilter(
        string term, Expression<Func<LabSample, bool>> byNumber, HospitalDbContext db, IFieldProtector protector)
    {
        var code = term.ToUpperInvariant();
        var matching = db.Set<Patient>().Search(term, protector).Select(p => p.Id);
        return TubeNumbers.Or(byNumber, s => matching.Contains(s.PatientId) || db.Set<LabOrder>().Any(o => o.Id == s.LabOrderId && o.AccessionNumber == code));
    }

    private static async Task<IResult> Collect(Guid id, CollectSamplesRequest request, SampleService samples, CancellationToken ct) =>
        (await samples.CollectAsync(id, request, ct)).ToOk();

    private static async Task<IResult> Labels(Guid id, Guid? sampleId, SampleService samples, CancellationToken ct) =>
        (await samples.LabelsAsync(id, sampleId, ct)).ToOk();

    private static async Task<IResult> Receive(ReceiveSamplesRequest request, SampleService samples, CancellationToken ct) =>
        TypedResults.Ok(await samples.ReceiveAsync(request.Barcodes, ct));

    private static async Task<IResult> Reject(Guid id, RejectSampleRequest request, SampleService samples, CancellationToken ct) =>
        (await samples.RejectAsync(id, request, ct)).ToOk();

    private static async Task<IResult> Recollect(Guid id, SampleService samples, CancellationToken ct) =>
        (await samples.RecollectAsync(id, ct)).ToOk();

    /// <summary>
    /// A tube found by its barcode, as the receiving desk's list and the bench show it: a patient whose chart the user may
    /// not open is shown as the bed board shows them (<see cref="WorkListPrivacy"/>), the UHID and the tube's tests kept.
    /// </summary>
    private static async Task<IResult> ByBarcode(string barcode, SampleService samples, WorkListPrivacy privacy, CancellationToken ct)
    {
        var found = await samples.FindByBarcodeAsync(barcode, ct);
        if (found.IsFailure)
        {
            return found.Error!.ToProblem();
        }

        var tube = found.Value;
        var withheld = await privacy.WithheldAsync(new[] { tube.PatientId }, ct);
        return TypedResults.Ok(tube with
        {
            PatientName = withheld.Name(tube.PatientId, tube.PatientName),
            IsRestricted = withheld.IsRestricted(tube.PatientId),
            IsConfidential = withheld.IsConfidential(tube.PatientId),
        });
    }
}
