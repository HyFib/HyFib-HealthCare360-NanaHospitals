using System.Globalization;

namespace HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;

public enum DietOrderStatus
{
    Active = 0,
    Stopped,
    Completed,
}

public enum DietOrderSource
{
    Doctor = 0,
    Dietitian,
    Nurse,

    /// <summary>Created from a clinical order (ServiceOrderPlaced, category Dietary).</summary>
    ClinicalOrder,
}

/// <summary>Food preference, which Indian hospital kitchens plan and cook separately.</summary>
public enum FoodPreference
{
    Vegetarian = 0,
    NonVegetarian,
    Eggetarian,
    Jain,
}

/// <summary>
/// A patient's diet prescription for an admission (DIET-01). One order is in force per admission on any day: a new order
/// supersedes the previous one from its first day, and ends before a change already scheduled after it
/// (<see cref="DietSchedule"/>), so the kitchen never receives two diets for the same patient. Orders created from
/// clinical orders without an exact diet match, or without known preferences, are flagged for the dietitian's review.
/// </summary>
public sealed class DietOrder : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid AdmissionId { get; set; }
    public Guid PatientId { get; set; }
    public Guid DietTypeId { get; set; }
    public FoodPreference Preference { get; set; }
    public List<string> Restrictions { get; set; } = [];
    public string? AllergyNotes { get; set; }
    public string? Instructions { get; set; }
    public int? FluidRestrictionMl { get; set; }
    public int? CalorieTargetKcal { get; set; }
    public MealSlot MealSlots { get; set; } = Dietary.MealSlots.Standard;
    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public DietOrderStatus Status { get; set; }
    public DietOrderSource Source { get; set; }
    public Guid? ServiceOrderItemId { get; set; }
    public Guid? OrderedByPractitionerId { get; set; }
    public string? OrderedByName { get; set; }
    public bool NeedsReview { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset? StoppedAt { get; set; }
    public Guid? StoppedBy { get; set; }
    public string? StopReason { get; set; }

    /// <summary>
    /// Whether the order is in force on <paramref name="date"/>: active, started, and not past the end date a later order
    /// set when it replaced this one. The meal plan, the diet change and the hourly job all decide by this.
    /// </summary>
    public bool IsEffectiveOn(DateOnly date) => Status == DietOrderStatus.Active && StartDate <= date && (EndDate is null || EndDate >= date);

    /// <summary>Stops the order now: the meals still to come today are no longer served under it.</summary>
    public Result Stop(Guid? userId, string reason, DateOnly lastDate, DateTimeOffset now)
    {
        // An order a later one replaced has ended once its last day has passed, though the hourly job may not have closed it yet.
        if (Status != DietOrderStatus.Active || EndDate < lastDate)
        {
            return Error.Rule("diet.not_active", "This diet order is no longer active.");
        }

        Close(DietOrderStatus.Stopped, lastDate, reason.Trim(), userId, now);
        return Result.Success();
    }

    /// <summary>
    /// Why an order a new one replaced from <paramref name="newStart"/> stopped, or stops (<see cref="Supersede"/>); also
    /// how the orders a cancelled clinical diet order replaced are found again (<see cref="DietSchedule.Restore"/>).
    /// </summary>
    public static string SupersededReason(DateOnly newStart) =>
        string.Create(CultureInfo.InvariantCulture, $"Superseded by a new diet order from {newStart:dd-MM-yyyy}.");

    /// <summary>
    /// A new order for the same admission replaces this one from <paramref name="newStart"/>. A change from a later day
    /// leaves this order in force until the day before: it stays active with that end date, so the rest of today's meals
    /// are served as ordered and the hourly meal plan, which plans only the orders in force, keeps them too. It is closed
    /// once that day has passed (<see cref="CloseIfEnded"/>). A change from today closes it now, and so does one replacing
    /// an order that has not started yet: it never starts. A new order is fitted in with <see cref="DietSchedule.Fit"/>,
    /// which lets only nil by mouth replace a change scheduled on or after its first day; any other order ends before it.
    /// </summary>
    public void Supersede(DateOnly newStart, DateOnly today, DateTimeOffset now)
    {
        if (Status != DietOrderStatus.Active)
        {
            return;
        }

        var lastDate = newStart.AddDays(-1);
        if (EndDate is { } end && end <= lastDate)
        {
            // Already replaced from an earlier day than this one: that change stands.
            CloseIfEnded(today, now);
            return;
        }

        var reason = SupersededReason(newStart);
        if (lastDate >= today && lastDate >= StartDate)
        {
            EndDate = lastDate;
            StopReason = reason;
            return;
        }

        Close(DietOrderStatus.Stopped, lastDate, reason, null, now);
    }

    /// <summary>
    /// Ends this order the day before a diet change scheduled from <paramref name="changeStart"/>, which still starts then
    /// (<see cref="DietSchedule.Fit"/>). The order stays active, and in force, until that day.
    /// </summary>
    public void EndBefore(DateOnly changeStart)
    {
        EndDate = changeStart.AddDays(-1);
        StopReason = string.Create(CultureInfo.InvariantCulture, $"Ends before the diet change scheduled from {changeStart:dd-MM-yyyy}.");
    }

    /// <summary>
    /// The change this order was to end before was withdrawn before its first day (<see cref="DietSchedule.Withdraw"/>): the
    /// order stays in force until the next change still scheduled (<paramref name="nextChange"/>), or with no end, as it was
    /// written.
    /// </summary>
    public void Reopen(DateOnly? nextChange)
    {
        if (Status != DietOrderStatus.Active)
        {
            return;
        }

        if (nextChange is { } next)
        {
            EndBefore(next);
            return;
        }

        EndDate = null;
        StopReason = null;
    }

    /// <summary>
    /// The order that replaced this one was cancelled (a clinical diet order withdrawn by the clinician,
    /// <see cref="DietSchedule.Restore"/>): this one is in force again, until the next change still scheduled
    /// (<paramref name="nextChange"/>) or with no end, and waits for the dietitian's review, as the stay's diet changed
    /// without a dietitian deciding it.
    /// </summary>
    public void Reinstate(DateOnly? nextChange)
    {
        if (Status != DietOrderStatus.Stopped)
        {
            return;
        }

        Status = DietOrderStatus.Active;
        StoppedAt = null;
        StoppedBy = null;
        NeedsReview = true;
        ReviewedAt = null;
        ReviewedBy = null;
        EndDate = null;
        StopReason = null;
        if (nextChange is { } next)
        {
            EndBefore(next);
        }
    }

    /// <summary>
    /// Closes an order whose last day, set when a later order replaced it (<see cref="Supersede"/>), has passed. True when
    /// it was closed. Its end date and the reason stay as they were.
    /// </summary>
    public bool CloseIfEnded(DateOnly today, DateTimeOffset now)
    {
        if (Status != DietOrderStatus.Active || EndDate is not { } end || end >= today)
        {
            return false;
        }

        Status = DietOrderStatus.Stopped;
        StoppedAt = now;
        StopReason ??= "Ended on its last day.";
        return true;
    }

    public void CompleteOnDischarge(DateOnly dischargeDate, DateTimeOffset now)
    {
        if (Status != DietOrderStatus.Active)
        {
            return;
        }

        // Replaced by a later order before the discharge: it ended then, and was not completed by it.
        if (!CloseIfEnded(dischargeDate, now))
        {
            Close(DietOrderStatus.Completed, dischargeDate, "Patient discharged.", null, now);
        }
    }

    public Result MarkReviewed(Guid? userId, DateTimeOffset now)
    {
        if (!NeedsReview)
        {
            return Error.Rule("diet.no_review", "This diet order does not need a review.");
        }

        NeedsReview = false;
        ReviewedAt = now;
        ReviewedBy = userId;
        return Result.Success();
    }

    private void Close(DietOrderStatus status, DateOnly lastDate, string reason, Guid? userId, DateTimeOffset now)
    {
        // Closing never moves an end a later order set to a later day.
        var end = EndDate is { } set && set < lastDate ? set : lastDate;
        Status = status;
        EndDate = end < StartDate ? StartDate : end;
        StoppedAt = now;
        StoppedBy = userId;
        StopReason = reason;
    }
}
