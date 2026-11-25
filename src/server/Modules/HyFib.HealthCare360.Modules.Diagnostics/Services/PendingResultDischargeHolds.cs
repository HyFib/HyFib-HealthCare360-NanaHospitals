using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;

namespace HyFib.HealthCare360.Modules.Diagnostics.Services;

/// <summary>
/// The laboratory's word on a discharge (<see cref="IDischargeHoldSource"/>): tests drawn for the stay whose results are not
/// released hold its planned discharge (<see cref="PendingResults"/>), naming the tests, the tube and when it was drawn,
/// until they are released or a doctor discharges the patient anyway with the reason (Inpatient decides and audits that).
/// The stay's tests are those ordered on it and those of its own in-patient visit (a test ordered at the lab counter on
/// the visit), as a discharge withdraws the ones not drawn (<see cref="EncounterClosedHandlers"/>). Read in every facility:
/// the stay is what it is, whoever asks.
/// </summary>
internal sealed class PendingResultDischargeHolds(HospitalDbContext db, IAdmissionDirectory admissions) : IDischargeHoldSource
{
    public async Task<IReadOnlyList<DischargeHold>> HoldsAsync(Guid admissionId, CancellationToken cancellationToken)
    {
        if (await admissions.FindAsync(admissionId, cancellationToken) is not { } stay)
        {
            return [];
        }

        return PendingResults.DischargeHolds(await PendingTests(admissionId, stay.PatientId, stay.VisitId).ToListAsync(cancellationToken));
    }

    /// <summary>
    /// The stay's tests drawn and not released, each with its tube (when it has one) and when that was drawn. Only the stay's
    /// own patient's orders: another patient's order tagged with this stay (a client's wrong admission) does not hold it and
    /// is not named on its screen or in its audit.
    /// </summary>
    internal IQueryable<PendingTest> PendingTests(Guid admissionId, Guid patientId, Guid? visitId)
    {
        string[] facility = [HospitalDbContext.FacilityFilter];
        var drawn = PendingResults.DrawnAwaitingResult;
        return from i in db.Set<LabOrderItem>().IgnoreQueryFilters(facility).AsNoTracking()
               join o in db.Set<LabOrder>().IgnoreQueryFilters(facility) on i.LabOrderId equals o.Id
               join s in db.Set<LabSample>().IgnoreQueryFilters(facility) on i.SampleId equals (Guid?)s.Id into samples
               from s in samples.DefaultIfEmpty()
               where o.PatientId == patientId && (o.AdmissionId == admissionId || (visitId != null && o.VisitId == visitId)) && drawn.Contains(i.Status)
               orderby o.AccessionNumber, i.TestName
               select new PendingTest(
                   i.TestName,
                   o.AccessionNumber,
                   s != null ? s.Barcode : null,
                   s != null ? (ContainerType?)s.Container : null,
                   s != null ? s.CollectedAt : null);
    }
}
