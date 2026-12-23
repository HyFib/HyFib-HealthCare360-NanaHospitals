using System.Linq.Expressions;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Ambulance;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Cssd;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Mortuary;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.SupportServices.Services;

// Handlers run inside the raising module's unit of work (before commit): they only stage changes, never save, and
// ignore events they cannot act on, so a dietary concern never blocks a clinical order, a discharge or a merge.

/// <summary>
/// A clinician's diet order (ServiceOrderPlaced, category Dietary) becomes the admission's diet order from today. The
/// service code is matched to a diet type ("DIET-DIABETIC" → DIABETIC); without a match the order starts as a normal diet
/// flagged for the dietitian, and preferences/allergies are carried over from the previous order when there is one. A
/// change already scheduled for a later day still starts then (<see cref="DietSchedule"/>): a feeding order ends the day
/// before it and is flagged for the dietitian, who confirms the change or withdraws it. Nil by mouth is the other way
/// round: it replaces the changes scheduled after it, which never start, so a patient made nil by mouth tonight is not
/// fed tomorrow on a soft diet ordered earlier; it is flagged so the dietitian plans the feeding again.
/// </summary>
internal sealed class DietServiceOrderPlacedHandler(HospitalDbContext db, MealPlanService mealPlans, TimeProvider time) : IDomainEventHandler<ServiceOrderPlaced>
{
    public async Task HandleAsync(ServiceOrderPlaced domainEvent, CancellationToken cancellationToken)
    {
        if (domainEvent.Category != ServiceCategory.Dietary || domainEvent.AdmissionId is not { } admissionId
            || await db.Set<DietOrder>().AnyAsync(o => o.ServiceOrderItemId == domainEvent.OrderItemId, cancellationToken))
        {
            return;
        }

        var admission = await db.Set<Admission>().AsNoTracking()
            .Where(a => a.Id == admissionId && (a.Status == AdmissionStatus.Admitted || a.Status == AdmissionStatus.DischargeInitiated))
            .Select(a => new { a.Id, a.FacilityId, a.PatientId })
            .FirstOrDefaultAsync(cancellationToken);
        if (admission is null)
        {
            return;
        }

        var candidates = DietCodes.Candidates(domainEvent.ServiceCode);
        var matched = await db.Set<DietType>().AsNoTracking()
            .Where(d => d.IsActive && candidates.Contains(d.Code))
            .FirstOrDefaultAsync(cancellationToken);
        var dietType = matched ?? await db.Set<DietType>().AsNoTracking().FirstOrDefaultAsync(d => d.IsActive && d.Code == DietCodes.Normal, cancellationToken);
        if (dietType is null)
        {
            return;
        }

        var now = time.GetUtcNow();
        var today = IndiaClock.LocalDate(now);
        var current = await db.Set<DietOrder>()
            .Where(o => o.AdmissionId == admissionId && o.Status == DietOrderStatus.Active)
            .OrderByDescending(o => o.CreatedAt)
            .ToListAsync(cancellationToken);
        var previous = current.FirstOrDefault();

        var instructions = string.IsNullOrWhiteSpace(domainEvent.ClinicalNotes) ? domainEvent.ServiceName : domainEvent.ClinicalNotes;
        var order = new DietOrder
        {
            FacilityId = admission.FacilityId,
            AdmissionId = admission.Id,
            PatientId = admission.PatientId,
            DietTypeId = dietType.Id,
            Preference = previous?.Preference ?? FoodPreference.Vegetarian,
            Restrictions = previous?.Restrictions.ToList() ?? [],
            AllergyNotes = previous?.AllergyNotes,
            Instructions = instructions.Length <= 500 ? instructions : instructions[..500],
            FluidRestrictionMl = previous?.FluidRestrictionMl,
            CalorieTargetKcal = previous?.CalorieTargetKcal,
            MealSlots = dietType.DefaultMealSlots,
            StartDate = today,
            Status = DietOrderStatus.Active,
            Source = DietOrderSource.ClinicalOrder,
            ServiceOrderItemId = domainEvent.OrderItemId,
            OrderedByPractitionerId = domainEvent.OrderingPractitionerId,
        };

        // A feeding order ends before a change scheduled for a later day, and the dietitian looks; nil by mouth replaces
        // those changes, and the dietitian plans the feeding again.
        var supplanted = DietSchedule.Fit(current, order, today, now, dietType.IsNilByMouth);
        order.NeedsReview = matched is null || previous is null || order.EndDate is not null || supplanted.Count > 0;
        db.Add(order);
        await mealPlans.ReplanAdmissionAsync(admission.Id, now, cancellationToken);
    }
}

/// <summary>
/// The clinical diet order was cancelled: its diet order stops and its meals not yet served are cancelled, and the orders
/// it replaced when it was written are in force again, flagged for the dietitian's review (<see cref="DietSchedule.Restore"/>).
/// Before, the stay was left with no diet, and no meals, until someone ordered one.
/// </summary>
internal sealed class DietServiceOrderCancelledHandler(HospitalDbContext db, MealPlanService mealPlans, TimeProvider time) : IDomainEventHandler<ServiceOrderCancelled>
{
    public async Task HandleAsync(ServiceOrderCancelled domainEvent, CancellationToken cancellationToken)
    {
        var order = await db.Set<DietOrder>()
            .FirstOrDefaultAsync(o => o.ServiceOrderItemId == domainEvent.OrderItemId && o.Status == DietOrderStatus.Active, cancellationToken);
        if (order is null)
        {
            return;
        }

        var now = time.GetUtcNow();
        var today = IndiaClock.LocalDate(now);
        var stay = await db.Set<DietOrder>().Where(o => o.AdmissionId == order.AdmissionId).ToListAsync(cancellationToken);
        var reason = $"Clinical order cancelled: {domainEvent.Reason}";

        // An order that has already ended (a later change in force) gives nothing back: the change stands.
        if (order.Stop(null, reason.Length <= 300 ? reason : reason[..300], today, now).IsSuccess)
        {
            DietSchedule.Restore(stay, order, today);
        }

        await mealPlans.ReplanAdmissionAsync(order.AdmissionId, now, cancellationToken);
    }
}

/// <summary>
/// A transfer (PatientTransferred): the patient's meals still to be served after the move go to the new ward and bed,
/// so the pantry does not take them to the old bed, whose next patient may be on another diet or allergic to them. Handled
/// again, it finds the meals already there. The hourly plan takes any meal planned before to where the patient is now
/// as well (<see cref="MealPlanner.Reconcile"/>).
/// </summary>
internal sealed class DietPatientTransferredHandler(MealPlanService mealPlans) : IDomainEventHandler<PatientTransferred>
{
    public Task HandleAsync(PatientTransferred domainEvent, CancellationToken cancellationToken) =>
        mealPlans.RelocateAsync(domainEvent.AdmissionId, domainEvent.ToBedId, domainEvent.ToWardId, domainEvent.TransferredAt, cancellationToken);
}

/// <summary>Discharge (DIET-01): the diet order completes and meals planned after the discharge time are cancelled.</summary>
internal sealed class DietPatientDischargedHandler(HospitalDbContext db, MealPlanService mealPlans, TimeProvider time) : IDomainEventHandler<PatientDischarged>
{
    public async Task HandleAsync(PatientDischarged domainEvent, CancellationToken cancellationToken)
    {
        var orders = await db.Set<DietOrder>()
            .Where(o => o.AdmissionId == domainEvent.AdmissionId && o.Status == DietOrderStatus.Active)
            .ToListAsync(cancellationToken);
        var now = time.GetUtcNow();
        orders.ForEach(o => o.CompleteOnDischarge(IndiaClock.LocalDate(domainEvent.DischargedAt), now));
        await mealPlans.CancelFromAsync(domainEvent.AdmissionId, domainEvent.DischargedAt, cancellationToken);
    }
}

/// <summary>
/// A cancelled admission needs no more meals: its diet order stops on the cancellation day and meals planned from the
/// cancellation time on are cancelled, so the kitchen stops preparing them and nothing more is charged.
/// </summary>
internal sealed class DietAdmissionCancelledHandler(HospitalDbContext db, MealPlanService mealPlans, TimeProvider time) : IDomainEventHandler<AdmissionCancelled>
{
    public async Task HandleAsync(AdmissionCancelled domainEvent, CancellationToken cancellationToken)
    {
        var orders = await db.Set<DietOrder>()
            .Where(o => o.AdmissionId == domainEvent.AdmissionId && o.Status == DietOrderStatus.Active)
            .ToListAsync(cancellationToken);
        var now = time.GetUtcNow();
        foreach (var order in orders)
        {
            order.Stop(null, "Admission cancelled.", IndiaClock.LocalDate(domainEvent.CancelledAt), now);
        }

        await mealPlans.CancelFromAsync(domainEvent.AdmissionId, domainEvent.CancelledAt, cancellationToken);
    }
}

/// <summary>Duplicate UHIDs merged: re-point this module's patient references to the surviving record, across facilities.</summary>
internal sealed class SupportServicesPatientsMergedHandler(HospitalDbContext db) : IDomainEventHandler<PatientsMerged>
{
    public async Task HandleAsync(PatientsMerged domainEvent, CancellationToken cancellationToken)
    {
        var from = domainEvent.SourcePatientId;
        var to = domainEvent.TargetPatientId;
        await RepointAsync<DietOrder>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<PlannedMeal>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<SetIssue>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<CanteenSale>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<RoomOrder>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);

        // The ambulance's trips and the mortuary's body record are the patient's (review of 4 December 2026): a death the
        // merge carries to the record kept (MergeCarryOver) has its body there too.
        await RepointAsync<AmbulanceTrip>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<BodyRecord>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
    }

    private async Task RepointAsync<T>(Expression<Func<T, bool>> predicate, Action<T> repoint, CancellationToken ct)
        where T : class
    {
        var rows = await db.Set<T>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(predicate).ToListAsync(ct);
        rows.ForEach(repoint);
    }
}
