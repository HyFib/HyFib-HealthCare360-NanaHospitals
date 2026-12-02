namespace HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;

/// <summary>
/// How a stay's diet orders follow one another (DIET-01). An order is written without an end: it is in force from its first
/// day until the day before the next order starts. A new order replaces the orders that start before it from its first day
/// (<see cref="DietOrder.Supersede"/>), and never a change already scheduled after its first day: it ends the day before
/// that change, which still starts then, so "nil by mouth from the day of surgery" is not lost to a diet ordered today.
/// A new order from the very day a change is scheduled would replace that change without anyone deciding so: the caller
/// refuses it (<see cref="ScheduledOn"/>). A change withdrawn before its first day gives its days back to the order it was
/// to replace (<see cref="Withdraw"/>).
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
    /// have started or start before it are replaced from its first day, and it ends the day before the first change
    /// scheduled after its first day. An order from the day a change is scheduled is refused before (<see cref="ScheduledOn"/>).
    /// </summary>
    public static void Fit(IReadOnlyCollection<DietOrder> stay, DietOrder order, DateOnly today, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(order);
        var others = stay.Where(o => !ReferenceEquals(o, order)).ToList();
        foreach (var replaced in others.Where(o => o.StartDate < order.StartDate || o.StartDate <= today))
        {
            replaced.Supersede(order.StartDate, today, now);
        }

        if (NextChange(others, order.StartDate, today) is { } next)
        {
            order.EndBefore(next.StartDate);
        }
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
}
