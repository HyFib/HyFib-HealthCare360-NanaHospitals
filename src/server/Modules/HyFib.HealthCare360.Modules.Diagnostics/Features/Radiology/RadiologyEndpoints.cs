using HyFib.HealthCare360.Modules.Diagnostics.Domain;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Imaging;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Diagnostics.Features.Radiology;

/// <summary>
/// /api/v1/radiology: study lists, scheduling and the technologist workflow (IMG-01), the DICOM modality worklist, PACS
/// linking, the images and the viewer (IMG-02), TAT and reject analysis (IMG-04), and AI triage findings (IMG-05).
/// </summary>
internal static class RadiologyEndpoints
{
    /// <summary>Who may open imaging studies (and resolve a report id to its study).</summary>
    internal static readonly string[] StudyReaders =
        [DiagnosticsPermissions.RadiologyRead, DiagnosticsPermissions.RadiologyWorklist, DiagnosticsPermissions.RadiologyReportsWrite];

    public static void Map(IEndpointRouteBuilder app)
    {
        var readers = StudyReaders;
        RadiologyImageEndpoints.Map(app);

        var studies = app.MapGroup("/api/v1/radiology/studies").WithTags("Radiology");
        studies.MapGet("/", List).RequireAnyPermission(readers);
        studies.MapGet("/{id:guid}", Get).RequireAnyPermission(readers);

        // Each change answers with the study as its page shows it, so it is made only for a user who may open the study.
        studies.MapPost("/{id:guid}/schedule", (Guid id, ScheduleStudyRequest r, ImagingService s, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct) =>
                ChangeAsync(id, db, guard, () => s.ScheduleAsync(id, r, ct), ct))
            .RequirePermission(DiagnosticsPermissions.RadiologyWorklist).WithValidation<ScheduleStudyRequest>();
        studies.MapPost("/{id:guid}/arrive", (Guid id, ImagingService s, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct) =>
                ChangeAsync(id, db, guard, () => s.ArriveAsync(id, ct), ct))
            .RequirePermission(DiagnosticsPermissions.RadiologyWorklist);
        studies.MapPost("/{id:guid}/start", (Guid id, ImagingService s, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct) =>
                ChangeAsync(id, db, guard, () => s.StartAsync(id, ct), ct))
            .RequirePermission(DiagnosticsPermissions.RadiologyWorklist);
        studies.MapPost("/{id:guid}/acquire", (Guid id, AcquireStudyRequest r, ImagingService s, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct) =>
                ChangeAsync(id, db, guard, () => s.AcquireAsync(id, r, ct), ct))
            .RequirePermission(DiagnosticsPermissions.RadiologyWorklist).WithValidation<AcquireStudyRequest>();
        studies.MapPost("/{id:guid}/repeats", (Guid id, RecordRepeatRequest r, ImagingService s, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct) =>
                ChangeAsync(id, db, guard, () => s.RecordRepeatAsync(id, r, ct), ct))
            .RequirePermission(DiagnosticsPermissions.RadiologyWorklist).WithValidation<RecordRepeatRequest>();
        studies.MapPost("/{id:guid}/cancel", (Guid id, CancelStudyRequest r, ImagingService s, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct) =>
                ChangeAsync(id, db, guard, () => s.CancelAsync(id, r.Reason, ct), ct))
            .RequirePermission(DiagnosticsPermissions.RadiologyWorklist).WithValidation<CancelStudyRequest>();
        studies.MapPost("/{id:guid}/reconcile", (Guid id, ImagingService s, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct) =>
                ChangeAsync(id, db, guard, () => s.ReconcileAsync(id, ct), ct))
            .RequirePermission(DiagnosticsPermissions.RadiologyWorklist);
        studies.MapGet("/{id:guid}/ai-findings", AiFindings)
            .RequireAnyPermission(DiagnosticsPermissions.RadiologyReportsWrite, DiagnosticsPermissions.RadiologyReportsVerify);
        // The AI engine posts its finding for every study it reads, a restricted record's too: it triages the reporting worklist
        // and raises the urgent alert, so a VIP's study is not left without them. The answer is the finding it posted, and the
        // engine holds the images already; its account needs no restricted-read, which would open every chart to a machine.
        studies.MapPost("/{id:guid}/ai-findings", async (Guid id, SubmitAiFindingRequest r, ImagingService s, CancellationToken ct) =>
                (await s.SubmitAiFindingAsync(id, r, ct)).ToCreated(f => $"/api/v1/radiology/studies/{id}/ai-findings"))
            .RequirePermission(DiagnosticsPermissions.RadiologyWorklist).WithValidation<SubmitAiFindingRequest>();

        var radiology = app.MapGroup("/api/v1/radiology").WithTags("Radiology");
        radiology.MapGet("/reports/{reportId:guid}", ReportById).RequireAnyPermission(readers);
        radiology.MapGet("/worklist/mwl", ModalityWorklist).RequirePermission(DiagnosticsPermissions.RadiologyWorklist);
        radiology.MapGet("/reporting-worklist", ReportingWorklist)
            .RequireAnyPermission(DiagnosticsPermissions.RadiologyReportsWrite, DiagnosticsPermissions.RadiologyReportsVerify);
        radiology.MapPost("/pacs/reconcile", async (ImagingService s, CancellationToken ct) => (await s.ReconcileRecentAsync(ct)).ToOk())
            .RequirePermission(DiagnosticsPermissions.RadiologyWorklist);
        radiology.MapPost("/ai-findings/{findingId:guid}/review", ReviewAiFinding)
            .RequireAnyPermission(DiagnosticsPermissions.RadiologyReportsWrite, DiagnosticsPermissions.RadiologyReportsVerify)
            .WithValidation<ReviewAiFindingRequest>();
        radiology.MapGet("/tat", async (DateOnly? from, DateOnly? to, Modality? modality, ImagingService s, CancellationToken ct) =>
                TypedResults.Ok(await s.TatAsync(from, to, modality, ct)))
            .RequireAnyPermission(DiagnosticsPermissions.RadiologyRead, DiagnosticsPermissions.RadiologyReportsVerify);
    }

    private static async Task<IResult> List(
        [AsParameters] PageQuery query,
        DateOnly? from,
        DateOnly? to,
        ImagingStudyStatus? status,
        Modality? modality,
        Guid? patientId,
        HospitalDbContext db,
        DiagnosticsLookups lookups,
        WorkListPrivacy privacy,
        MergedRecords merged,
        IFieldProtector protector,
        TimeProvider time,
        CancellationToken ct)
    {
        var page = query.ToRequest();
        var studies = db.Set<ImagingStudy>().AsNoTracking();

        // A patient's studies include those of the records merged into the patient, kept under the UHID they were made for.
        if (patientId is { } pid)
        {
            var records = await merged.ShownWithAsync(pid, ct);
            studies = studies.Where(s => records.Contains(s.PatientId));
        }

        if (patientId is null || from is not null || to is not null)
        {
            var (start, end) = DiagnosticsTime.Range(from, to, time);
            studies = studies.Where(s => (s.OrderedAt >= start && s.OrderedAt < end) || (s.ScheduledAt >= start && s.ScheduledAt < end));
        }

        if (status is not null)
        {
            studies = studies.Where(s => s.Status == status);
        }

        if (modality is not null)
        {
            studies = studies.Where(s => s.Modality == modality);
        }

        if (page.SearchTerm is { } term)
        {
            var accession = term.ToUpperInvariant();
            var matching = db.Set<Patient>().Search(term, protector).Select(p => p.Id);
            studies = studies.Where(s => s.AccessionNumber == accession || matching.Contains(s.PatientId));
        }

        var paged = await studies.OrderByUrgency(s => s.Priority).ThenBy(s => s.ScheduledAt ?? s.OrderedAt).ToPagedResultAsync(page, ct);
        await privacy.ListedAsync("radiology.studies.searched", "imaging studies", page.SearchTerm, new { from, to, status, modality, patientId },
            page.Page, paged.TotalCount, paged.Items.Select(s => s.PatientId), ct);
        return TypedResults.Ok(await ToListItemsAsync(paged, db, lookups, privacy, time, ct));
    }

    /// <summary>Studies waiting for a radiologist: urgent AI triage and STAT first, then the oldest acquisitions.</summary>
    private static async Task<IResult> ReportingWorklist(
        [AsParameters] PageQuery query, Modality? modality, HospitalDbContext db, DiagnosticsLookups lookups, WorkListPrivacy privacy, TimeProvider time,
        CancellationToken ct)
    {
        var page = query.ToRequest();
        var studies = db.Set<ImagingStudy>().AsNoTracking()
            .Where(s => s.Status == ImagingStudyStatus.Acquired || s.Status == ImagingStudyStatus.Reported);
        if (modality is not null)
        {
            studies = studies.Where(s => s.Modality == modality);
        }

        var paged = await studies
            .OrderByDescending(s => db.Set<ImagingAiFinding>().Any(f => f.ImagingStudyId == s.Id && f.IsUrgent && f.Status == AiFindingStatus.Preliminary))
            .ThenByUrgency(s => s.Priority)
            .ThenBy(s => s.AcquiredAt)
            .ToPagedResultAsync(page, ct);
        await privacy.ListedAsync("radiology.reporting_worklist.searched", "the radiology reporting worklist", page.SearchTerm, new { modality },
            page.Page, paged.TotalCount, paged.Items.Select(s => s.PatientId), ct);
        return TypedResults.Ok(await ToListItemsAsync(paged, db, lookups, privacy, time, ct));
    }

    /// <summary>
    /// The study of a radiology report (the doctor's worklist carries report ids; the screens route by study id). Only
    /// ids and the status are returned, so there is no PHI audit here; opening the study audits as usual.
    /// </summary>
    private static async Task<IResult> ReportById(Guid reportId, HospitalDbContext db, CancellationToken ct)
    {
        var found = await ReportStudyLookup.Radiology(db.Set<RadiologyReport>().AsNoTracking(), db.Set<ImagingStudy>().AsNoTracking(), reportId)
            .FirstOrDefaultAsync(ct);
        return found is null ? Error.NotFound("Radiology report", reportId).ToProblem() : TypedResults.Ok(found);
    }

    /// <summary>
    /// A change to an imaging study or its report, made and answered only for a user who may open the patient's record
    /// (EHR-07), as the study and its report open: the answer is the study or the report as their pages show them, and
    /// writing into a restricted record reveals it. The change itself is recorded by the data audit.
    /// </summary>
    internal static async Task<IResult> ChangeAsync<T>(
        Guid studyId, HospitalDbContext db, PatientAccessGuard guard, Func<Task<Result<T>>> change, CancellationToken ct)
    {
        var patientId = await db.Set<ImagingStudy>().AsNoTracking().Where(s => s.Id == studyId).Select(s => (Guid?)s.PatientId).FirstOrDefaultAsync(ct);
        if (patientId is null)
        {
            return Error.NotFound(nameof(ImagingStudy), studyId).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(patientId.Value, ct);
        return access.IsFailure ? access.Error!.ToProblem() : (await change()).ToOk();
    }

    /// <summary>
    /// The AI engine's findings on a study (IMG-05): what it found, how sure it was, whether it is urgent, and who reviewed
    /// it with their note. They are the patient's clinical record, so they open as the study does: only for a user who may
    /// open the patient's record (EHR-07), and every look is audited as a look at the record.
    /// </summary>
    private static async Task<IResult> AiFindings(
        Guid id, ImagingService service, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var study = await db.Set<ImagingStudy>().AsNoTracking().Where(s => s.Id == id).Select(s => new { s.PatientId, s.AccessionNumber }).FirstOrDefaultAsync(ct);
        if (study is null)
        {
            return Error.NotFound(nameof(ImagingStudy), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(study.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        var findings = await service.AiFindingsAsync(id, ct);
        await audit.PatientRecordAccessedAsync(study.PatientId, $"Viewed the AI findings of imaging study {study.AccessionNumber}", ct);
        return TypedResults.Ok(findings);
    }

    /// <summary>A radiologist's review of an AI finding, made only for a user who may open the study's patient's record.</summary>
    private static async Task<IResult> ReviewAiFinding(
        Guid findingId, ReviewAiFindingRequest request, ImagingService service, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct)
    {
        var studyId = await db.Set<ImagingAiFinding>().AsNoTracking().Where(f => f.Id == findingId).Select(f => (Guid?)f.ImagingStudyId).FirstOrDefaultAsync(ct);
        return studyId is null
            ? Error.NotFound(nameof(ImagingAiFinding), findingId).ToProblem()
            : await ChangeAsync(studyId.Value, db, guard, () => service.ReviewAiFindingAsync(findingId, request, ct), ct);
    }

    private static async Task<IResult> Get(Guid id, ImagingService service, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var detail = await service.DetailAsync(id, ct);
        if (detail is null)
        {
            return Error.NotFound(nameof(ImagingStudy), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(detail.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        await audit.PatientRecordAccessedAsync(detail.PatientId, $"Viewed imaging study {detail.AccessionNumber}", ct);
        return TypedResults.Ok(detail);
    }

    /// <summary>
    /// The facility's DICOM modality worklist for one day as JSON, as the worklist server offers it to modalities (for
    /// checking what a modality should see), with each patient's age as the lists show it. The modalities get the patients'
    /// names and dates of birth, which go into the images; a person who may not open a patient's chart sees the patient as
    /// the bed board shows them (<see cref="WorkListPrivacy"/>): "Restricted patient", no date of birth, the age, the UHID,
    /// the accession number and the procedure kept. The list is recorded as PHI access.
    /// </summary>
    private static async Task<IResult> ModalityWorklist(
        DateOnly? date, string? station, Modality? modality, IModalityWorklistSource source, HospitalDbContext db, DiagnosticsLookups lookups,
        WorkListPrivacy privacy, ICurrentUser user, TimeProvider time, CancellationToken ct)
    {
        if (user.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.").ToProblem();
        }

        if (station is { Length: > DicomConventions.MaxShortStringLength })
        {
            return Error.Field("station", "An AE title has at most 16 characters.").ToProblem();
        }

        var day = date ?? DiagnosticsTime.Today(time);
        string[] codes = modality is { } m ? [DicomConventions.ModalityCode(m)] : [];
        var items = await source.FindAsync(new ModalityWorklistQuery(facilityId, day, day, codes, station), ct);
        var studyIds = items.Select(i => i.StudyId).ToList();
        var patientOf = await db.Set<ImagingStudy>().AsNoTracking().Where(s => studyIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.PatientId, ct);
        var patients = await lookups.PatientsAsync([.. patientOf.Values.Distinct()], ct);
        var withheld = await privacy.WithheldAsync(patientOf.Values, ct);
        await privacy.ListedAsync("radiology.modality_worklist.searched", "the modality worklist", null, new { date = day, station, modality }, null,
            items.Count, patientOf.Values, ct);
        var today = DiagnosticsTime.Today(time);
        return TypedResults.Ok(items
            .Select(i =>
            {
                var patientId = patientOf.GetValueOrDefault(i.StudyId);
                return ModalityWorklistCheckItem.From(i, patients.GetValueOrDefault(patientId)?.AgeOn(today), withheld.IsRestricted(patientId));
            })
            .ToList());
    }

    /// <summary>
    /// The page's studies as the lists show them; a patient whose chart the user may not open is shown as the bed board shows
    /// them (<see cref="WorkListPrivacy"/>): the UHID, the age and sex, the accession number and the study stay.
    /// </summary>
    private static async Task<PagedResult<ImagingStudyListItem>> ToListItemsAsync(
        PagedResult<ImagingStudy> paged, HospitalDbContext db, DiagnosticsLookups lookups, WorkListPrivacy privacy, TimeProvider time, CancellationToken ct)
    {
        var ids = paged.Items.Select(s => s.Id).ToList();
        var patients = await lookups.PatientsAsync(paged.Items.Select(s => s.PatientId).Distinct().ToList(), ct);
        var withheld = await privacy.WithheldAsync(paged.Items.Select(s => s.PatientId), ct);
        var reports = await db.Set<RadiologyReport>().AsNoTracking().Where(r => ids.Contains(r.ImagingStudyId))
            .Select(r => new { r.ImagingStudyId, r.Status, r.IsCriticalFinding }).ToDictionaryAsync(r => r.ImagingStudyId, ct);
        var urgent = await db.Set<ImagingAiFinding>().AsNoTracking()
            .Where(f => ids.Contains(f.ImagingStudyId) && f.IsUrgent && f.Status == AiFindingStatus.Preliminary)
            .Select(f => f.ImagingStudyId).Distinct().ToListAsync(ct);
        var today = DiagnosticsTime.Today(time);

        return paged.Map(s =>
        {
            var patient = patients.GetValueOrDefault(s.PatientId);
            var report = reports.GetValueOrDefault(s.Id);
            return new ImagingStudyListItem(
                s.Id, s.AccessionNumber, s.PatientId, patient?.Uhid ?? string.Empty, withheld.Name(s.PatientId, patient?.FullName ?? string.Empty),
                patient?.Gender ?? Gender.Unknown, patient?.AgeOn(today), s.PatientClass, s.StudyName, s.Modality, s.BodyPart, s.Priority, s.Status,
                s.OrderedAt, s.ScheduledAt, s.Room, urgent.Contains(s.Id), report?.Status, report?.IsCriticalFinding ?? false)
            {
                IsRestricted = withheld.IsRestricted(s.PatientId),
                IsConfidential = withheld.IsConfidential(s.PatientId),
            };
        });
    }
}
