using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;

/// <summary>/api/v1/inpatient/admissions — admit, list, view, edit, transfer, cancel, bed history, charges and consultant visits (ADT, WB-03/04).</summary>
internal static class AdmissionEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/inpatient/admissions").WithTags("Admissions");

        group.MapGet("/", List).RequireAnyPermission(InpatientPermissions.AdmittedReaders);
        group.MapGet("/{id:guid}", Get).RequireAnyPermission(InpatientPermissions.AdmittedReaders);
        group.MapPost("/", async (AdmitPatientRequest r, AdmissionService admissions, CancellationToken ct) =>
                (await admissions.AdmitAsync(r, ct)).ToCreated(a => $"/api/v1/inpatient/admissions/{a.Id}"))
            .RequirePermission(InpatientPermissions.Admit).WithValidation<AdmitPatientRequest>();
        // Saved at once (204); clearing or unlinking the medico-legal flag is asked for, and the answer is its request (202).
        group.MapPut("/{id:guid}", async (Guid id, UpdateAdmissionRequest r, AdmissionService admissions, CancellationToken ct) =>
                (await admissions.UpdateAsync(id, r, ct)).ToHttpResult(asked =>
                    asked is null ? TypedResults.NoContent() : TypedResults.Accepted($"/api/v1/approvals/{asked.Id}", asked)))
            .RequirePermission(InpatientPermissions.Admit).WithValidation<UpdateAdmissionRequest>();
        group.MapPost("/{id:guid}/transfer", async (Guid id, TransferPatientRequest r, TransferService transfers, CancellationToken ct) =>
                (await transfers.DirectAsync(id, r, ct)).ToNoContent())
            .RequirePermission(InpatientPermissions.Transfer).WithValidation<TransferPatientRequest>();
        group.MapPost("/{id:guid}/cancel", async (Guid id, CancelAdmissionRequest r, AdmissionService admissions, CancellationToken ct) =>
                (await admissions.CancelAsync(id, r, ct)).ToNoContent())
            .RequirePermission(InpatientPermissions.Admit).WithValidation<CancelAdmissionRequest>();

        group.MapPost("/{id:guid}/attendant-aadhaar/open", OpenAttendantAadhaar).RequirePermission(PlatformPermissions.AadhaarOpen)
            .WithValidation<OpenAadhaarRequest>().WithoutStoredResponse();

        group.MapGet("/{id:guid}/wristband", Wristband).RequirePermission(InpatientPermissions.AdmissionsRead);
        group.MapGet("/{id:guid}/bed-history", BedHistory).RequirePermission(InpatientPermissions.AdmissionsRead);
        group.MapGet("/{id:guid}/charges", Charges).RequirePermission(InpatientPermissions.AdmissionsRead);
        group.MapGet("/{id:guid}/consultant-visits", Visits)
            .RequireAnyPermission(InpatientPermissions.AdmissionsRead, InpatientPermissions.NursingChart);
        group.MapPost("/{id:guid}/consultant-visits", async (Guid id, RecordConsultantVisitRequest r, InpatientChargeService charges, CancellationToken ct) =>
                (await charges.RecordVisitAsync(id, r, ct)).ToCreated(v => $"/api/v1/inpatient/admissions/{id}/consultant-visits"))
            .RequirePermission(InpatientPermissions.NursingChart).WithValidation<RecordConsultantVisitRequest>();
        group.MapPost("/consultant-visits/{visitId:guid}/cancel", async (Guid visitId, CancelConsultantVisitRequest r, InpatientChargeService charges, CancellationToken ct) =>
                (await charges.CancelVisitAsync(visitId, r.Reason, ct)).ToNoContent())
            .RequirePermission(InpatientPermissions.NursingChart).WithValidation<CancelConsultantVisitRequest>();

        app.MapGet("/api/v1/patients/{patientId:guid}/admissions", ForPatient)
            .WithTags("Admissions")
            .RequirePermission(InpatientPermissions.AdmissionsRead);
    }

    /// <summary>
    /// The admissions, newest first. A restricted (VIP) patient the user may not open is named "Restricted patient", as on
    /// the bed board (<see cref="WardPrivacy"/>). The list names and ages patients: who listed or searched it, and whom it
    /// showed, is PHI access, as a visit list is.
    /// </summary>
    private static async Task<IResult> List(
        [AsParameters] PageQuery query,
        AdmissionStatus? status,
        bool? activeOnly,
        Guid? wardId,
        Guid? consultantId,
        DateOnly? from,
        DateOnly? to,
        HospitalDbContext db,
        IFieldProtector protector,
        PatientAccessGuard guard,
        IAuditLogger audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var page = query.ToRequest();
        var admissions = db.Set<Admission>().AsNoTracking();
        if (activeOnly == true)
        {
            admissions = admissions.Where(a => a.Status == AdmissionStatus.Admitted || a.Status == AdmissionStatus.DischargeInitiated);
        }

        if (status is not null)
        {
            admissions = admissions.Where(a => a.Status == status);
        }

        if (wardId is not null)
        {
            admissions = admissions.Where(a => a.WardId == wardId);
        }

        if (consultantId is not null)
        {
            admissions = admissions.Where(a => a.ConsultantPractitionerId == consultantId);
        }

        if (from is { } fromDate)
        {
            var start = IndiaClock.StartOfDayUtc(fromDate);
            admissions = admissions.Where(a => a.AdmittedAt >= start);
        }

        if (to is { } toDate)
        {
            var end = IndiaClock.StartOfDayUtc(toDate.AddDays(1));
            admissions = admissions.Where(a => a.AdmittedAt < end);
        }

        if (page.SearchTerm is { } term)
        {
            var matching = db.Set<Patient>().Search(term, protector).Select(p => p.Id);
            var number = term.ToUpperInvariant();
            var attendant = protector.AadhaarIndexOf(term);
            admissions = admissions.Where(a => matching.Contains(a.PatientId) || a.AdmissionNumber == number
                                               || (attendant != null && a.AttendantAadhaarIndex == attendant));
        }

        var now = time.GetUtcNow();
        var today = time.Today();
        var result = await (
                from a in admissions
                join p in db.Set<Patient>() on a.PatientId equals p.Id
                join w in db.Set<Ward>() on a.WardId equals w.Id into wards
                from w in wards.DefaultIfEmpty()
                join b in db.Set<Bed>() on a.BedId equals b.Id into beds
                from b in beds.DefaultIfEmpty()
                join pr in db.Set<Practitioner>() on a.ConsultantPractitionerId equals pr.Id into consultants
                from pr in consultants.DefaultIfEmpty()
                orderby a.AdmittedAt descending
                select new
                {
                    a.Id,
                    a.AdmissionNumber,
                    a.PatientId,
                    p.Uhid,
                    p.FullName,
                    p.Gender,
                    p.DateOfBirth,
                    a.Status,
                    a.Type,
                    a.AdmittedAt,
                    a.DischargedAt,
                    a.WardId,
                    WardName = w != null ? w.Name : null,
                    a.BedId,
                    BedLabel = b != null ? b.Label : null,
                    a.ConsultantPractitionerId,
                    ConsultantName = pr != null ? pr.DisplayName : null,
                    a.PayerType,
                    a.IsMlc,
                })
            .ToPagedResultAsync(page, ct);

        var patients = result.Items.Select(a => a.PatientId).Distinct().ToList();
        var withheld = await guard.WithheldChartsAsync(patients, ct);
        await audit.WriteAsync(WardPrivacy.Viewed("inpatient.admissions.searched",
            page.SearchTerm is null ? "Listed admissions" : $"Searched admissions for \"{AadhaarCustody.AuditedTerm(page.SearchTerm)}\"", "Ward", wardId, patients, withheld), ct);
        return TypedResults.Ok(result.Map(a => new AdmissionListItem(
            a.Id, a.AdmissionNumber, a.PatientId, a.Uhid, WardPrivacy.SearchName(a.FullName, withheld, a.PatientId), a.Gender,
            a.DateOfBirth is { } dob ? Age.Format(dob, today) : null, a.Status, a.Type, a.AdmittedAt, a.DischargedAt, a.WardId, a.WardName, a.BedId, a.BedLabel,
            a.ConsultantPractitionerId, a.ConsultantName, LengthOfStay.Days(a.AdmittedAt, a.DischargedAt ?? now), a.PayerType, a.IsMlc)));
    }

    private static async Task<IResult> Get(
        Guid id, HospitalDbContext db, PatientAccessGuard guard, MlcApprovals mlc, DischargeService discharges, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var a = await db.Set<Admission>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null)
        {
            return Error.NotFound(nameof(Admission), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(a.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        var patient = await db.Set<Patient>().AsNoTracking()
            .Where(p => p.Id == a.PatientId)
            .Select(p => new { p.Uhid, p.FullName, p.Gender, p.DateOfBirth })
            .FirstAsync(ct);
        var practitionerIds = new[] { a.AdmittingPractitionerId, a.ConsultantPractitionerId }.Where(x => x != null).Select(x => x!.Value).ToList();
        var practitioners = await db.Set<Practitioner>().AsNoTracking()
            .Where(p => practitionerIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        var visitNumber = await db.Set<Visit>().Where(v => v.Id == a.VisitId).Select(v => v.VisitNumber).FirstOrDefaultAsync(ct);
        var departmentName = a.DepartmentId is { } departmentId
            ? await db.Set<Department>().Where(d => d.Id == departmentId).Select(d => d.Name).FirstOrDefaultAsync(ct)
            : null;
        var wardName = a.WardId is { } wardId ? await db.Set<Ward>().Where(w => w.Id == wardId).Select(w => w.Name).FirstOrDefaultAsync(ct) : null;
        var bedLabel = a.BedId is { } bedId ? await db.Set<Bed>().Where(b => b.Id == bedId).Select(b => b.Label).FirstOrDefaultAsync(ct) : null;

        await audit.PatientRecordAccessedAsync(a.PatientId, $"Viewed admission {a.AdmissionNumber}", ct);
        var now = time.GetUtcNow();
        return TypedResults.Ok(new AdmissionDetail(
            a.Id, a.AdmissionNumber, a.PatientId, patient.Uhid, patient.FullName, patient.Gender,
            patient.DateOfBirth is { } dob ? Age.Format(dob, time.Today()) : null, a.VisitId, visitNumber, a.SourceVisitId, a.Type, a.Source, a.Status,
            a.AdmittedAt, a.AdmittingPractitionerId, Name(practitioners, a.AdmittingPractitionerId), a.ConsultantPractitionerId,
            Name(practitioners, a.ConsultantPractitionerId), a.DepartmentId, departmentName, a.WardId, wardName, a.BedId, bedLabel, a.ProvisionalDiagnosis,
            a.ReferredBy, a.PayerType, a.PayerId, a.PolicyNumberMasked, a.IsMlc, a.MlcNumber, a.ExpectedDischargeDate, a.AttendantName, a.AttendantRelation,
            a.AttendantPhone, a.Notes, LengthOfStay.Days(a.AdmittedAt, a.DischargedAt ?? now), a.DischargeInitiatedAt, a.DischargeType, a.DischargedAt,
            a.DischargeNotes, a.CancelledAt, a.CancelReason, a.Version, await mlc.PendingAsync(a.Id, ct),
            a.IsActive ? await discharges.PendingAsync(a.Id, ct) : null, a.IsActive ? null : await discharges.DeclarationAsync(a.Id, ct),
            a.AttendantAadhaarLast4));
    }

    /// <summary>The attendant's Aadhaar number in full, for those who may open one and may open the patient's record.</summary>
    private static async Task<IResult> OpenAttendantAadhaar(
        Guid id, OpenAadhaarRequest request, HospitalDbContext db, PatientAccessGuard guard, AadhaarOpening opening, CancellationToken ct)
    {
        var stay = await db.Set<Admission>().AsNoTracking().Where(a => a.Id == id)
            .Select(a => new { a.PatientId, a.AdmissionNumber, a.AttendantAadhaarCipher }).FirstOrDefaultAsync(ct);
        if (stay is null)
        {
            return Error.NotFound(nameof(Admission), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(stay.PatientId, ct);
        return access.IsFailure
            ? access.Error!.ToProblem()
            : (await opening.OpenAsync(stay.AttendantAadhaarCipher,
                new AadhaarHolder($"the attendant of admission {stay.AdmissionNumber}", nameof(Admission), id, stay.PatientId), request.Reason, ct)).ToOk();
    }

    /// <summary>
    /// A view of a stay that is not the admission itself (its beds, its day charges, its consultants' visits), as
    /// <see cref="WardPrivacy.OpenStayAsync"/> allows it: the refusal, or null when allowed.
    /// </summary>
    private static async Task<IResult?> OpenStayAsync(Guid admissionId, string what, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await WardPrivacy.OpenStayAsync(db, guard, audit, admissionId, what, ct) is { IsFailure: true } refused ? refused.Error!.ToProblem() : null;

    /// <summary>
    /// The wristband of a patient in a bed. The allergy mark comes from the chart here rather than from what the person
    /// printing may see, so a band printed at the admission desk carries it too; only the mark is shared, not the
    /// allergies. A restricted record needs the same access as the admission, and the read is audited.
    /// </summary>
    private static async Task<IResult> Wristband(Guid id, HospitalDbContext db, AdmissionAccess access, TimeProvider time, CancellationToken ct)
    {
        var opened = await access.OpenForReadAsync(id, "Printed a wristband", ct);
        if (opened.IsFailure)
        {
            return opened.Error!.ToProblem();
        }

        var admission = opened.Value;
        if (admission.Status is not (AdmissionStatus.Admitted or AdmissionStatus.DischargeInitiated))
        {
            return Error.Rule("admission.not_in_bed", "Wristbands are printed for patients who are still admitted.").ToProblem();
        }

        var band = await (
                from a in db.Set<Admission>().AsNoTracking()
                join p in db.Set<Patient>() on a.PatientId equals p.Id
                join w in db.Set<Ward>() on a.WardId equals w.Id into wards
                from w in wards.DefaultIfEmpty()
                join b in db.Set<Bed>() on a.BedId equals b.Id into beds
                from b in beds.DefaultIfEmpty()
                where a.Id == id
                select new
                {
                    a.AdmissionNumber,
                    p.Uhid,
                    p.FullName,
                    p.Gender,
                    p.DateOfBirth,
                    WardName = w != null ? w.Name : null,
                    BedLabel = b != null ? b.Label : null,
                })
            .FirstAsync(ct);
        var allergic = await db.Set<Allergy>().AnyAsync(x => x.PatientId == admission.PatientId && x.Status == AllergyStatus.Active, ct);
        var noKnownAllergies = await db.Set<NoKnownAllergiesStatement>().AnyAsync(x => x.PatientId == admission.PatientId, ct);
        return TypedResults.Ok(new WristbandDto(
            id, band.Uhid, band.FullName, band.Gender, band.DateOfBirth is { } dob ? Age.Format(dob, time.Today()) : null, band.AdmissionNumber,
            band.WardName, band.BedLabel, NoKnownAllergiesStatement.StatusOf(allergic, noKnownAllergies)));
    }

    private static async Task<IResult> BedHistory(Guid id, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await OpenStayAsync(id, "the bed history", db, guard, audit, ct)
        ?? TypedResults.Ok(await (
                from s in db.Set<BedAssignment>().AsNoTracking()
                join b in db.Set<Bed>() on s.BedId equals b.Id
                join w in db.Set<Ward>() on s.WardId equals w.Id
                where s.AdmissionId == id
                orderby s.FromAt
                select new BedAssignmentDto(s.Id, s.BedId, b.Label, s.WardId, w.Name, s.Reason, s.TransferReason, s.FromAt, s.ToAt))
            .ToListAsync(ct));

    /// <summary>Bed and nursing day charges this module has posted (for billing reconciliation).</summary>
    private static async Task<IResult> Charges(Guid id, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        await OpenStayAsync(id, "the day charges", db, guard, audit, ct)
        ?? TypedResults.Ok(await (
                from c in db.Set<BedDayCharge>().AsNoTracking()
                join s in db.Set<ServiceItem>() on c.ServiceItemId equals s.Id into services
                from s in services.DefaultIfEmpty()
                where c.AdmissionId == id
                orderby c.ChargeDate, c.Kind
                select new DailyChargeDto(c.ChargeDate, c.Kind, c.ServiceItemId, s != null ? s.Code : null, c.SourceReference, c.ChargeId, c.PostedAt, c.CancelledAt))
            .ToListAsync(ct));

    /// <summary>
    /// The consultants' visits of the stay. Their notes are clinical text: for a patient whose chart is closed to the user (a
    /// sensitive category the user does not hold) the visits are listed without them, as the ward's lists leave such text out.
    /// </summary>
    private static async Task<IResult> Visits(Guid id, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var opened = await WardPrivacy.OpenStayAsync(db, guard, audit, id, "the consultants' visits", ct);
        if (opened.IsFailure)
        {
            return opened.Error!.ToProblem();
        }

        var closedChart = await WardPrivacy.ClosedChartAsync(guard, opened.Value, ct);

        var rows = await (
                from v in db.Set<ConsultantVisit>().AsNoTracking()
                join p in db.Set<Practitioner>() on v.PractitionerId equals p.Id into practitioners
                from p in practitioners.DefaultIfEmpty()
                where v.AdmissionId == id
                orderby v.VisitedAt descending
                select new { Visit = v, Name = p != null ? p.DisplayName : null })
            .ToListAsync(ct);
        return TypedResults.Ok(rows.Select(r =>
        {
            var visit = InpatientChargeService.ToDto(r.Visit, r.Name);
            return closedChart ? visit with { Notes = null } : visit;
        }).ToList());
    }

    private static async Task<IResult> ForPatient(Guid patientId, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var access = await guard.EnsureCanOpenAsync(patientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        await audit.PatientRecordAccessedAsync(patientId, "Viewed admission history", ct);
        var now = time.GetUtcNow();
        var rows = await (
                from a in db.Set<Admission>().AsNoTracking()
                join w in db.Set<Ward>() on a.WardId equals w.Id into wards
                from w in wards.DefaultIfEmpty()
                join pr in db.Set<Practitioner>() on a.ConsultantPractitionerId equals pr.Id into consultants
                from pr in consultants.DefaultIfEmpty()
                where a.PatientId == patientId
                orderby a.AdmittedAt descending
                select new
                {
                    a.Id,
                    a.AdmissionNumber,
                    a.Status,
                    a.Type,
                    a.AdmittedAt,
                    a.DischargedAt,
                    a.WardId,
                    WardName = w != null ? w.Name : null,
                    a.ConsultantPractitionerId,
                    ConsultantName = pr != null ? pr.DisplayName : null,
                    a.DischargeType,
                })
            .Take(100)
            .ToListAsync(ct);
        return TypedResults.Ok(rows.Select(r => new PatientAdmissionItem(
            r.Id, r.AdmissionNumber, r.Status, r.Type, r.AdmittedAt, r.DischargedAt, r.WardId, r.WardName, r.ConsultantPractitionerId, r.ConsultantName,
            r.DischargeType, LengthOfStay.Days(r.AdmittedAt, r.DischargedAt ?? now))).ToList());
    }

    private static string? Name(Dictionary<Guid, string> names, Guid? id) => id is { } key && names.TryGetValue(key, out var name) ? name : null;
}
