using System.Globalization;
using DoseCalculator = HyFib.HealthCare360.Modules.Clinical.Domain.Safety.DoseCalculator;

namespace HyFib.HealthCare360.Modules.Inpatient.Domain;

/// <summary>
/// The limits of a dose the ward round does not schedule.
/// <list type="bullet">
/// <item>A medicine ordered only when required (SOS, PRN; MAR-1, review of 2 December 2026). The nurse judges when the patient
/// needs it; the order says how soon it may go: no dose is charted as given sooner than the order's least time between doses
/// after another, or before one already given (a dose recorded late), and no more doses in any 24 hours than the order
/// allows.</item>
/// <item>An order given less often than daily, whose frequency names an interval the round does not schedule: weekly, alternate
/// days, twice weekly, every 72 hours (<see cref="DoseInterval"/>). Every dose of it is charted as an extra one, and none is
/// charted as given that would break the interval, after another or before one already given: a dose sooner is the doctor's
/// change to the order (medication-safety-3, review of 4 December 2026; SRS revision 2.5), so weekly methotrexate cannot be
/// charted daily. An interval in hours is kept to the minute; one in days, weeks or months as so many doses on any so many days
/// running in India, so a dose is due on its day, not to the hour.</item>
/// </list>
/// An order given when required without limits (one charted before they were asked for), a scheduled, STAT or "as directed"
/// order, and a dose with no order are not judged here.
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
    /// between doses when that is longer (a 48-hourly order is judged against a dose given 30 hours before); for an order given
    /// less often than daily, its interval's (<see cref="DoseInterval.Reach"/>).
    /// </summary>
    public static TimeSpan Reach(MedicationOrder order) =>
        Interval(order) is { } interval ? interval.Reach
        : order.MinIntervalHours is { } hours && hours > 24m ? TimeSpan.FromMinutes((double)Math.Ceiling(hours * 60m)) : Day;

    /// <summary>Whether a dose of <paramref name="order"/> is judged here at all: a when-required order with limits, or one given less often than daily.</summary>
    public static bool Applies(MedicationOrder order) =>
        DoseSchedule.IsWhenRequired(order.Frequency)
            ? order.MinIntervalHours is > 0 || order.MaxDosesPer24Hours is > 0
            : Interval(order) is not null;

    /// <summary>
    /// Why a dose of <paramref name="order"/> given at <paramref name="at"/> is refused, against the doses of it already
    /// charted as given (<paramref name="given"/>, the dose being recorded left out); null when it may go.
    /// </summary>
    public static Error? Refusal(MedicationOrder order, IReadOnlyCollection<DateTimeOffset> given, DateTimeOffset at)
    {
        if (!DoseSchedule.IsWhenRequired(order.Frequency))
        {
            return Interval(order) is { } interval ? OutsideInterval(order, interval, given, at) : null;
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

    /// <summary>The interval of an order given less often than daily, or null: none for one given when required.</summary>
    private static DoseInterval? Interval(MedicationOrder order) =>
        DoseSchedule.IsWhenRequired(order.Frequency) ? null : DoseInterval.Of(order.Frequency);

    /// <summary>
    /// Why a dose of an order given less often than daily, given at <paramref name="at"/>, would break its interval: in hours, as a
    /// least time between doses, to the minute; in days, when any run of the interval's days in India that holds the dose would
    /// hold more doses than it allows. Either way the message says when the next may go, and that a dose sooner is the doctor's.
    /// </summary>
    private static Error? OutsideInterval(MedicationOrder order, DoseInterval interval, IReadOnlyCollection<DateTimeOffset> given, DateTimeOffset at)
    {
        const string Another = " For another dose, ask the doctor to change the order.";
        const string Earlier = " For an earlier dose, ask the doctor to change the order.";
        var ordered = $"{order.DrugName} is ordered {order.Frequency.Trim()}";
        if (interval.Hours is { } hours)
        {
            // A dose recorded late may fall before one already given: the interval is kept both ways.
            var gap = TimeSpan.FromHours(hours);
            if (given.Where(g => g > at && g - at < gap).Select(g => (DateTimeOffset?)g).Min() is { } later)
            {
                return Error.Rule(LongIntervalCode,
                    $"{ordered} and was given at {Local(later)}, less than {Hours(hours)} after {Local(at)}: at least {Hours(hours)} go between its doses." + Another);
            }

            return given.Where(g => g <= at && at - g < gap).Select(g => (DateTimeOffset?)g).Max() is { } last
                ? Error.Rule(LongIntervalCode,
                    $"{ordered} and was last given at {Local(last)}: at least {Hours(hours)} go between its doses, so the next may be given from {Local(last + gap)}." + Earlier)
                : null;
        }

        var (most, days, day) = (interval.Doses, interval.Days, IndiaClock.LocalDate(at));
        var dated = given.Select(g => (At: g, Day: IndiaClock.LocalDate(g))).ToList();
        var rule = $"{ordered}: at most {Doses(most)} on any {days} days running";
        for (var start = day.AddDays(1 - days); start <= day; start = start.AddDays(1))
        {
            var end = start.AddDays(days - 1);
            var held = 1 + dated.Count(d => d.Day >= start && d.Day <= end);
            if (held <= most)
            {
                continue;
            }

            if (dated.Any(d => d.Day > day && d.Day <= end))
            {
                return Error.Rule(LongIntervalCode, $"{rule}. With this dose on {Date(day)}, {held} would be given on the {days} days from {Date(start)}." + Another);
            }

            // Every dose that counts is on the dose's day or before: the next may go once enough of them are days enough before.
            var before = dated.Where(d => d.Day > day.AddDays(-days) && d.Day <= day).OrderBy(d => d.At).ToList();
            var next = Date(before[before.Count - most].Day.AddDays(days));
            return Error.Rule(LongIntervalCode, (most == 1
                ? $"{rule}. It was last given at {Local(before[^1].At)}, so the next may be given from {next}."
                : $"{rule}, and {before.Count} were given on the {days} days to {Date(day)}, the last at {Local(before[^1].At)}. The next may be given from {next}.")
                + Earlier);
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

    private static string Date(DateOnly day) => day.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
}
