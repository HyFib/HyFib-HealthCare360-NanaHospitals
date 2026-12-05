using System.Globalization;
using DoseCalculator = HyFib.HealthCare360.Modules.Clinical.Domain.Safety.DoseCalculator;

namespace HyFib.HealthCare360.Modules.Inpatient.Domain;

/// <summary>
/// The limits of a medicine ordered only when required (SOS, PRN; MAR-1, review of 2 December 2026). The nurse judges when
/// the patient needs it; the order says how soon it may go: no dose is charted as given sooner than the order's least time
/// between doses after another, or before one already given (a dose recorded late), and no more doses in any 24 hours than
/// the order allows. An order without limits (one charted before they were asked for), a scheduled, STAT or "as directed"
/// order, and a dose with no order are not judged here. An order given less often than daily (weekly, alternate days, Q48H;
/// <see cref="DoseSchedule.LongIntervalHours"/>) has no schedule either, so every dose of it is charted as an extra one: no dose
/// of it goes sooner than <see cref="LongIntervalGap"/> after another (medication-safety-3, review of 4 December 2026), so
/// weekly methotrexate cannot be charted daily.
/// </summary>
public static class PrnLimits
{
    public const string TooSoonCode = "mar.prn_too_soon";
    public const string DailyMaximumCode = "mar.prn_daily_maximum";
    public const string LongIntervalCode = "mar.interval_too_soon";

    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    /// <summary>The most doses a least time between doses allows in any 24 hours, as the prescription's dose check counts them.</summary>
    public static int MostIn24Hours(decimal minIntervalHours) => DoseCalculator.MostDosesIn24Hours(minIntervalHours);

    /// <summary>
    /// How far either side of a dose the doses given that judge it lie: 24 hours for the most in 24 hours, or the least time
    /// between doses when that is longer (a 48-hourly order is judged against a dose given 30 hours before).
    /// </summary>
    public static TimeSpan Reach(MedicationOrder order) =>
        LongIntervalGap(order) is { } gap && gap > Day ? gap
        : order.MinIntervalHours is { } hours && hours > 24m ? TimeSpan.FromMinutes((double)Math.Ceiling(hours * 60m)) : Day;

    /// <summary>Whether a dose of <paramref name="order"/> is judged here at all: a when-required order with limits, or one given less often than daily.</summary>
    public static bool Applies(MedicationOrder order) =>
        DoseSchedule.IsWhenRequired(order.Frequency)
            ? order.MinIntervalHours is > 0 || order.MaxDosesPer24Hours is > 0
            : LongIntervalGap(order) is not null;

    /// <summary>
    /// The least time between two doses of an order given less often than daily, or null: six days for a weekly one, so this
    /// week's dose may go a little earlier in the day than last week's, and three quarters of the interval for the rest (36
    /// hours for alternate days).
    /// </summary>
    public static TimeSpan? LongIntervalGap(MedicationOrder order) =>
        DoseSchedule.IsWhenRequired(order.Frequency) || DoseSchedule.LongIntervalHours(order.Frequency) is not { } hours
            ? null
            : hours == 168m ? TimeSpan.FromDays(6) : TimeSpan.FromMinutes((double)Math.Round(hours * 60m * 0.75m));

    /// <summary>
    /// Why a dose of <paramref name="order"/> given at <paramref name="at"/> is refused, against the doses of it already
    /// charted as given (<paramref name="given"/>, the dose being recorded left out); null when it may go.
    /// </summary>
    public static Error? Refusal(MedicationOrder order, IReadOnlyCollection<DateTimeOffset> given, DateTimeOffset at)
    {
        if (!DoseSchedule.IsWhenRequired(order.Frequency))
        {
            return LongIntervalGap(order) is { } gap ? LongIntervalTooSoon(order, gap, given, at) : null;
        }

        if (order.MinIntervalHours is > 0 && TooSoon(order, order.MinIntervalHours.Value, given, at) is { } tooSoon)
        {
            return tooSoon;
        }

        return order.MaxDosesPer24Hours is > 0 ? OverDailyMaximum(order, order.MaxDosesPer24Hours.Value, given, at) : null;
    }

    /// <summary>How the order's limits read on the chart: "at least 6 hours apart, at most 4 doses in 24 hours".</summary>
    public static string? Describe(decimal? minIntervalHours, int? maxDosesPer24Hours)
    {
        var parts = new List<string>(2);
        if (minIntervalHours is > 0)
        {
            parts.Add($"at least {Hours(minIntervalHours.Value)} apart");
        }

        if (maxDosesPer24Hours is > 0)
        {
            parts.Add($"at most {Doses(maxDosesPer24Hours.Value)} in 24 hours");
        }

        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    private static Error? TooSoon(MedicationOrder order, decimal hours, IReadOnlyCollection<DateTimeOffset> given, DateTimeOffset at)
    {
        var gap = TimeSpan.FromMinutes((double)Math.Round(hours * 60m));

        // A dose recorded late may fall before one already given: the least time is kept both ways.
        if (given.Where(g => g > at && g - at < gap).Select(g => (DateTimeOffset?)g).Min() is { } later)
        {
            return Error.Rule(TooSoonCode,
                $"{order.DrugName} was given at {Local(later)}, less than {Hours(hours)} after {Local(at)}: at least {Hours(hours)} go between its doses.");
        }

        if (given.Where(g => g <= at && at - g < gap).Select(g => (DateTimeOffset?)g).Max() is { } last)
        {
            return Error.Rule(TooSoonCode,
                $"{order.DrugName} was last given at {Local(last)}. At least {Hours(hours)} go between its doses, so the next may be given from {Local(last + gap)}.");
        }

        return null;
    }

    private static Error? OverDailyMaximum(MedicationOrder order, int most, IReadOnlyCollection<DateTimeOffset> given, DateTimeOffset at)
    {
        // The 24 hours that hold this dose and the most doses each start at a dose in the 24 hours up to it, this one included.
        var doses = given.Append(at).Order().ToList();
        foreach (var start in doses.Where(d => d > at - Day && d <= at))
        {
            var held = doses.Count(d => d >= start && d < start + Day);
            if (held <= most)
            {
                continue;
            }

            if (given.Any(g => g > at && g < start + Day))
            {
                return Error.Rule(DailyMaximumCode,
                    $"{order.DrugName} is given at most {Doses(most)} in 24 hours: with this dose at {Local(at)}, {held} would be given in the 24 hours from {Local(start)}.");
            }

            // Every dose that counts is before this one: the next may go once enough of them are more than 24 hours before.
            var before = given.Where(g => g > at - Day && g <= at).Order().ToList();
            return Error.Rule(DailyMaximumCode,
                $"{order.DrugName} is given at most {Doses(most)} in 24 hours, and {Doses(before.Count)} were given in the 24 hours to {Local(at)}. "
                + $"The next may be given from {Local(before[before.Count - most] + Day)}.");
        }

        return null;
    }

    private static Error? LongIntervalTooSoon(MedicationOrder order, TimeSpan gap, IReadOnlyCollection<DateTimeOffset> given, DateTimeOffset at)
    {
        var frequency = order.Frequency.Trim();
        if (given.Where(g => g > at && g - at < gap).Select(g => (DateTimeOffset?)g).Min() is { } later)
        {
            return Error.Rule(LongIntervalCode,
                $"{order.DrugName} is ordered {frequency} and was given at {Local(later)}, too soon after {Local(at)}. "
                + "For another dose, ask the doctor to change the order.");
        }

        if (given.Where(g => g <= at && at - g < gap).Select(g => (DateTimeOffset?)g).Max() is { } last)
        {
            return Error.Rule(LongIntervalCode,
                $"{order.DrugName} is ordered {frequency} and was last given at {Local(last)}: its next dose may be given from {Local(last + gap)}. "
                + "For an earlier dose, ask the doctor to change the order.");
        }

        return null;
    }

    private static string Doses(int count) => count == 1 ? "1 dose" : $"{count} doses";

    private static string Hours(decimal hours)
    {
        var minutes = (int)Math.Round(hours * 60m);
        var (h, m) = (minutes / 60, minutes % 60);
        var whole = h == 1 ? "1 hour" : $"{h} hours";
        return (h, m) switch
        {
            (0, _) => $"{m} minutes",
            (_, 0) => whole,
            _ => $"{whole} {m} minutes",
        };
    }

    private static string Local(DateTimeOffset at) => IndiaClock.ToLocal(at).ToString("dd-MM-yyyy HH:mm", CultureInfo.InvariantCulture);
}
