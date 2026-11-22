using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Inpatient.Services;

/// <summary>
/// The MAR's use of antimicrobial stewardship (<see cref="IAntimicrobialStewardship"/>, kept by Clinical) when a dose is
/// charted as given: whether it is refused (<c>ams.approval_required</c>), and at what time that is judged. Only a medicine
/// stewardship covers is checked (a restricted antibiotic, or a line with a stewardship request of its own): every other
/// medicine is charted as it always was, at the time the nurse gives, early or late, before its order was entered or not
/// (a dose back-entered from paper after a downtime). For a restricted antibiotic the refusal is read at a time the server
/// bounds, never the one the client names, so a dose cannot be dated back to a day the antibiotic still went without
/// approval: a dose of a slot the chart made is judged at the later of the time given and the slot's own time less the grace
/// period, and may not be dated before the order or more than the grace period before the slot; an extra dose (given now,
/// or put on the chart for later and then recorded) is judged when it is recorded as given, whatever time it names.
/// </summary>
internal static class WardStewardshipGate
{
    public const string ApprovalRequired = "ams.approval_required";

    /// <summary>The medicine stewardship is asked about, in its stay: the chart line, or a drug with no order behind it.</summary>
    public static WardMedicineRef Medicine(MedicationOrder? order, Guid facilityId, Guid patientId, Guid admissionId, string drugName) => order is null
        ? new WardMedicineRef(facilityId, patientId, admissionId, null, null, null, drugName, null)
        : new WardMedicineRef(order.FacilityId, order.PatientId, order.AdmissionId, order.Id, order.PrescriptionLineId, order.DrugItemId, order.DrugName, order.GenericName);

    /// <summary>
    /// Raises the stewardship request of a ward order of a restricted antibiotic, in the order's own save. The request is the
    /// ordering doctor's: their own account when they wrote the order signed in as themselves, else their single staff account
    /// (<paramref name="doctorUser"/>), else none; the practitioner is always recorded, so the doctor can justify it and never
    /// decides on it, whether or not they have a single account. Null when the medicine is not restricted.
    /// </summary>
    public static async Task<WardAntimicrobialRequest?> RaiseAsync(
        IAntimicrobialStewardship stewardship, MedicationOrder order, Guid doctorId, string doctorName, Guid? signedInPractitionerId, Guid? signedInUserId,
        Func<Task<Guid?>> doctorUser, DateTimeOffset now, CancellationToken ct) =>
        await stewardship.RequestForWardOrderAsync(new WardAntimicrobialOrder(
            order.FacilityId, order.PatientId, order.AdmissionId, order.Id, order.DrugItemId, order.DrugName, order.GenericName, order.Dose, order.Route,
            order.DurationDays ?? 0, signedInPractitionerId == doctorId ? signedInUserId : await doctorUser(), doctorName, now, doctorId), ct);

    /// <summary>
    /// The time a dose of a slot the chart made, recorded as given, is judged at (a restricted antibiotic's); a field error when
    /// it is dated before the order or more than the grace period before the slot.
    /// </summary>
    public static Result<DateTimeOffset> ScheduledDoseTime(
        DateTimeOffset scheduledAt, DateTimeOffset? administeredAt, DateTimeOffset? orderedAt, TimeSpan grace, DateTimeOffset now)
    {
        var earliest = scheduledAt - grace;
        if (administeredAt is { } given)
        {
            if (orderedAt is { } ordered && given < ordered)
            {
                return Error.Field("administeredAt", "The dose cannot be given before it was ordered.");
            }

            if (orderedAt is not null && given < earliest)
            {
                return Error.Field("administeredAt",
                    $"The dose cannot be recorded as given more than {(int)grace.TotalMinutes} minutes before it was due. Write a nursing note for anything else.");
            }
        }

        return Latest(administeredAt ?? now, earliest);
    }

    /// <summary>
    /// A dose on the chart recorded as given: refused when stewardship covers the medicine and refuses it at the time the
    /// server bounds. A slot the chart made is judged by <see cref="ScheduledDoseTime"/>; an extra dose put on the chart for
    /// later (<see cref="MedicationAdministration.IsAdHoc"/>) at <paramref name="now"/>, so the time it was put on the chart
    /// for, which the nurse chose, cannot date it back. A medicine stewardship does not cover is not checked at all.
    /// </summary>
    public static async Task<Result> CheckRecordAsync(
        IAntimicrobialStewardship stewardship, MedicationAdministration entry, MedicationOrder? order, DateTimeOffset? administeredAt, TimeSpan grace,
        DateTimeOffset now, CancellationToken ct)
    {
        var medicine = Medicine(order, entry.FacilityId, entry.PatientId, entry.AdmissionId, entry.DrugName);
        if (!await stewardship.CoversAsync(medicine, ct))
        {
            return Result.Success();
        }

        Result<DateTimeOffset> at = entry.IsAdHoc ? now : ScheduledDoseTime(entry.ScheduledAt, administeredAt, order?.CreatedAt, grace, now);
        return at.IsFailure ? at.Error! : await RefusalAsync(stewardship, medicine, at.Value, ct);
    }

    /// <summary>
    /// An extra dose recorded as given as it is added: refused when stewardship refuses the medicine now, whatever time the
    /// request names for it (that is the nurse's record of the dose, not the time it is judged at). A medicine stewardship does
    /// not cover is never refused.
    /// </summary>
    public static Task<Result> CheckExtraDoseAsync(IAntimicrobialStewardship stewardship, WardMedicineRef medicine, DateTimeOffset now, CancellationToken ct) =>
        RefusalAsync(stewardship, medicine, now, ct);

    private static async Task<Result> RefusalAsync(IAntimicrobialStewardship stewardship, WardMedicineRef medicine, DateTimeOffset at, CancellationToken ct) =>
        await stewardship.DoseRefusalAsync(medicine, at, ct) is { } refusal ? Error.Rule(ApprovalRequired, refusal) : Result.Success();

    private static DateTimeOffset Latest(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;
}
