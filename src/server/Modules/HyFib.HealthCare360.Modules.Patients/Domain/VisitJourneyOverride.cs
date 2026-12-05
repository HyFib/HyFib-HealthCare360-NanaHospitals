namespace HyFib.HealthCare360.Modules.Patients.Domain;

/// <summary>
/// A pending step of an out-patient visit's journey let go, with a reason, by someone allowed to
/// (<see cref="PatientsPermissions.VisitsJourneyOverride"/>): the patient left without the pharmacy's medicines, a bill is to
/// be settled later on the doctor's word. Kept on the visit, shown in its journey and audited as critical; one per step.
/// </summary>
public sealed class VisitJourneyOverride : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid VisitId { get; set; }
    public Guid PatientId { get; set; }
    public OutpatientStep Step { get; private set; }

    /// <summary>The code of what was pending when it was let go ("opd.pharmacy_bill_unsettled").</summary>
    public string HoldCode { get; private set; } = string.Empty;

    /// <summary>What was pending, in the words the journey showed then.</summary>
    public string Pending { get; private set; } = string.Empty;

    public string Reason { get; private set; } = string.Empty;
    public Guid OverriddenByUserId { get; private set; }
    public DateTimeOffset OverriddenAt { get; private set; }

    public static VisitJourneyOverride Record(Visit visit, OutpatientStepReport pending, string reason, Guid userId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(visit);
        ArgumentNullException.ThrowIfNull(pending);
        var record = new VisitJourneyOverride
        {
            FacilityId = visit.FacilityId,
            VisitId = visit.Id,
            PatientId = visit.PatientId,
            Step = pending.Step,
            HoldCode = pending.HoldCode ?? string.Empty,
            Pending = Fit(pending.Summary, 500),
            Reason = Fit(reason.Trim(), 500),
            OverriddenByUserId = userId,
            OverriddenAt = now,
        };
        record.Raise(new VisitJourneyHoldOverridden(visit.Id, visit.PatientId, visit.FacilityId, record.Step, record.HoldCode, record.Reason, userId, now));
        return record;
    }

    private static string Fit(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}
