namespace HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;

/// <summary>
/// How a stay's diet orders follow one another (DIET-01). An order is written without an end: it is in force from its first
/// day until the day before the next order starts. A new order replaces the orders that start before it from its first day
/// (<see cref="DietOrder.Supersede"/>). A change already scheduled after its first day is not replaced by an order that
/// feeds the patient: that order ends the day before the change, which still starts then, so "nil by mouth from the day of
/// surgery" is not lost to a diet ordered today. Nil by mouth is the other way round: it replaces the changes scheduled on
/// or after its first day too (they never start), so a patient kept fasting is not fed when a change ordered earlier comes
/// due; the dietitian then plans the feeding again. A feeding order from the very day a change is scheduled would replace
/// that change without anyone deciding so: the caller refuses it (<see cref="ScheduledOn"/>). A change withdrawn before its
/// first day gives its days back to the order it was to replace (<see cref="Withdraw"/>), and a cancelled clinical diet
/// order gives the stay back the orders it replaced (<see cref="Restore"/>).
/// </summary>
public static class DietSchedule
{
    /// <summary>The stay's change scheduled to start on <paramref name="start"/>, a day after today, if there is one.</summary>
    public static DietOrder? ScheduledOn(IEnumerable<DietOrder> stay, DateOnly start, DateOnly today) =>
        stay.FirstOrDefault(o => o.Status == DietOrderStatus.Active && o.StartDate > today && o.StartDate == start);

    /// <summary>The stay's first change scheduled after <paramref name="after"/> and after today, if there is one.</summary>
    public static DietOrder? NextChange(IEnumerable<DietOrder> stay, DateOnly after, DateOnly today) =>
        stay.Where(o => o.Status == DietOrderStatus.Active && o.StartDate > today && o.StartDate > after).MinBy(o => o.StartDate);

    /// <summary>
    /// Fits a new <paramref name="order"/> in among the stay's active orders (<paramref name="stay"/>, without it): those that
    /// have started or start before it are replaced from its first day. A feeding order ends the day before the first change
    /// scheduled after its first day; a feeding order from the day a change is scheduled is refused before
    /// (<see cref="ScheduledOn"/>). Nil by mouth (<paramref name="nilByMouth"/>) replaces the changes scheduled on or after
    /// its first day as well, which never start; they are returned, and the caller has the dietitian review the order.
    /// </summary>
    public static IReadOnlyList<DietOrder> Fit(IReadOnlyCollection<DietOrder> stay, DietOrder order, DateOnly today, DateTimeOffset now, bool nilByMouth = false)
    {
        ArgumentNullException.ThrowIfNull(order);
        var others = stay.Where(o => !ReferenceEquals(o, order)).ToList();
        var supplanted = nilByMouth
            ? others.Where(o => o.Status == DietOrderStatus.Active && o.StartDate > today && o.StartDate >= order.StartDate).ToList()
            : [];
        foreach (var replaced in others.Where(o => o.StartDate < order.StartDate || o.StartDate <= today).Concat(supplanted))
        {
            replaced.Supersede(order.StartDate, today, now);
        }

        if (!nilByMouth && NextChange(others, order.StartDate, today) is { } next)
        {
            order.EndBefore(next.StartDate);
        }

        return supplanted;
    }

    /// <summary>
    /// A change withdrawn (stopped) before its first day: the order it was to replace, which ends the day before it, stays in
    /// force until the next change still scheduled, or with no end. Returns the orders given their days back; none when the
    /// change had already started.
    /// </summary>
    public static IReadOnlyList<DietOrder> Withdraw(IReadOnlyCollection<DietOrder> stay, DietOrder withdrawn, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(withdrawn);
        if (withdrawn.StartDate <= today)
        {
            return [];
        }

        var lastDay = withdrawn.StartDate.AddDays(-1);
        var others = stay.Where(o => !ReferenceEquals(o, withdrawn) && o.Status == DietOrderStatus.Active).ToList();
        var reopened = others.Where(o => o.EndDate == lastDay).ToList();
        foreach (var order in reopened)
        {
            order.Reopen(NextChange(others, order.StartDate, today)?.StartDate);
        }

        return reopened;
    }

    /// <summary>
    /// A clinical diet order <paramref name="cancelled"/> by the clinician: the orders it replaced when it was written are in
    /// force again, as they would have been without it, each until the next change still scheduled, and they wait for the
    /// dietitian's review (<see cref="DietOrder.Reinstate"/>). Without this the stay had no diet, and no meals, once the
    /// clinical order was cancelled. They are the orders it closed in the save that wrote it: stopped with its reason, and
    /// last changed at the moment it was created. Returns them; none when it replaced nothing.
    /// </summary>
    public static IReadOnlyList<DietOrder> Restore(IReadOnlyCollection<DietOrder> stay, DietOrder cancelled, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(cancelled);
        var reason = DietOrder.SupersededReason(cancelled.StartDate);
        var replaced = stay
            .Where(o => !ReferenceEquals(o, cancelled) && o.Status == DietOrderStatus.Stopped && o.StopReason == reason && o.UpdatedAt == cancelled.CreatedAt)
            .ToList();
        foreach (var order in replaced)
        {
            order.Reinstate(null);
        }

        var active = stay.Where(o => o.Status == DietOrderStatus.Active).ToList();
        foreach (var order in replaced)
        {
            if (NextChange(active, order.StartDate, today) is { } next)
            {
                order.EndBefore(next.StartDate);
            }
        }

        return replaced;
    }
}
