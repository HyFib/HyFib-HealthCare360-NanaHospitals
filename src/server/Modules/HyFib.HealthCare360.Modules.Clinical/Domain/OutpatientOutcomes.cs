namespace HyFib.HealthCare360.Modules.Clinical.Domain;

/// <summary>
/// Why an out-patient visit's vital signs were not taken, recorded by a nurse or doctor (SRS OPW-03): the patient refused,
/// the equipment was out of order, the child would not settle. It stands for the vitals in the visit's journey, so the
/// doctor may start; it is kept, and its row is audited. One per visit: a second is refused.
/// </summary>
public sealed class VitalsNotTaken : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid VisitId { get; private set; }
    public Guid PatientId { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public Guid RecordedByUserId { get; private set; }
    public DateTimeOffset RecordedAt { get; private set; }

    public static VitalsNotTaken Record(Guid facilityId, Guid visitId, Guid patientId, string reason, Guid userId, DateTimeOffset now)
    {
        var record = new VitalsNotTaken
        {
            FacilityId = facilityId,
            VisitId = visitId,
            PatientId = patientId,
            Reason = reason.Trim(),
            RecordedByUserId = userId,
            RecordedAt = now,
        };
        record.Raise(new VisitVitalsResolved(visitId, patientId, facilityId, null, record.Reason, userId, now));
        return record;
    }
}

/// <summary>
/// The doctor's outcome of an out-patient consultation that ends without medicines (SRS OPW-04): advice only, a referral,
/// tests first. With a signed prescription for the visit, it is what lets the consultation be finished; it is kept, and its
/// row is audited. One per visit: a second is refused.
/// </summary>
public sealed class NoMedicinesPrescribed : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid VisitId { get; private set; }
    public Guid PatientId { get; private set; }

    /// <summary>The doctor's account's practitioner, when it has one.</summary>
    public Guid? PractitionerId { get; private set; }

    /// <summary>What the doctor advised instead, if they say ("advice and review in a week").</summary>
    public string? Note { get; private set; }

    public Guid RecordedByUserId { get; private set; }
    public DateTimeOffset RecordedAt { get; private set; }

    public static NoMedicinesPrescribed Record(Guid facilityId, Guid visitId, Guid patientId, Guid? practitionerId, string? note, Guid userId, DateTimeOffset now)
    {
        var record = new NoMedicinesPrescribed
        {
            FacilityId = facilityId,
            VisitId = visitId,
            PatientId = patientId,
            PractitionerId = practitionerId,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            RecordedByUserId = userId,
            RecordedAt = now,
        };
        record.Raise(new VisitConsultationConcluded(visitId, patientId, facilityId, null, NoMedicinesPrescribed: true, userId, now));
        return record;
    }
}
