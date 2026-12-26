using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Persistence;

namespace HyFib.HealthCare360.Modules.Patients.Services;

/// <summary>
/// The patient's Aadhaar number away from the registration form: a desk that meets the patient without one on record (OP
/// check-in, admission, the lab counter) adds it there, once, and every other desk then finds it. It is the patient's own
/// record that keeps it, so no visit, admission or lab order has a copy.
/// <para>
/// Adding a first number, or the rest of one of which only the last four digits were kept, is saved at once: it does not say the
/// patient is someone else. Changing or removing a number is an identity change, made on the patient's form
/// (<see cref="PatientRecordApprovals"/>).
/// </para>
/// </summary>
public sealed class PatientAadhaarService(
    HospitalDbContext db, IFieldProtector protector, PatientAccessGuard guard, AadhaarOpening opening, IAuditLogger audit, ICurrentUser currentUser,
    TimeProvider time)
{
    /// <summary>Audit action of an Aadhaar number added to a patient's record, or completed on it, at a desk.</summary>
    public const string RecordedAction = "patient.aadhaar_recorded";

    /// <summary>The code of the refusal when the record has another number.</summary>
    public const string OtherNumberCode = "patient.aadhaar_other";

    public async Task<Result<PatientAadhaarDto>> GetAsync(Guid patientId, CancellationToken ct)
    {
        var access = await guard.EnsureCanOpenAsync(patientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var patient = await db.Set<Patient>().AsNoTracking().FirstAsync(p => p.Id == patientId, ct);
        await audit.PatientRecordAccessedAsync(patientId, "Viewed whether an Aadhaar number is on record", ct);
        return Dto(patient);
    }

    public async Task<Result<PatientAadhaarDto>> RecordAsync(Guid patientId, RecordPatientAadhaarRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var access = await guard.EnsureCanOpenAsync(patientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        if (AadhaarCustody.Digits(request.AadhaarNumber) is not { } digits)
        {
            return Error.Field("aadhaarNumber", AadhaarCustody.InvalidMessage);
        }

        // Under the registration's lock of the number, as an edit is: two desks linking it at once take turns.
        var number = protector.KeepAadhaar(digits);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await FrontDeskLocks.AcquireAsync(db, FrontDeskLocks.Registration(null, null, null, null, number.Index), ct);
        var patient = await db.Set<Patient>().FirstAsync(p => p.Id == patientId, ct);
        if (patient.MergedIntoPatientId is not null)
        {
            return Error.Rule("patient.merged", "This record was merged into another patient and can no longer be edited.");
        }

        if (patient.AadhaarIndex is { } onRecord && onRecord != number.Index)
        {
            return Error.Rule(OtherNumberCode,
                $"{patient.Uhid} already has another Aadhaar number, ending {patient.AadhaarLast4}. Check the number with the patient; if the record is wrong, change it under Edit on the patient's page.");
        }

        if (patient.AadhaarCipher is not null)
        {
            return Dto(patient);
        }

        if (await HolderAsync(number.Index, patientId, ct) is { } holder)
        {
            return InUse(holder);
        }

        patient.KeepAadhaar(number, new AadhaarConsent(time.GetUtcNow(), currentUser.UserId));
        audit.Add(Recorded(patient));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (PatientConfiguration.AadhaarNumberTaken(ex))
        {
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return InUse(await HolderAsync(number.Index, patientId, ct));
        }

        await transaction.CommitAsync(ct);
        return Dto(patient);
    }

    /// <summary>The number in full, for those who may open one (<see cref="AadhaarOpening"/>).</summary>
    public async Task<Result<OpenedAadhaar>> OpenAsync(Guid patientId, OpenAadhaarRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var access = await guard.EnsureCanOpenAsync(patientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var patient = await db.Set<Patient>().AsNoTracking().Where(p => p.Id == patientId).Select(p => new { p.Uhid, p.AadhaarCipher }).FirstAsync(ct);
        return await opening.OpenAsync(patient.AadhaarCipher, new AadhaarHolder($"patient {patient.Uhid}", nameof(Patient), patientId, patientId), request.Reason, ct);
    }

    /// <summary>The audit entry of a number just kept on <paramref name="patient"/>: its last four digits, never the number.</summary>
    internal static AuditEntry Recorded(Patient patient) => new(AuditCategories.Data, RecordedAction,
        $"Recorded the Aadhaar number ending {patient.AadhaarLast4} on {patient.Uhid}, with the patient's agreement")
    {
        PatientId = patient.Id,
        EntityType = nameof(Patient),
        EntityId = patient.Id.ToString(),
    };

    private static PatientAadhaarDto Dto(Patient patient) => new(patient.AadhaarLast4, patient.AadhaarCipher is not null);

    private static Error InUse(string? uhid) => Error.Conflict("patient.aadhaar_in_use",
        uhid is null ? "This Aadhaar number is already linked to another patient." : $"This Aadhaar number is already linked to UHID {uhid}.");

    /// <summary>The UHID of another record that holds the number, if one does.</summary>
    private Task<string?> HolderAsync(string index, Guid patientId, CancellationToken ct) =>
        db.Set<Patient>().Where(p => p.AadhaarIndex == index && p.Id != patientId).Select(p => (string?)p.Uhid).FirstOrDefaultAsync(ct);
}
