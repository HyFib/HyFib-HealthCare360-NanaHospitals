using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Tasks.Services.Handlers;

/// <summary>
/// The out-patient journey as tasks (TSK-03), driven by the journey's own events (SRS 2.3.D, OPW-), each handled in the unit
/// of work of the change that raised it and keyed by the visit, so a replayed event changes nothing:
/// the visit checked in (<see cref="VisitCreated"/>) opens "Record vitals" for the nurses; its vitals resolved
/// (<see cref="VisitVitalsResolved"/>: a set taken for it, or why none was) close that and open the consultation for the visit's
/// doctor; the consultation's outcome (<see cref="VisitConsultationConcluded"/>) closes the consultation, a signed prescription
/// opening "Dispense medicines" for the pharmacists and "no medicines prescribed" sending the patient on to the bill; the
/// visit's pharmacy resolved (<see cref="VisitPharmacyResolved"/>: every prescription dispensed, or the rest declined, bought
/// outside or not in stock) closes the dispensing and sends the patient on to the bill; "Settle bill" opens for the cashiers
/// only while the consultation bill is due, as the visit's journey shows it, and the bill settled (<see cref="VisitBillSettled"/>)
/// closes it. A step let go by an override (<see cref="VisitJourneyHoldOverridden"/>) cancels its task and moves the patient on
/// as its doing would; a cancelled visit cancels what is still open, and so does a completed one where the steps are enforced.
/// Where the facility does not enforce them, a consultation note signed (<see cref="EncounterSigned"/>) also concludes the
/// consultation.
/// </summary>
internal static class JourneySteps
{
    public static string Reference(Guid id) => id.ToString("D");

    /// <summary>The visit, when its journey has tasks: an out-patient visit, not cancelled.</summary>
    public static async Task<Visit?> VisitAsync(HospitalDbContext db, Guid visitId, CancellationToken ct)
    {
        var visit = await db.Set<Visit>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(v => v.Id == visitId, ct);
        return visit is { Type: VisitType.OutPatient } && visit.Status != VisitStatus.Cancelled ? visit : null;
    }

    /// <summary>The visit's doctor as a user of the system, when the practitioner has an account.</summary>
    public static async Task<Guid?> DoctorUserAsync(HospitalDbContext db, Guid? practitionerId, CancellationToken ct) =>
        practitionerId is { } id
            ? await db.Set<User>().Where(u => u.PractitionerId == id && u.IsActive && u.Type == UserType.Staff).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct)
            : null;

    public static async Task OpenConsultationAsync(HospitalDbContext db, TaskAutomation tasks, Guid visitId, CancellationToken ct)
    {
        if (await VisitAsync(db, visitId, ct) is not { } visit)
        {
            return;
        }

        await tasks.OpenOnceAsync(new AutomaticTask(
            visit.FacilityId, TaskTypes.OpdConsultation, TaskTypes.VisitSource, Reference(visit.Id), visit.PatientId, visit.DepartmentId,
            AssigneeUserId: await DoctorUserAsync(db, visit.PractitionerId, ct), Description: $"Visit {visit.VisitNumber}"), ct);
    }

    /// <summary>
    /// Sends the patient on to the bill: "Settle bill" opens while the visit's consultation bill is still due, as its journey
    /// shows it (<see cref="OutpatientJourneyService"/>), so not for a free follow-up, a consultation charged at nothing or
    /// waived, or one already paid at the desk. The pharmacy's invoices are settled at its own counter, at the dispensing.
    /// </summary>
    public static async Task OpenSettlementAsync(HospitalDbContext db, OutpatientJourneyService journey, TaskAutomation tasks, Guid visitId, CancellationToken ct)
    {
        if (await VisitAsync(db, visitId, ct) is not { } visit
            || (await journey.StepsAsync(visit, ct)).FirstOrDefault(s => s.Step == OutpatientStep.ConsultationBill) is not { Status: OutpatientStepStatus.Pending })
        {
            return;
        }

        await tasks.OpenOnceAsync(new AutomaticTask(
            visit.FacilityId, TaskTypes.BillingSettle, TaskTypes.VisitSource, Reference(visit.Id), visit.PatientId, visit.DepartmentId,
            Description: $"Visit {visit.VisitNumber}"), ct);
    }

    /// <summary>A note for a task's history, cut to what it holds.</summary>
    public static string Note(string text) => text.Length <= WorkItem.ReasonMaxLength ? text : text[..(WorkItem.ReasonMaxLength - 1)] + "…";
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

/// <summary>The visit's vital signs taken, or why they were not: "Record vitals" closes and the doctor is given the consultation.</summary>
internal sealed class VisitVitalsResolvedTaskHandler(HospitalDbContext db, TaskAutomation tasks) : IDomainEventHandler<VisitVitalsResolved>
{
    public async Task HandleAsync(VisitVitalsResolved e, CancellationToken ct)
    {
        await tasks.CompleteAsync(TaskTypes.OpdVitals, JourneySteps.Reference(e.VisitId),
            JourneySteps.Note(e.NotTakenReason is null ? "Vitals recorded." : $"Vitals not taken: {e.NotTakenReason}"), ct);
        await JourneySteps.OpenConsultationAsync(db, tasks, e.VisitId, ct);
    }
}

/// <summary>
/// The consultation's outcome: the consultation closes; a prescription signed for the visit opens "Dispense medicines", and
/// "no medicines prescribed" sends the patient on to the bill.
/// </summary>
internal sealed class VisitConsultationConcludedTaskHandler(HospitalDbContext db, OutpatientJourneyService journey, TaskAutomation tasks)
    : IDomainEventHandler<VisitConsultationConcluded>
{
    public async Task HandleAsync(VisitConsultationConcluded e, CancellationToken ct)
    {
        if (await JourneySteps.VisitAsync(db, e.VisitId, ct) is not { } visit)
        {
            return;
        }

        var reference = JourneySteps.Reference(visit.Id);
        if (e.PrescriptionId is not { } prescriptionId)
        {
            await tasks.CompleteAsync(TaskTypes.OpdConsultation, reference, "No medicines prescribed.", ct);
            await JourneySteps.OpenSettlementAsync(db, journey, tasks, visit.Id, ct);
            return;
        }

        await tasks.CompleteAsync(TaskTypes.OpdConsultation, reference, "Prescription signed.", ct);
        var number = db.Set<Prescription>().Local.Where(p => p.Id == prescriptionId).Select(p => p.PrescriptionNumber).FirstOrDefault()
            ?? await db.Set<Prescription>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(p => p.Id == prescriptionId).Select(p => p.PrescriptionNumber).FirstOrDefaultAsync(ct);
        await tasks.OpenOnceAsync(new AutomaticTask(
            visit.FacilityId, TaskTypes.PharmacyDispense, TaskTypes.VisitSource, reference, visit.PatientId, visit.DepartmentId,
            Description: number is null ? $"Visit {visit.VisitNumber}" : $"Prescription {number}"), ct);
    }
}

/// <summary>
/// A consultation note signed concludes the consultation only where the facility does not enforce the out-patient steps; where
/// it does, the consultation is over once it has its outcome (<see cref="VisitConsultationConcludedTaskHandler"/>), as the
/// visit's journey shows it. A prescription signed first has opened the dispensing; without one the patient goes on to the bill.
/// </summary>
internal sealed class EncounterSignedTaskHandler(HospitalDbContext db, ISettingsService settings, OutpatientJourneyService journey, TaskAutomation tasks)
    : IDomainEventHandler<EncounterSigned>
{
    public async Task HandleAsync(EncounterSigned e, CancellationToken ct)
    {
        if (e.VisitId is not { } visitId || e.AdmissionId is not null || e.Type == EncounterType.InPatient
            || await OutpatientJourneyRules.MandatoryAsync(settings, e.FacilityId, ct))
        {
            return;
        }

        var reference = JourneySteps.Reference(visitId);
        await tasks.CompleteAsync(TaskTypes.OpdConsultation, reference, "Consultation concluded.", ct);
        if (await tasks.FindAsync(TaskTypes.PharmacyDispense, reference, ct) is null)
        {
            await JourneySteps.OpenSettlementAsync(db, journey, tasks, visitId, ct);
        }
    }
}

/// <summary>The visit's pharmacy resolved: "Dispense medicines" closes and the patient goes on to the bill.</summary>
internal sealed class VisitPharmacyResolvedTaskHandler(HospitalDbContext db, OutpatientJourneyService journey, TaskAutomation tasks)
    : IDomainEventHandler<VisitPharmacyResolved>
{
    public async Task HandleAsync(VisitPharmacyResolved e, CancellationToken ct)
    {
        await tasks.CompleteAsync(TaskTypes.PharmacyDispense, JourneySteps.Reference(e.VisitId),
            "Every prescription of the visit dispensed, or what was left accounted for.", ct);
        await JourneySteps.OpenSettlementAsync(db, journey, tasks, e.VisitId, ct);
    }
}

/// <summary>The visit's consultation bill settled: "Settle bill" closes. A pharmacy invoice is settled at the pharmacy's counter, with no task.</summary>
internal sealed class VisitBillSettledTaskHandler(TaskAutomation tasks) : IDomainEventHandler<VisitBillSettled>
{
    public async Task HandleAsync(VisitBillSettled e, CancellationToken ct)
    {
        if (e.Bill != OutpatientBill.Consultation)
        {
            return;
        }

        await tasks.CompleteAsync(TaskTypes.BillingSettle, JourneySteps.Reference(e.VisitId), JourneySteps.Note(e.Settlement == VisitBillSettlement.OnPayerCredit
            ? $"Bill {e.DocumentNumber} settled, the payer's share on credit."
            : $"Bill {e.DocumentNumber} paid."), ct);
    }
}

/// <summary>
/// A pending step let go by someone allowed to: its task is cancelled with the reason, and the patient moves on as the step's
/// doing would move them (the consultation after the vitals, the bill after the consultation or the pharmacy).
/// </summary>
internal sealed class VisitJourneyHoldOverriddenTaskHandler(HospitalDbContext db, OutpatientJourneyService journey, TaskAutomation tasks)
    : IDomainEventHandler<VisitJourneyHoldOverridden>
{
    public async Task HandleAsync(VisitJourneyHoldOverridden e, CancellationToken ct)
    {
        var reference = JourneySteps.Reference(e.VisitId);
        var reason = JourneySteps.Note($"Let go by an override: {e.Reason}");
        switch (e.Step)
        {
            case OutpatientStep.Vitals:
                await tasks.CancelAsync(TaskTypes.OpdVitals, reference, reason, ct);
                await JourneySteps.OpenConsultationAsync(db, tasks, e.VisitId, ct);
                break;
            case OutpatientStep.Consultation:
                await tasks.CancelAsync(TaskTypes.OpdConsultation, reference, reason, ct);
                await JourneySteps.OpenSettlementAsync(db, journey, tasks, e.VisitId, ct);
                break;
            case OutpatientStep.Pharmacy:
                await tasks.CancelAsync(TaskTypes.PharmacyDispense, reference, reason, ct);
                await JourneySteps.OpenSettlementAsync(db, journey, tasks, e.VisitId, ct);
                break;
            case OutpatientStep.ConsultationBill:
                await tasks.CancelAsync(TaskTypes.BillingSettle, reference, reason, ct);
                break;
        }
    }
}

/// <summary>
/// A visit completed where the facility enforces the steps has none left (each is done, not needed or let go), so a task still
/// open is stale (a consultation fee waived, say) and is cancelled. Where the steps are not enforced, the doctor's finish
/// completes the visit while the pharmacy and the bill are still ahead, and their tasks stay.
/// </summary>
internal sealed class VisitCompletedTaskHandler(ISettingsService settings, TaskAutomation tasks) : IDomainEventHandler<VisitCompleted>
{
    public async Task HandleAsync(VisitCompleted e, CancellationToken ct)
    {
        if (await OutpatientJourneyRules.MandatoryAsync(settings, e.FacilityId, ct))
        {
            await tasks.CancelOpenAsync(TaskTypes.VisitSource, JourneySteps.Reference(e.VisitId), "The visit was completed.", ct);
        }
    }
}

internal sealed class VisitCancelledTaskHandler(TaskAutomation tasks) : IDomainEventHandler<VisitCancelled>
{
    public Task HandleAsync(VisitCancelled e, CancellationToken ct) =>
        tasks.CancelOpenAsync(TaskTypes.VisitSource, JourneySteps.Reference(e.VisitId), "The visit was cancelled.", ct);
}
