using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Clinical.Features.Journey;

/// <summary>
/// /api/v1/emr/visits/{visitId} — the clinical exceptions and outcomes of an out-patient visit's journey: why the vital signs
/// were not taken (a nurse or doctor, SRS OPW-03), and a consultation that ends with no medicines prescribed (the doctor,
/// OPW-04). Each is kept, audited, and done once per visit.
/// </summary>
internal static class OutpatientStepEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/emr/visits").WithTags("EMR");

        group.MapPost("/{visitId:guid}/vitals-not-taken", RecordVitalsNotTaken)
            .RequirePermission(ClinicalPermissions.VitalsRecord).WithValidation<VitalsNotTakenRequest>();
        group.MapPost("/{visitId:guid}/no-medicines", RecordNoMedicines)
            .RequirePermission(ClinicalPermissions.PrescriptionsSign).WithValidation<NoMedicinesPrescribedRequest>();
    }

    private static async Task<IResult> RecordVitalsNotTaken(
        Guid visitId, VitalsNotTakenRequest request, HospitalDbContext db, ClinicalAccess access, ICurrentUser user, IAuditLogger audit, TimeProvider time,
        CancellationToken ct)
    {
        var visit = await OpenVisitAsync(db, access, visitId, ct);
        if (visit.IsFailure)
        {
            return visit.Error!.ToProblem();
        }

        if (user.UserId is not { } userId)
        {
            return Error.Forbidden("auth.required", "Sign in to record this.").ToProblem();
        }

        Guid? id = visitId;
        if (await db.Set<VitalSigns>().AnyAsync(v => v.VisitId == id && !v.IsEnteredInError, ct))
        {
            return Error.Rule("vitals.already_recorded", "Vital signs are already recorded for this visit.").ToProblem();
        }

        if (await db.Set<VitalsNotTaken>().AnyAsync(n => n.VisitId == visitId, ct))
        {
            return Error.Conflict("vitals.not_taken_recorded", "Why the vital signs were not taken is already recorded for this visit.").ToProblem();
        }

        var record = VitalsNotTaken.Record(visit.Value.FacilityId, visitId, visit.Value.PatientId, request.Reason, userId, time.GetUtcNow());
        db.Add(record);
        audit.Add(new AuditEntry(AuditCategories.Clinical, "vitals.not_taken", $"Vital signs not taken for visit {visit.Value.VisitNumber}: {record.Reason}")
        {
            EntityType = nameof(VitalsNotTaken),
            EntityId = record.Id.ToString(),
            PatientId = record.PatientId,
            Severity = AuditSeverity.Warning,
            Details = new { visitId, reason = record.Reason },
        });
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/v1/visits/{visitId}/journey",
            new VitalsNotTakenDto(record.Id, record.VisitId, record.PatientId, record.Reason, record.RecordedByUserId, record.RecordedAt));
    }

    private static async Task<IResult> RecordNoMedicines(
        Guid visitId, NoMedicinesPrescribedRequest request, HospitalDbContext db, ClinicalAccess access, ICurrentUser user, TimeProvider time, CancellationToken ct)
    {
        var visit = await OpenVisitAsync(db, access, visitId, ct);
        if (visit.IsFailure)
        {
            return visit.Error!.ToProblem();
        }

        if (user.UserId is not { } userId)
        {
            return Error.Forbidden("auth.required", "Sign in to record this.").ToProblem();
        }

        // The outcome is the prescription's when there is one: a signed one is the outcome already, a draft is decided first.
        Guid? id = visitId;
        var prescriptions = await db.Set<Prescription>().AsNoTracking()
            .Where(p => p.VisitId == id && !p.IsInpatient && p.Status != PrescriptionStatus.Cancelled)
            .Select(p => new { p.PrescriptionNumber, p.Status })
            .ToListAsync(ct);
        if (prescriptions.FirstOrDefault(p => p.Status == PrescriptionStatus.Signed) is { } signed)
        {
            return Error.Rule("prescription.signed_for_visit", $"Prescription {signed.PrescriptionNumber} is signed for this visit: medicines were prescribed.").ToProblem();
        }

        if (prescriptions.FirstOrDefault() is { } draft)
        {
            return Error.Rule("prescription.draft_open",
                $"Prescription {draft.PrescriptionNumber} is a draft: sign it, or cancel it, before recording that no medicines were prescribed.").ToProblem();
        }

        if (await db.Set<NoMedicinesPrescribed>().AnyAsync(n => n.VisitId == visitId, ct))
        {
            return Error.Conflict("prescription.no_medicines_recorded", "That no medicines were prescribed is already recorded for this visit.").ToProblem();
        }

        var record = NoMedicinesPrescribed.Record(visit.Value.FacilityId, visitId, visit.Value.PatientId, user.PractitionerId, request.Note, userId, time.GetUtcNow());
        db.Add(record);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/v1/visits/{visitId}/journey",
            new NoMedicinesPrescribedDto(record.Id, record.VisitId, record.PatientId, record.Note, record.RecordedByUserId, record.RecordedAt));
    }

    /// <summary>The out-patient visit, still open, of a patient whose record the user may write.</summary>
    private static async Task<Result<Visit>> OpenVisitAsync(HospitalDbContext db, ClinicalAccess access, Guid visitId, CancellationToken ct)
    {
        var visit = await db.Set<Visit>().AsNoTracking().FirstOrDefaultAsync(v => v.Id == visitId, ct);
        if (visit is null)
        {
            return Error.NotFound(nameof(Visit), visitId);
        }

        var allowed = await access.EnsureCanRecordAsync(visit.PatientId, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error!;
        }

        if (!OutpatientJourneyService.Covers(visit.Type))
        {
            return Error.Rule("opd.not_outpatient", "Only an out-patient visit or a teleconsultation has these steps.");
        }

        if (visit.Status is VisitStatus.Completed or VisitStatus.Cancelled)
        {
            return Error.Rule("visit.closed", "This visit is already closed.");
        }

        return visit;
    }
}

/// <summary>Why the visit's vital signs were not taken (the patient refused, the equipment failed).</summary>
public sealed record VitalsNotTakenRequest(string Reason);

public sealed record VitalsNotTakenDto(Guid Id, Guid VisitId, Guid PatientId, string Reason, Guid RecordedByUserId, DateTimeOffset RecordedAt);

/// <summary>The consultation ends with no medicines prescribed; <paramref name="Note"/> is what was advised instead, if anything.</summary>
public sealed record NoMedicinesPrescribedRequest(string? Note);

public sealed record NoMedicinesPrescribedDto(Guid Id, Guid VisitId, Guid PatientId, string? Note, Guid RecordedByUserId, DateTimeOffset RecordedAt);

public sealed class VitalsNotTakenRequestValidator : AbstractValidator<VitalsNotTakenRequest>
{
    public VitalsNotTakenRequestValidator() =>
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(5).WithMessage("Say why the vital signs were not taken.").SafeText(300);
}

public sealed class NoMedicinesPrescribedRequestValidator : AbstractValidator<NoMedicinesPrescribedRequest>
{
    public NoMedicinesPrescribedRequestValidator() => RuleFor(x => x.Note).SafeText(500);
}
