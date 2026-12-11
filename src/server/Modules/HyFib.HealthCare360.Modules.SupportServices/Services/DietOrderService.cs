using System.Globalization;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;
using HyFib.HealthCare360.Modules.SupportServices.Features.Dietary;

namespace HyFib.HealthCare360.Modules.SupportServices.Services;

/// <summary>
/// Diet orders from doctors, dietitians and nurses (DIET-01) and from clinical orders. A new order supersedes the
/// admission's current one from its first day and today's (and an already planned tomorrow's) meal plan is reconciled in
/// the same transaction, so a switch to nil-by-mouth before surgery cancels the next meal immediately, while a change
/// from tomorrow leaves the rest of today's meals as they were. A change already scheduled is never lost to a later
/// feeding order (<see cref="DietSchedule"/>): an order before it ends the day before it, one from its day is refused, and a
/// change withdrawn before its day gives the days back to the diet it was to replace. Nil by mouth replaces the changes
/// scheduled after it, and waits for the dietitian's review.
/// </summary>
public sealed class DietOrderService(HospitalDbContext db, MealPlanService mealPlans, PatientAccessGuard guard, ICurrentUser currentUser, TimeProvider time)
{
    public async Task<Result<DietOrderDto>> CreateAsync(CreateDietOrderRequest request, CancellationToken ct)
    {
        var admission = await db.Set<Admission>().AsNoTracking()
            .Where(a => a.Id == request.AdmissionId)
            .Select(a => new { a.Id, a.FacilityId, a.PatientId, a.Status })
            .FirstOrDefaultAsync(ct);
        if (admission is null)
        {
            return Error.NotFound(nameof(Admission), request.AdmissionId);
        }

        if (admission.Status is not (AdmissionStatus.Admitted or AdmissionStatus.DischargeInitiated))
        {
            return Error.Rule("diet.admission_closed", "Diet orders can be written only for admitted patients.");
        }

        var dietType = await db.Set<DietType>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == request.DietTypeId && d.IsActive, ct);
        if (dietType is null)
        {
            return Error.Field("dietTypeId", "Choose an active diet.");
        }

        var (source, orderedBy) = await PrescriberAsync(request.OrderedByPractitionerId, ct);
        var now = time.GetUtcNow();
        var today = time.Today();
        var start = request.StartDate is { } s && s > today ? s : today;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var current = await db.Set<DietOrder>().Where(o => o.AdmissionId == admission.Id && o.Status == DietOrderStatus.Active).ToListAsync(ct);

        // A change already scheduled from that day would be replaced without anyone deciding so ("nil by mouth from the
        // day of surgery" lost to a diet ordered for the same day): it is withdrawn first, on purpose, or the day changed.
        // Nil by mouth replaces it, as it replaces every change scheduled after it (below).
        if (!dietType.IsNilByMouth && DietSchedule.ScheduledOn(current, start, today) is { } scheduled)
        {
            var scheduledDiet = await db.Set<DietType>().AsNoTracking().Where(t => t.Id == scheduled.DietTypeId).Select(t => t.Name).FirstOrDefaultAsync(ct);
            return Error.Rule("diet.change_scheduled", string.Create(CultureInfo.InvariantCulture,
                $"A change to {scheduledDiet ?? "another diet"} is already scheduled from {start:dd-MM-yyyy}. ")
                + "Withdraw that change first if this order is to replace it, or start this one on another day.");
        }

        var order = new DietOrder
        {
            FacilityId = admission.FacilityId,
            AdmissionId = admission.Id,
            PatientId = admission.PatientId,
            DietTypeId = dietType.Id,
            Preference = request.Preference,
            Restrictions = (request.Restrictions ?? []).Select(r => r.Trim()).Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            AllergyNotes = Clean(request.AllergyNotes),
            Instructions = Clean(request.Instructions),
            FluidRestrictionMl = request.FluidRestrictionMl,
            CalorieTargetKcal = request.CalorieTargetKcal,
            MealSlots = request.MealSlots ?? dietType.DefaultMealSlots,
            StartDate = start,
            Status = DietOrderStatus.Active,
            Source = source,
            OrderedByPractitionerId = request.OrderedByPractitionerId ?? currentUser.PractitionerId,
            OrderedByName = orderedBy ?? currentUser.DisplayName,
        };

        // It replaces the orders before it from its first day, and ends the day before a change scheduled after it. Nil by
        // mouth replaces the changes scheduled after it too, so the patient is not fed when one comes due, and the dietitian
        // then plans the feeding again.
        if (DietSchedule.Fit(current, order, today, now, dietType.IsNilByMouth).Count > 0)
        {
            order.NeedsReview = true;
        }

        db.Add(order);
        await db.SaveChangesAsync(ct);

        await mealPlans.ReplanAdmissionAsync(admission.Id, now, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await GetAsync(order.Id, ct);
    }

    public async Task<Result<DietOrderDto>> StopAsync(Guid orderId, string reason, CancellationToken ct)
    {
        var order = await db.Set<DietOrder>().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
        {
            return Error.NotFound("Diet order", orderId);
        }

        var now = time.GetUtcNow();
        var today = time.Today();
        var stay = await db.Set<DietOrder>().Where(o => o.AdmissionId == order.AdmissionId && o.Status == DietOrderStatus.Active).ToListAsync(ct);
        var stopped = order.Stop(currentUser.UserId, reason, today, now);
        if (stopped.IsFailure)
        {
            return stopped.Error!;
        }

        // A change withdrawn before its day: the diet it was to replace stays in force on the days it would have had, until
        // the next change still scheduled. Without that, the stay had no diet, and no meals, from the withdrawn change's day.
        DietSchedule.Withdraw(stay, order, today);

        // Another order of the stay may still be in force today (one this order was to replace from tomorrow): its meals stay.
        await mealPlans.ReplanAdmissionAsync(order.AdmissionId, now, ct);
        await db.SaveChangesAsync(ct);
        return await GetAsync(order.Id, ct);
    }

    public async Task<Result<DietOrderDto>> ReviewAsync(Guid orderId, CancellationToken ct)
    {
        var order = await db.Set<DietOrder>().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
        {
            return Error.NotFound("Diet order", orderId);
        }

        var reviewed = order.MarkReviewed(currentUser.UserId, time.GetUtcNow());
        if (reviewed.IsFailure)
        {
            return reviewed.Error!;
        }

        await db.SaveChangesAsync(ct);
        return await GetAsync(order.Id, ct);
    }

    public async Task<Result<DietOrderDto>> GetAsync(Guid orderId, CancellationToken ct)
    {
        var order = (await DtosAsync(db.Set<DietOrder>().AsNoTracking().Where(o => o.Id == orderId), ct)).FirstOrDefault();
        return order is null ? Error.NotFound("Diet order", orderId) : order;
    }

    internal async Task<List<DietOrderDto>> DtosAsync(IQueryable<DietOrder> orders, CancellationToken ct)
    {
        var rows = await (
                from o in orders
                join t in db.Set<DietType>() on o.DietTypeId equals t.Id
                join a in db.Set<Admission>() on o.AdmissionId equals a.Id
                join p in db.Set<Patient>() on o.PatientId equals p.Id
                join w in db.Set<Ward>() on a.WardId equals w.Id into wards
                from w in wards.DefaultIfEmpty()
                join b in db.Set<Bed>() on a.BedId equals b.Id into beds
                from b in beds.DefaultIfEmpty()
                orderby o.CreatedAt descending
                select new
                {
                    Order = o,
                    t.Code,
                    t.Name,
                    a.AdmissionNumber,
                    p.Uhid,
                    p.FullName,
                    WardName = w != null ? w.Name : null,
                    BedLabel = b != null ? b.Label : null,
                })
            .Take(500)
            .ToListAsync(ct);

        // A restricted (VIP) patient the user may not open shows as initials, as patient search does (R-3): the dietitian
        // and the kitchen serve the diet by the bed, the UHID and the diet, which stay.
        var hidden = await guard.HiddenNamesAsync(rows.Select(r => r.Order.PatientId).Distinct(), ct);
        return rows.Select(r => new DietOrderDto(
                r.Order.Id, r.Order.AdmissionId, r.AdmissionNumber, r.Order.PatientId, r.Uhid, hidden.Contains(r.Order.PatientId) ? PatientNames.Restricted(r.FullName) : r.FullName, r.WardName, r.BedLabel, r.Order.DietTypeId,
                r.Code, r.Name, r.Order.Preference, r.Order.Restrictions, r.Order.AllergyNotes, r.Order.Instructions, r.Order.FluidRestrictionMl,
                r.Order.CalorieTargetKcal, r.Order.MealSlots, MealSlots.Split(r.Order.MealSlots), r.Order.StartDate, r.Order.EndDate, r.Order.Status,
                r.Order.Source, r.Order.OrderedByName, r.Order.NeedsReview, r.Order.CreatedAt, r.Order.StoppedAt, r.Order.StopReason))
            .ToList();
    }

    /// <summary>Who ordered the diet: dietitians and nurses are told apart from doctors by their practitioner record.</summary>
    private async Task<(DietOrderSource Source, string? Name)> PrescriberAsync(Guid? practitionerId, CancellationToken ct)
    {
        var id = practitionerId ?? currentUser.PractitionerId;
        if (id is null)
        {
            return (DietOrderSource.Nurse, currentUser.DisplayName);
        }

        var practitioner = await db.Set<Practitioner>().AsNoTracking().Where(p => p.Id == id).Select(p => new { p.Kind, p.DisplayName }).FirstOrDefaultAsync(ct);
        return practitioner?.Kind switch
        {
            PractitionerKind.Dietitian => (DietOrderSource.Dietitian, practitioner.DisplayName),
            PractitionerKind.Nurse => (DietOrderSource.Nurse, practitioner.DisplayName),
            null => (DietOrderSource.Nurse, currentUser.DisplayName),
            _ => (DietOrderSource.Doctor, practitioner.DisplayName),
        };
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
