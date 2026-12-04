using System.Globalization;

namespace HyFib.HealthCare360.Modules.Inpatient.Domain;

/// <summary>How bed days are counted for charging (facility setting <c>inpatient.bedDayPolicy</c>).</summary>
public enum BedDayPolicy
{
    /// <summary>A day is charged when the patient is in a bed at local midnight; a stay that crosses no midnight is charged one day.</summary>
    MidnightCensus = 0,

    /// <summary>
    /// Every calendar day (or part of one) from admission to discharge is charged, at the bed the patient ended the day in: a
    /// day is charged once it has ended, and the last day when the stay ends.
    /// </summary>
    CalendarDay,
}

/// <summary>
/// A period in one bed (UTC instants) with the per-day bed charge that applies to it, and whether the bed was in critical
/// care when the stay began there (<see cref="BedAssignment.IsCriticalCare"/>).
/// </summary>
public sealed record BedStay(DateTimeOffset From, DateTimeOffset? To, Guid? BedServiceItemId, Guid WardId, bool IsCriticalCare = false);

/// <summary>A chargeable bed day, the bed class (service item) to charge for it, and whether the bed was in critical care.</summary>
public sealed record BedDay(DateOnly Date, Guid? BedServiceItemId, Guid? WardId, bool IsCriticalCare = false);

/// <summary>
/// Works out which in-patient days are chargeable (IPB auto bed/nursing charges). Pure and deterministic so the hourly
/// job, the discharge flow and the tests always agree on the same days; the bed class of a day comes from the bed the
/// patient occupied at that day's census point, so transfers are priced correctly without any special handling.
/// </summary>
public static class BedDayCalculator
{
    /// <param name="admittedAt">Admission instant.</param>
    /// <param name="endedAt">Discharge instant, or the moment discharge is being processed; null while the stay continues
    /// (then only census points already passed are chargeable).</param>
    /// <param name="stays">Bed assignments of the admission.</param>
    /// <param name="asOf">Now.</param>
    /// <param name="policy">Counting policy.</param>
    public static IReadOnlyList<BedDay> DueDays(
        DateTimeOffset admittedAt, DateTimeOffset? endedAt, IReadOnlyList<BedStay> stays, DateTimeOffset asOf, BedDayPolicy policy)
    {
        var stop = endedAt is { } ended && ended < asOf ? ended : asOf;
        if (stop < admittedAt)
        {
            return [];
        }

        var first = IndiaClock.LocalDate(admittedAt);
        var last = IndiaClock.LocalDate(stop);
        var days = new List<BedDay>();

        for (var date = first; date <= last; date = date.AddDays(1))
        {
            var nextMidnight = IndiaClock.StartOfDayUtc(date.AddDays(1));
            if (policy == BedDayPolicy.MidnightCensus)
            {
                if (nextMidnight > stop)
                {
                    break;
                }

                days.Add(Day(date, stays, nextMidnight));
            }
            else
            {
                // A day still going on is not charged yet: priced now, it would keep the bed the patient happened to be in
                // when the job first ran, whatever bed they spend the rest of it in. The last day is charged as the stay ends.
                if (nextMidnight > stop && endedAt is null)
                {
                    break;
                }

                days.Add(Day(date, stays, nextMidnight < stop ? nextMidnight : stop));
            }
        }

        if (days.Count == 0 && endedAt is not null)
        {
            // Short stay that closed without crossing a midnight: charged as one day.
            days.Add(Day(first, stays, stop));
        }

        return days;
    }

    /// <summary>The bed occupied just before <paramref name="instant"/> (a transfer exactly at midnight counts for the next day).</summary>
    public static BedStay? StayAt(IReadOnlyList<BedStay> stays, DateTimeOffset instant) =>
        stays.Where(s => s.From < instant).OrderByDescending(s => s.From).FirstOrDefault()
        ?? stays.OrderBy(s => s.From).FirstOrDefault();

    private static BedDay Day(DateOnly date, IReadOnlyList<BedStay> stays, DateTimeOffset censusPoint)
    {
        var stay = StayAt(stays, censusPoint);
        return new BedDay(date, stay?.BedServiceItemId, stay?.WardId, stay?.IsCriticalCare ?? false);
    }
}

/// <summary>
/// A day charge in this module's ledger (<see cref="BedDayCharge"/>), as <see cref="BedDayLedger"/> reads it.
/// <paramref name="Cancelled"/>: this module reversed it. <paramref name="Waived"/>: the billing desk took it off the bill
/// (cancelled it there, with a second person's approval), so it is neither reversed nor charged again.
/// </summary>
public sealed record LedgerDay(DateOnly Date, DailyChargeKind Kind, Guid ServiceItemId, bool Cancelled, bool Waived = false);

public enum DayChargeStep
{
    /// <summary>A day due and never charged: charged under the day's first key.</summary>
    Post = 0,

    /// <summary>A day charged that is to be reversed: no longer owed, or about to be charged again at another bed class.</summary>
    Reverse,

    /// <summary>A day charged before whose charge is reversed: charged again, under a key of its own.</summary>
    ChargeAgain,
}

/// <summary>One step that brings the ledger to the days due; <paramref name="Day"/> is the day due, for a charge.</summary>
public sealed record DayChargeAction(DayChargeStep Step, DateOnly Date, DailyChargeKind Kind, BedDay? Day, string? Reason = null);

/// <summary>
/// Keeps the day charges a stay was billed in step with the days it owes (IP-3, review of 2 December 2026). The days due are
/// worked out again on every run (<see cref="BedDayCalculator"/>), and a discharge or transfer recorded after the hourly job
/// with an earlier time changes them: a death certified after midnight ends the stay before a night the job charged, and a
/// step-up to the ICU entered the next morning puts the night in the ICU. So a day charged that the stay, now ended, no longer
/// owes is reversed; a bed day charged at a bed class other than the one due is reversed and charged again at the right one;
/// and a day reversed that is due again is charged again. Until the stay ends, a day charged and not yet due is left: it
/// is only not due yet. A day the billing desk waived is left as the desk left it, whatever its bed class turns out to be.
/// </summary>
public static class BedDayLedger
{
    public const string NotOwed = "Not owed: the stay ended before this day was due";
    public const string ChargedAgain = "Charged again at the bed the patient was in that day";

    public static IReadOnlyList<DayChargeAction> Plan(IReadOnlyList<BedDay> due, IReadOnlyList<LedgerDay> ledger, bool stayEnded, Guid? nursingItemId)
    {
        var dueByDate = due.ToDictionary(d => d.Date);
        var actions = new List<DayChargeAction>();
        foreach (var charged in ledger.Where(c => !c.Cancelled && !c.Waived))
        {
            if (!dueByDate.TryGetValue(charged.Date, out var day))
            {
                if (stayEnded)
                {
                    actions.Add(new DayChargeAction(DayChargeStep.Reverse, charged.Date, charged.Kind, null, NotOwed));
                }
            }
            else if (charged.Kind == DailyChargeKind.Bed && day.BedServiceItemId is { } bedClass && bedClass != charged.ServiceItemId)
            {
                actions.Add(new DayChargeAction(DayChargeStep.Reverse, charged.Date, charged.Kind, day, ChargedAgain));
                actions.Add(new DayChargeAction(DayChargeStep.ChargeAgain, charged.Date, charged.Kind, day));
            }
        }

        foreach (var day in due)
        {
            Charge(DailyChargeKind.Bed, day.BedServiceItemId is not null);
            Charge(DailyChargeKind.Nursing, nursingItemId is not null);

            void Charge(DailyChargeKind kind, bool chargeable)
            {
                var row = ledger.FirstOrDefault(c => c.Date == day.Date && c.Kind == kind);
                if (!chargeable || (row is not null && !row.Cancelled))
                {
                    return;
                }

                actions.Add(new DayChargeAction(row is null ? DayChargeStep.Post : DayChargeStep.ChargeAgain, day.Date, kind, day));
            }
        }

        return actions;
    }
}

/// <summary>
/// Source keys of charges posted to Billing. Posting is idempotent on (SourceModule, SourceReference), so these keys must
/// be stable across retries, restarts and cultures: "{admissionId}:{yyyy-MM-dd}" per admission per day, with bed and
/// nursing charges under different source modules so the two charges of one day never collide.
/// </summary>
public static class DailyChargeKeys
{
    public const string BedSource = "inpatient.bed";
    public const string NursingSource = "inpatient.nursing";
    public const string ConsultantVisitSource = "inpatient.visit";

    public static string For(Guid admissionId, DateOnly date) =>
        string.Create(CultureInfo.InvariantCulture, $"{admissionId:D}:{date:yyyy-MM-dd}");

    /// <summary>
    /// The key of a day charged again (<paramref name="revision"/> 2 and up): billing keeps a cancelled charge under its key,
    /// so a day charged at another bed class, or due again after it was reversed, is posted under a key of its own,
    /// "{admissionId}:{yyyy-MM-dd}:{revision}". Revision 1 is the day's first key (<see cref="For(Guid, DateOnly)"/>).
    /// </summary>
    public static string For(Guid admissionId, DateOnly date, int revision) =>
        revision <= 1 ? For(admissionId, date) : string.Create(CultureInfo.InvariantCulture, $"{For(admissionId, date)}:{revision}");

    /// <summary>Which charge of its day a key is (<see cref="For(Guid, DateOnly, int)"/>): 1 for the day's first key.</summary>
    public static int RevisionOf(string sourceReference)
    {
        var parts = sourceReference.Split(':');
        return parts.Length == 3 && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var revision) && revision > 1 ? revision : 1;
    }

    public static string SourceFor(DailyChargeKind kind) => kind == DailyChargeKind.Bed ? BedSource : NursingSource;

    /// <summary>
    /// The key of the credit of a day charge that billing will not reverse, being on a finalized bill already
    /// ("{its key}:credit"): billing credits the day where it was billed, as it credits a return after a bill.
    /// </summary>
    public static string CreditOf(string sourceReference) => sourceReference + ":credit";
}
