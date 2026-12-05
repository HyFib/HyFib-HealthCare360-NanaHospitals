using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Tasks.Services.Handlers;

/// <summary>
/// The out-patient journey as tasks (TSK-03), driven by the events the modules raise, each handled in the unit of work of
/// the change that raised it:
/// visit checked in (<see cref="VisitCreated"/>) opens "Record vitals" for the nurses; vitals recorded closes it and opens the
/// consultation for the visit's doctor; a consultation signed or a prescription signed closes the consultation (a
/// prescription opens "Dispense medicines" for the pharmacists, a consultation with none opens "Settle bill" for the
/// cashiers); medicines dispensed closes the dispensing and opens "Settle bill"; a bill paid closes it; a cancelled visit
/// cancels what is open. Every task is keyed by the visit, so a replayed event changes nothing.
/// </summary>
internal static class JourneySteps
{
    public static string Reference(Guid id) => id.ToString("D");

    /// <summary>The visit's doctor as a user of the system, when the practitioner has an account.</summary>
    public static async Task<Guid?> DoctorUserAsync(HospitalDbContext db, Guid? practitionerId, CancellationToken ct) =>
        practitionerId is { } id
            ? await db.Set<User>().Where(u => u.PractitionerId == id && u.IsActive && u.Type == UserType.Staff).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct)
            : null;

    public static async Task OpenConsultationAsync(HospitalDbContext db, TaskAutomation tasks, Guid visitId, CancellationToken ct)
    {
        var visit = await db.Set<Visit>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(v => v.Id == visitId, ct);
        if (visit is null || visit.Type != VisitType.OutPatient || visit.Status == VisitStatus.Cancelled)
        {
            return;
        }

        await tasks.OpenOnceAsync(new AutomaticTask(
            visit.FacilityId, TaskTypes.OpdConsultation, TaskTypes.VisitSource, Reference(visit.Id), visit.PatientId, visit.DepartmentId,
            AssigneeUserId: await DoctorUserAsync(db, visit.PractitionerId, ct), Description: $"Visit {visit.VisitNumber}"), ct);
    }

    public static async Task OpenSettlementAsync(HospitalDbContext db, TaskAutomation tasks, Guid visitId, CancellationToken ct)
    {
        var visit = await db.Set<Visit>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(v => v.Id == visitId, ct);
        if (visit is null || visit.Type != VisitType.OutPatient || visit.Status == VisitStatus.Cancelled)
        {
            return;
        }

        // A visit already paid for (the consultation fee settled at the desk) has nothing left to settle.
        var statuses = await db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(b => b.VisitId == visitId && b.Status != BillStatus.Cancelled && b.Status != BillStatus.Refunded)
            .Select(b => b.Status).ToListAsync(ct);
        if (statuses.Count > 0 && statuses.All(s => s == BillStatus.Paid))
        {
            return;
        }

        await tasks.OpenOnceAsync(new AutomaticTask(
            visit.FacilityId, TaskTypes.BillingSettle, TaskTypes.VisitSource, Reference(visit.Id), visit.PatientId, visit.DepartmentId,
            Description: $"Visit {visit.VisitNumber}"), ct);
    }
}

internal sealed class VisitCheckedInHandler(TaskAutomation tasks) : IDomainEventHandler<VisitCreated>
{
    public async Task HandleAsync(VisitCreated e, CancellationToken ct)
    {
        if (e.Type != VisitType.OutPatient)
        {
            return;
        }

        await tasks.OpenOnceAsync(new AutomaticTask(
            e.FacilityId, TaskTypes.OpdVitals, TaskTypes.VisitSource, JourneySteps.Reference(e.VisitId), e.PatientId, e.DepartmentId), ct);
    }
}

/// <summary>
/// The vitals event names the patient, not the visit (a gap reported to the parent), so the patient's open "Record vitals"
/// task, the newest, is the one closed. Vitals taken on a ward for a patient with no such task close nothing.
/// </summary>
internal sealed class VitalSignsRecordedTaskHandler(HospitalDbContext db, TaskAutomation tasks) : IDomainEventHandler<VitalSignsRecorded>
{
    public async Task HandleAsync(VitalSignsRecorded e, CancellationToken ct)
    {
        var open = db.Set<WorkItem>().Local
            .Where(t => t.TypeCode == TaskTypes.OpdVitals && t.PatientId == e.PatientId && t.IsOpen)
            .Concat(await db.Set<WorkItem>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(t => t.TypeCode == TaskTypes.OpdVitals && t.PatientId == e.PatientId
                            && (t.Status == WorkItemStatus.Open || t.Status == WorkItemStatus.InProgress || t.Status == WorkItemStatus.Blocked))
                .ToListAsync(ct))
            .Distinct()
            .OrderByDescending(t => t.OpenedAt)
            .FirstOrDefault();
        if (open?.SourceReference is not { } reference || !Guid.TryParse(reference, out var visitId))
        {
            return;
        }

        if (await tasks.CompleteAsync(TaskTypes.OpdVitals, reference, "Vitals recorded.", ct))
        {
            await JourneySteps.OpenConsultationAsync(db, tasks, visitId, ct);
        }
    }
}

internal sealed class EncounterSignedTaskHandler(HospitalDbContext db, TaskAutomation tasks) : IDomainEventHandler<EncounterSigned>
{
    public async Task HandleAsync(EncounterSigned e, CancellationToken ct)
    {
        if (e.VisitId is not { } visitId || e.AdmissionId is not null || e.Type == EncounterType.InPatient)
        {
            return;
        }

        var reference = JourneySteps.Reference(visitId);
        await tasks.CompleteAsync(TaskTypes.OpdConsultation, reference, "Consultation concluded.", ct);

        // A prescription signed first has opened the dispensing; without one the patient goes on to the bill.
        if (await tasks.FindAsync(TaskTypes.PharmacyDispense, reference, ct) is null)
        {
            await JourneySteps.OpenSettlementAsync(db, tasks, visitId, ct);
        }
    }
}

internal sealed class PrescriptionSignedTaskHandler(HospitalDbContext db, TaskAutomation tasks) : IDomainEventHandler<PrescriptionSigned>
{
    public async Task HandleAsync(PrescriptionSigned e, CancellationToken ct)
    {
        if (e.VisitId is not { } visitId || e.IsInpatient || e.AdmissionId is not null)
        {
            return;
        }

        var visit = await db.Set<Visit>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(v => v.Id == visitId, ct);
        if (visit is null || visit.Type != VisitType.OutPatient || visit.Status == VisitStatus.Cancelled)
        {
            return;
        }

        var reference = JourneySteps.Reference(visitId);
        await tasks.CompleteAsync(TaskTypes.OpdConsultation, reference, "Prescription signed.", ct);
        await tasks.OpenOnceAsync(new AutomaticTask(
            e.FacilityId, TaskTypes.PharmacyDispense, TaskTypes.VisitSource, reference, e.PatientId, visit.DepartmentId,
            Description: $"Prescription {e.PrescriptionNumber}"), ct);
    }
}

internal sealed class MedicationDispensedTaskHandler(HospitalDbContext db, TaskAutomation tasks) : IDomainEventHandler<MedicationDispensed>
{
    public async Task HandleAsync(MedicationDispensed e, CancellationToken ct)
    {
        if (e.AdmissionId is not null || e.PrescriptionId is not { } prescriptionId)
        {
            return;
        }

        var visitId = await db.Set<Prescription>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(p => p.Id == prescriptionId && !p.IsInpatient).Select(p => p.VisitId).FirstOrDefaultAsync(ct);
        if (visitId is not { } visit)
        {
            return;
        }

        if (await tasks.CompleteAsync(TaskTypes.PharmacyDispense, JourneySteps.Reference(visit), "Medicines dispensed.", ct))
        {
            await JourneySteps.OpenSettlementAsync(db, tasks, visit, ct);
        }
    }
}

internal sealed class BillPaidTaskHandler(HospitalDbContext db, TaskAutomation tasks) : IDomainEventHandler<BillPaid>
{
    public async Task HandleAsync(BillPaid e, CancellationToken ct)
    {
        var visitId = await db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(b => b.Id == e.BillId).Select(b => b.VisitId).FirstOrDefaultAsync(ct);
        if (visitId is { } visit)
        {
            await tasks.CompleteAsync(TaskTypes.BillingSettle, JourneySteps.Reference(visit), "Bill settled.", ct);
        }
    }
}

internal sealed class VisitCancelledTaskHandler(TaskAutomation tasks) : IDomainEventHandler<VisitCancelled>
{
    public Task HandleAsync(VisitCancelled e, CancellationToken ct) =>
        tasks.CancelOpenAsync(TaskTypes.VisitSource, JourneySteps.Reference(e.VisitId), "The visit was cancelled.", ct);
}
