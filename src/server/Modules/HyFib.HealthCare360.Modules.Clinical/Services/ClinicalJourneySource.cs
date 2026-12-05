using HyFib.HealthCare360.Modules.Clinical.Domain;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>
/// Clinical's word on an out-patient visit's journey (<see cref="IOutpatientJourneySource"/>): the vitals (SRS OPW-02, 03)
/// and the consultation's outcome (OPW-04). The vitals are done by a set of vital signs taken for the visit, or by a nurse's
/// or doctor's record of why they were not taken; an emergency or priority token and a teleconsultation need none before the
/// doctor. The consultation is done by a prescription for the visit the doctor signed, or by "no medicines prescribed".
/// Read across facilities: the visit names them.
/// </summary>
internal sealed class ClinicalJourneySource(HospitalDbContext db) : IOutpatientJourneySource
{
    public const string VitalsPending = "opd.vitals_pending";
    public const string OutcomePending = "opd.consultation_outcome_pending";

    public async Task<IReadOnlyList<OutpatientStepReport>> StepsAsync(OutpatientVisitFacts visit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(visit);
        return [await VitalsAsync(visit, cancellationToken), await ConsultationAsync(visit, cancellationToken)];
    }

    private async Task<OutpatientStepReport> VitalsAsync(OutpatientVisitFacts visit, CancellationToken ct)
    {
        Guid? visitId = visit.VisitId;
        var taken = await db.Set<VitalSigns>().AsNoTracking()
            .Where(v => v.VisitId == visitId && !v.IsEnteredInError)
            .OrderBy(v => v.RecordedAt)
            .Select(v => new { v.RecordedAt, v.RecordedByUserId })
            .FirstOrDefaultAsync(ct);
        if (taken is not null)
        {
            return OutpatientStepReport.Done(OutpatientStep.Vitals, "Vital signs recorded", taken.RecordedByUserId, taken.RecordedAt);
        }

        var notTaken = await db.Set<VitalsNotTaken>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(n => n.VisitId == visit.VisitId)
            .Select(n => new { n.Reason, n.RecordedByUserId, n.RecordedAt })
            .FirstOrDefaultAsync(ct);
        if (notTaken is not null)
        {
            return OutpatientStepReport.Done(OutpatientStep.Vitals, $"Not taken: {notTaken.Reason}", notTaken.RecordedByUserId, notTaken.RecordedAt);
        }

        return Vitals(visit);
    }

    /// <summary>The vitals of a visit with no set and no "not taken" recorded: an exception, or pending.</summary>
    internal static OutpatientStepReport Vitals(OutpatientVisitFacts visit) => visit switch
    {
        { Teleconsultation: true } => OutpatientStepReport.NotApplicable(OutpatientStep.Vitals, "A teleconsultation: no vital signs are taken at the hospital."),
        { Urgent: true } => OutpatientStepReport.NotApplicable(OutpatientStep.Vitals,
            "An emergency or priority token: the doctor may see the patient before the vital signs are taken."),
        _ => OutpatientStepReport.Pending(OutpatientStep.Vitals, VitalsPending,
            "Vital signs are not recorded for this visit: the nurse records them, or records why they were not taken."),
    };

    private async Task<OutpatientStepReport> ConsultationAsync(OutpatientVisitFacts visit, CancellationToken ct)
    {
        Guid? visitId = visit.VisitId;
        var prescriptions = await db.Set<Prescription>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(p => p.VisitId == visitId && !p.IsInpatient && p.Status != PrescriptionStatus.Cancelled)
            .Select(p => new { p.PrescriptionNumber, p.Status, p.SignedAt, p.SignedByUserId })
            .ToListAsync(ct);
        if (prescriptions.Where(p => p.Status == PrescriptionStatus.Signed).OrderBy(p => p.SignedAt).FirstOrDefault() is { } signed)
        {
            return OutpatientStepReport.Done(OutpatientStep.Consultation, $"Prescription {signed.PrescriptionNumber} signed", signed.SignedByUserId, signed.SignedAt);
        }

        var none = await db.Set<NoMedicinesPrescribed>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(n => n.VisitId == visit.VisitId)
            .Select(n => new { n.Note, n.RecordedByUserId, n.RecordedAt })
            .FirstOrDefaultAsync(ct);
        if (none is not null)
        {
            return OutpatientStepReport.Done(OutpatientStep.Consultation,
                none.Note is null ? "No medicines prescribed" : $"No medicines prescribed: {none.Note}", none.RecordedByUserId, none.RecordedAt);
        }

        var drafts = prescriptions.Select(p => p.PrescriptionNumber).ToList();
        return OutpatientStepReport.Pending(OutpatientStep.Consultation, OutcomePending, drafts.Count > 0
            ? $"Prescription {string.Join(", ", drafts)} is not signed: the doctor signs it, or cancels it and records that no medicines were prescribed."
            : "The consultation has no outcome: the doctor signs a prescription for this visit, or records that no medicines were prescribed.");
    }
}
