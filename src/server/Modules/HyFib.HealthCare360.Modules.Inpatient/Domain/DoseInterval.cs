using System.Globalization;
using System.Text.RegularExpressions;

namespace HyFib.HealthCare360.Modules.Inpatient.Domain;

/// <summary>
/// How often a medicine may be given when its order's frequency names an interval that the ward round does not schedule
/// (review medication-safety-3; SRS revision 2.5), as the doctor writes it in words. An order of one is charted only when
/// given, and a dose that would break the interval is refused (<see cref="PrnLimits"/>).
/// <list type="bullet">
/// <item>Every so many hours, more than a day ("Q48H", "every 72 hours", "36 hourly"): no two doses closer together than
/// that, to the minute (<see cref="Hours"/>).</item>
/// <item>An interval in days, weeks or months, or so many doses a week: at most <see cref="Doses"/> on any <see cref="Days"/>
/// days running, counted in days in India. "Alternate days", "every other day", "Q2D": 1 on any 2; "every 3 days": 1 on any
/// 3; "weekly", "once a week", "every Monday": 1 on any 7; "twice weekly", "Mon, Thu": 2 on any 7; "thrice weekly": 3 on any
/// 7; "fortnightly", "every 2 weeks": 1 on any 14; "monthly": 1 on any 28, the shortest month. Such a dose is due on its day,
/// not to the hour: this Wednesday's at 9 am follows last Wednesday's at 9 pm.</item>
/// </list>
/// A frequency the round schedules ("BD", "Q24H", "1-0-1"), a medicine given only when required (its order's own limits judge
/// it), STAT, "as directed", and words that name no interval beyond a day ("8 am and 4 pm", "daily for one week") have none.
/// </summary>
/// <param name="Hours">Every so many hours, more than 24; null for an interval counted in days.</param>
/// <param name="Doses">At most this many doses on any <paramref name="Days"/> days running (1 for an interval in hours).</param>
/// <param name="Days">The days running that hold at most <paramref name="Doses"/>; 0 for an interval in hours.</param>
public sealed partial record DoseInterval(int? Hours, int Doses, int Days)
{
    /// <summary>The longest frequency read here: longer text is a direction, not a frequency.</summary>
    private const int LongestFrequency = 64;

    /// <summary>Frequencies in words that name an interval in days, as their letters and digits read in capitals.</summary>
    private static readonly Dictionary<string, DoseInterval> Named = new(StringComparer.Ordinal)
    {
        ["ALTERNATEDAY"] = OnDays(1, 2),
        ["ALTERNATEDAYS"] = OnDays(1, 2),
        ["ALTERNATIVEDAY"] = OnDays(1, 2),
        ["ALTERNATIVEDAYS"] = OnDays(1, 2),
        ["ONALTERNATEDAYS"] = OnDays(1, 2),
        ["ONALTERNATIVEDAYS"] = OnDays(1, 2),
        ["EVERYALTERNATEDAY"] = OnDays(1, 2),
        ["ALTDAY"] = OnDays(1, 2),
        ["ALTDAYS"] = OnDays(1, 2),
        ["EVERYOTHERDAY"] = OnDays(1, 2),
        ["EOD"] = OnDays(1, 2),
        ["QOD"] = OnDays(1, 2),
        ["WEEKLY"] = OnDays(1, 7),
        ["EVERYWEEK"] = OnDays(1, 7),
        ["ONCEEVERYWEEK"] = OnDays(1, 7),
        ["QW"] = OnDays(1, 7),
        ["QWK"] = OnDays(1, 7),
        ["QWEEK"] = OnDays(1, 7),
        ["FORTNIGHTLY"] = OnDays(1, 14),
        ["ONCEAFORTNIGHT"] = OnDays(1, 14),
        ["ONCEINAFORTNIGHT"] = OnDays(1, 14),
        ["EVERYFORTNIGHT"] = OnDays(1, 14),
        ["EVERYOTHERWEEK"] = OnDays(1, 14),
        ["EVERYALTERNATEWEEK"] = OnDays(1, 14),
        ["ALTERNATEWEEKS"] = OnDays(1, 14),
        ["ONALTERNATEWEEKS"] = OnDays(1, 14),
        ["MONTHLY"] = OnDays(1, 28),
        ["ONCEMONTHLY"] = OnDays(1, 28),
        ["ONCEAMONTH"] = OnDays(1, 28),
        ["ONCEPERMONTH"] = OnDays(1, 28),
        ["ONCEINAMONTH"] = OnDays(1, 28),
        ["ONCEEVERYMONTH"] = OnDays(1, 28),
        ["EVERYMONTH"] = OnDays(1, 28),
        ["QMONTH"] = OnDays(1, 28),
    };

    /// <summary>Numbers in words, and the ordinals of "every third day".</summary>
    private static readonly Dictionary<string, int> Numbers = new(StringComparer.Ordinal)
    {
        ["ONE"] = 1,
        ["TWO"] = 2,
        ["THREE"] = 3,
        ["FOUR"] = 4,
        ["FIVE"] = 5,
        ["SIX"] = 6,
        ["SEVEN"] = 7,
        ["EIGHT"] = 8,
        ["NINE"] = 9,
        ["TEN"] = 10,
        ["SECOND"] = 2,
        ["THIRD"] = 3,
        ["FOURTH"] = 4,
        ["FIFTH"] = 5,
        ["SIXTH"] = 6,
        ["SEVENTH"] = 7,
        ["2ND"] = 2,
        ["3RD"] = 3,
        ["4TH"] = 4,
        ["5TH"] = 5,
        ["6TH"] = 6,
        ["7TH"] = 7,
        ["ONCE"] = 1,
        ["TWICE"] = 2,
        ["THRICE"] = 3,
    };

    /// <summary>Every so many hours, more than 24.</summary>
    public static DoseInterval EveryHours(int hours) => new(hours, 1, 0);

    /// <summary>At most <paramref name="doses"/> on any <paramref name="days"/> days running, in India.</summary>
    public static DoseInterval OnDays(int doses, int days) => new(null, doses, days);

    /// <summary>
    /// How far either side of a dose the doses given that judge it lie: its hours, or its days and one more, as a day in India
    /// starts and ends at another hour in UTC.
    /// </summary>
    public TimeSpan Reach => Hours is { } hours ? TimeSpan.FromHours(hours) : TimeSpan.FromDays(Days + 1);

    /// <summary>The interval <paramref name="frequency"/> names, or null when it names none the round leaves to the ward.</summary>
    public static DoseInterval? Of(string? frequency)
    {
        if (string.IsNullOrWhiteSpace(frequency) || frequency.Length > LongestFrequency || DoseSchedule.IsAsNeeded(frequency)
            || DoseSchedule.IsImmediate(frequency) || DoseSchedule.TimesOfDay(frequency).Count > 0)
        {
            return null;
        }

        // Letters and digits in capitals: "Mon, Thu" reads MONTHU, "every 48 hours" EVERY48HOURS, "Q 72 H" Q72H.
        var words = new string([.. frequency.Where(c => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9'))])
            .ToUpperInvariant();
        if (words.Length == 0)
        {
            return null;
        }

        if (Named.TryGetValue(words, out var known))
        {
            return known;
        }

        if (EveryHoursPattern().Match(words) is { Success: true } everyHours
            && int.TryParse(everyHours.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var hours))
        {
            return hours > 24 ? EveryHours(hours) : null;
        }

        if (EveryPattern().Match(words) is { Success: true } every && Count(every.Groups["n"].Value) is { } n)
        {
            var days = every.Groups["unit"].Value switch
            {
                "D" or "DAY" or "DAYS" => n,
                "W" or "WK" or "WKS" or "WEEK" or "WEEKS" => 7 * n,
                _ => 28 * n,
            };
            return days >= 2 ? OnDays(1, days) : null;
        }

        if (TimesAWeekPattern().Match(words) is { Success: true } timesAWeek && Count(timesAWeek.Groups["k"].Value) is { } k && k is >= 1 and <= 6)
        {
            return OnDays(k, 7);
        }

        if (WeekdaysPattern().Match(words) is { Success: true } weekdays)
        {
            // Monday and Thursday are two doses a week; "twice a week on Monday" is still two.
            var distinct = weekdays.Groups["day"].Captures.Select(c => c.Value[..3]).Distinct(StringComparer.Ordinal).Count();
            var stated = weekdays.Groups["k"].Success ? Count(weekdays.Groups["k"].Value) ?? 0 : 0;
            var doses = Math.Max(distinct, stated);
            return doses is >= 1 and <= 6 ? OnDays(doses, 7) : null;
        }

        return null;
    }

    private static int? Count(string text) =>
        Numbers.TryGetValue(text, out var word) ? word
        : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number
        : null;

    /// <summary>"Q48H", "EVERY72HOURS", "36HOURLY", "ONCEIN72HOURS".</summary>
    [GeneratedRegex("^(Q|EVERY|ONCEEVERY|ONCEIN)?(?<n>[0-9]{1,3})(H|HR|HRS|HOUR|HOURS|HOURLY|HRLY)$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex EveryHoursPattern();

    /// <summary>"Q2D", "EVERY3DAYS", "EVERYTHIRDDAY", "ONCEIN7DAYS", "Q2W", "EVERY2WEEKS", "EVERY3MONTHS".</summary>
    [GeneratedRegex(
        "^(Q|EVERY|ONCEEVERY|ONCEIN)(?<n>[0-9]{1,2}|ONE|TWO|THREE|FOUR|FIVE|SIX|SEVEN|EIGHT|NINE|TEN|SECOND|THIRD|FOURTH|FIFTH|SIXTH|SEVENTH|2ND|3RD|4TH|5TH|6TH|7TH)"
        + "(?<unit>D|DAY|DAYS|W|WK|WKS|WEEK|WEEKS|MONTH|MONTHS|MTH|MTHS)$",
        RegexOptions.CultureInvariant, 1000)]
    private static partial Regex EveryPattern();

    /// <summary>"ONCEAWEEK", "ONCEWEEKLY", "TWICEWEEKLY", "TWICEAWEEK", "2TIMESAWEEK", "THREETIMESWEEKLY".</summary>
    [GeneratedRegex(
        "^(?<k>ONCE|TWICE|THRICE|ONE|TWO|THREE|FOUR|FIVE|SIX|[1-6])(TIMES|TIME|X)?(WEEKLY|AWEEK|PERWEEK|INAWEEK|EVERYWEEK|AWK|PERWK)$",
        RegexOptions.CultureInvariant, 1000)]
    private static partial Regex TimesAWeekPattern();

    /// <summary>"EVERYMONDAY", "MONDAYS", "WEEKLYONMONDAY", "ONCEAWEEKSUNDAY", "MONTHU", "MONDAYSANDTHURSDAYS", "MONWEDFRI".</summary>
    [GeneratedRegex(
        "^(EVERY|EACH|ON|WEEKLYON|WEEKLY|(?<k>ONCE|TWICE|THRICE)(AWEEK|WEEKLY)(ON)?)?"
        + "((?<day>MONDAY|MON|TUESDAY|TUES|TUE|WEDNESDAY|WEDS|WED|THURSDAY|THURS|THUR|THU|FRIDAY|FRI|SATURDAY|SAT|SUNDAY|SUN)S?(AND)?)+"
        + "(ONLY|WEEKLY|EVERYWEEK|EACHWEEK)?$",
        RegexOptions.CultureInvariant, 1000)]
    private static partial Regex WeekdaysPattern();
}
