using System.Globalization;

namespace HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;

/// <summary>An active diet order as the planner needs it, with the patient's current ward and bed.</summary>
public sealed record DietForPlanning(
    Guid DietOrderId,
    Guid AdmissionId,
    Guid PatientId,
    Guid FacilityId,
    Guid DietTypeId,
    string DietCode,
    string DietName,
    bool IsNilByMouth,
    MealSlot Slots,
    FoodPreference Preference,
    IReadOnlyList<string> Restrictions,
    string? AllergyNotes,
    string? Instructions,
    Guid? WardId,
    string? BedLabel);

/// <summary>A planned meal as the planner needs it, with the ward and bed it is to be taken to.</summary>
/// <remarks><paramref name="CancelledForDietChange"/>: cancelled because its order changed or stopped (<see cref="PlannedMeal.DietChangedReason"/>), not on discharge.</remarks>
public sealed record PlannedMealSnapshot(
    Guid Id, Guid DietOrderId, Guid AdmissionId, DateOnly PlanDate, MealSlot Slot, MealDeliveryStatus Status, Guid? WardId = null, string? BedLabel = null,
    bool CancelledForDietChange = false);

public sealed record MealToAdd(DietForPlanning Diet, MealSlot Slot);

/// <summary>
/// A meal cancelled when its order changed or stopped, planned again: the order is in force for that round once more (a
/// change withdrawn before its day, or a clinical diet order cancelled). The meal keeps its row, one per order and round.
/// </summary>
public sealed record MealToRestore(Guid MealId, DietForPlanning Diet, MealSlot Slot);

/// <summary>A planned meal to be taken to the patient's new ward and bed.</summary>
public sealed record MealMove(Guid MealId, Guid? WardId, string? BedLabel);

public sealed record MealPlanChanges(IReadOnlyList<MealToAdd> ToAdd, IReadOnlyList<Guid> ToCancel, IReadOnlyList<MealMove> ToMove)
{
    public IReadOnlyList<MealToRestore> ToRestore { get; init; } = [];

    public bool IsEmpty => ToAdd.Count == 0 && ToCancel.Count == 0 && ToMove.Count == 0 && ToRestore.Count == 0;
}

/// <summary>
/// Ward-wise meal planning (DIET-02). Reconciling a day's plan with the diet orders in force is idempotent, so the plan can
/// be regenerated at any time: meals still to be served are added, planned meals whose order stopped or no longer covers
/// that round are cancelled (a switch to nil-by-mouth cancels the next meal immediately), meals still to be served go to
/// the ward and bed the patient is in now, served meals are never touched, and nothing is added for a round whose service
/// time has passed. A round an order already had is not planned twice: a meal cancelled on discharge stays cancelled, and
/// one cancelled because its order changed is planned again only if that order is in force for the round once more.
/// </summary>
public static class MealPlanner
{
    public static MealPlanChanges Reconcile(
        DateOnly planDate, IReadOnlyCollection<DietForPlanning> diets, IReadOnlyCollection<PlannedMealSnapshot> existing, DateTimeOffset now)
    {
        var active = diets.GroupBy(d => d.DietOrderId).ToDictionary(g => g.Key, g => g.First());
        var toCancel = existing
            .Where(m => m.PlanDate == planDate && IsCancellable(m, now)
                        && (!active.TryGetValue(m.DietOrderId, out var diet) || diet.IsNilByMouth || !MealSlots.Contains(diet.Slots, m.Slot)))
            .Select(m => m.Id)
            .ToHashSet();

        // A meal planned before the patient moved would otherwise be taken to the old bed, and to whoever lies in it now.
        var toMove = existing
            .Where(m => m.PlanDate == planDate && IsCancellable(m, now) && !toCancel.Contains(m.Id))
            .Select(m => (Meal: m, Diet: active[m.DietOrderId]))
            .Where(x => x.Diet.WardId is not null
                        && (x.Meal.WardId != x.Diet.WardId || !string.Equals(x.Meal.BedLabel, x.Diet.BedLabel, StringComparison.Ordinal)))
            .Select(x => new MealMove(x.Meal.Id, x.Diet.WardId, x.Diet.BedLabel))
            .ToList();

        var toAdd = new List<MealToAdd>();
        var toRestore = new List<MealToRestore>();
        foreach (var diet in active.Values.Where(d => !d.IsNilByMouth))
        {
            foreach (var slot in MealSlots.Split(diet.Slots))
            {
                if (MealSlots.ServedAt(planDate, slot) <= now)
                {
                    continue;
                }

                // One meal per patient per round, and one row per order and round.
                var own = existing.FirstOrDefault(m => m.PlanDate == planDate && m.Slot == slot && m.DietOrderId == diet.DietOrderId);
                var roundTaken = existing.Any(m => m.PlanDate == planDate && m.Slot == slot && m.DietOrderId != diet.DietOrderId && m.AdmissionId == diet.AdmissionId
                                                   && m.Status != MealDeliveryStatus.Cancelled && !toCancel.Contains(m.Id))
                                 || toAdd.Any(a => a.Diet.AdmissionId == diet.AdmissionId && a.Slot == slot)
                                 || toRestore.Any(r => r.Diet.AdmissionId == diet.AdmissionId && r.Slot == slot);
                if (roundTaken)
                {
                    continue;
                }

                if (own is null)
                {
                    toAdd.Add(new MealToAdd(diet, slot));
                }
                else if (own.Status == MealDeliveryStatus.Cancelled && own.CancelledForDietChange)
                {
                    toRestore.Add(new MealToRestore(own.Id, diet, slot));
                }
            }
        }

        return new MealPlanChanges(toAdd, toCancel.ToList(), toMove) { ToRestore = toRestore };
    }

    /// <summary>Planned meals to cancel from <paramref name="from"/> on (discharge): rounds already served stay as they are.</summary>
    public static IReadOnlyList<Guid> CancelFrom(IEnumerable<PlannedMealSnapshot> meals, DateTimeOffset from) => StillToServe(meals, from);

    /// <summary>
    /// Planned meals still to be served after <paramref name="from"/>: those a move to another bed then takes along. A
    /// round served before the move, or still marked planned though its time has passed, stays where the patient was.
    /// </summary>
    public static IReadOnlyList<Guid> StillToServe(IEnumerable<PlannedMealSnapshot> meals, DateTimeOffset from) =>
        meals.Where(m => IsCancellable(m, from)).Select(m => m.Id).ToList();

    private static bool IsCancellable(PlannedMealSnapshot meal, DateTimeOffset now) =>
        meal.Status == MealDeliveryStatus.Planned && MealSlots.ServedAt(meal.PlanDate, meal.Slot) > now;
}

/// <summary>Idempotency key of a daily diet charge: "{dietOrderId}:{yyyy-MM-dd}" (SourceModule "supportservices.diet").</summary>
public static class DietChargeKeys
{
    public const string Source = "supportservices.diet";

    public static string For(Guid dietOrderId, DateOnly date) =>
        string.Create(CultureInfo.InvariantCulture, $"{dietOrderId:D}:{date:yyyy-MM-dd}");
}
