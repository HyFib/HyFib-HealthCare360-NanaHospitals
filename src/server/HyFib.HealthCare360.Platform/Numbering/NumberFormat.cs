using System.Globalization;
using System.Text;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Platform.Numbering;

public enum NumberFormatPartKind
{
    /// <summary>Fixed text, written into every number as it is.</summary>
    Text,

    /// <summary>{FAC}: the facility code.</summary>
    FacilityCode,

    /// <summary>{YYYY}: the year, 4 digits.</summary>
    Year,

    /// <summary>{YY}: the year, 2 digits.</summary>
    ShortYear,

    /// <summary>{MM}: the month, 2 digits.</summary>
    Month,

    /// <summary>{DD}: the day of the month, 2 digits.</summary>
    Day,

    /// <summary>{SEQ} or {SEQ:n}: the running number, padded with zeros to n digits.</summary>
    Sequence,

    /// <summary>
    /// {CHK}: a check digit, the Damm digit of every digit written before it (<see cref="DammCheckDigit"/>). It ends the
    /// format, after the running number, so a number copied with one digit wrong or two neighbouring digits swapped no
    /// longer checks.
    /// </summary>
    CheckDigit,

    /// <summary>Something in braces that is none of the parts above.</summary>
    Unknown,

    /// <summary>A "{" without its "}" (to the end of the format).</summary>
    Unclosed,
}

/// <summary>A series' counter: the last number issued and the period it was issued in (null when it never restarts).</summary>
public readonly record struct NumberCounter(long Value, string? Period);

/// <summary>A piece of a number format.</summary>
/// <param name="Text">The characters as written; for a part in braces, with its braces.</param>
/// <param name="Width">For the running number, the digits it is padded to ({SEQ:6} → 6); null for {SEQ}.</param>
public readonly record struct NumberFormatPart(NumberFormatPartKind Kind, string Text, int? Width = null);

/// <summary>
/// Number formats as pure functions: the parts of <c>{FAC}OB{YY}{SEQ:7}</c> (or <c>{SEQ:9}{CHK}</c>, ending in a check
/// digit), the number it makes, and the period a counter belongs to. Dates are the hospital's (India Standard Time).
/// </summary>
public static class NumberFormat
{
    /// <summary>
    /// The hospital's wall-clock time at <paramref name="instant"/>, in <see cref="HospitalTimeZone"/>: India Standard Time
    /// even on a machine that does not know "Asia/Kolkata", where UTC would start the daily and yearly series again at 05:30.
    /// </summary>
    public static DateTimeOffset ToHospitalTime(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, HospitalTimeZone.Zone);

    /// <summary>Splits a format into fixed text and parts in braces. Never fails: what is wrong comes back as a part.</summary>
    public static IReadOnlyList<NumberFormatPart> Parse(string format)
    {
        var parts = new List<NumberFormatPart>();
        var text = new StringBuilder();
        var index = 0;
        while (index < format.Length)
        {
            if (format[index] != '{')
            {
                text.Append(format[index]);
                index++;
                continue;
            }

            if (text.Length > 0)
            {
                parts.Add(new NumberFormatPart(NumberFormatPartKind.Text, text.ToString()));
                text.Clear();
            }

            var close = format.IndexOf('}', index + 1);
            if (close < 0)
            {
                parts.Add(new NumberFormatPart(NumberFormatPartKind.Unclosed, format[index..]));
                return parts;
            }

            parts.Add(Classify(format[index..(close + 1)]));
            index = close + 1;
        }

        if (text.Length > 0)
        {
            parts.Add(new NumberFormatPart(NumberFormatPartKind.Text, text.ToString()));
        }

        return parts;
    }

    /// <summary>
    /// The number <paramref name="format"/> makes for running number <paramref name="value"/>. Anything the format may
    /// not contain is written as it is, and the running number is padded to at most
    /// <see cref="NumberFormatRules.MaxSequenceWidth"/> digits: a stored format the rules now refuse, such as
    /// {SEQ:999999999} saved before they existed, still makes a number instead of exhausting the server's memory. A
    /// check digit ({CHK}) is worked out from the digits written before it.
    /// </summary>
    public static string Render(string format, long value, string? facilityCode, DateTimeOffset localNow)
    {
        var number = new StringBuilder();
        foreach (var part in Parse(format))
        {
            if (part.Kind == NumberFormatPartKind.CheckDigit)
            {
                number.Append(DammCheckDigit.Of(number.ToString()));
                continue;
            }

            number.Append(part.Kind switch
            {
                NumberFormatPartKind.FacilityCode => facilityCode ?? string.Empty,
                NumberFormatPartKind.Year => localNow.ToString("yyyy", CultureInfo.InvariantCulture),
                NumberFormatPartKind.ShortYear => localNow.ToString("yy", CultureInfo.InvariantCulture),
                NumberFormatPartKind.Month => localNow.ToString("MM", CultureInfo.InvariantCulture),
                NumberFormatPartKind.Day => localNow.ToString("dd", CultureInfo.InvariantCulture),
                NumberFormatPartKind.Sequence => value.ToString(CultureInfo.InvariantCulture)
                    .PadLeft(Math.Min(part.Width ?? 0, NumberFormatRules.MaxSequenceWidth), '0'),
                _ => part.Text,
            });
        }

        return number.ToString();
    }

    /// <summary>
    /// <paramref name="value"/>, a counter of <paramref name="fromFormat"/>, as a counter of <paramref name="toFormat"/>:
    /// itself, unless one of the two ends in a check digit ({CHK}) and the other does not. A check digit is one more digit
    /// after the running number, so each running number stands for ten numbers of the format without it: 1000012346 of
    /// {SEQ:10} is 100001234 of {SEQ:9}{CHK}, whose next number (1000012350) is above it, and 100001234 of {SEQ:9}{CHK} is
    /// 1000012349 of {SEQ:10}, above every number it can have made. A series brought to a check digit has its counter
    /// counted so (the Diagnostics seeder does it for tube numbers), and the high-water mark compares counters so
    /// (<see cref="NumberSeriesHighWater"/>).
    /// </summary>
    public static long CounterIn(long value, string fromFormat, string toFormat)
    {
        var from = HasCheckDigit(fromFormat);
        if (value <= 0 || from == HasCheckDigit(toFormat))
        {
            return Math.Max(value, 0);
        }

        return from ? (value * 10) + 9 : value / 10;
    }

    /// <summary>Whether <paramref name="format"/> has a check digit ({CHK}).</summary>
    public static bool HasCheckDigit(string format) => Parse(format).Any(p => p.Kind == NumberFormatPartKind.CheckDigit);

    /// <summary>The period a counter with this reset counts in at <paramref name="localNow"/>; null when it never restarts.</summary>
    public static string? PeriodFor(NumberResetPolicy policy, DateTimeOffset localNow) => policy switch
    {
        NumberResetPolicy.Yearly => localNow.ToString("yyyy", CultureInfo.InvariantCulture),
        NumberResetPolicy.Monthly => localNow.ToString("yyyyMM", CultureInfo.InvariantCulture),
        NumberResetPolicy.Daily => localNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>
    /// The time a number counted in <paramref name="period"/> (as the allocation left the counter) is dated with:
    /// <paramref name="localNow"/>, unless the counter is in a later period than it, which it is when another allocation
    /// that read the clock after this one took the series first (just past midnight, or on a server whose clock is ahead).
    /// The number is then counted in that period, so it is dated at its start (in the hospital's time zone), and its year,
    /// month or day are those of the period it counts in.
    /// </summary>
    public static DateTimeOffset IssuedAt(string? period, DateTimeOffset localNow)
    {
        var policy = period?.Length switch
        {
            4 => NumberResetPolicy.Yearly,
            6 => NumberResetPolicy.Monthly,
            8 => NumberResetPolicy.Daily,
            _ => NumberResetPolicy.Never,
        };
        if (policy == NumberResetPolicy.Never || string.CompareOrdinal(period, PeriodFor(policy, localNow)) <= 0
            || !DateTime.TryParseExact(period, policy switch { NumberResetPolicy.Yearly => "yyyy", NumberResetPolicy.Monthly => "yyyyMM", _ => "yyyyMMdd" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var start))
        {
            return localNow;
        }

        return new DateTimeOffset(start, HospitalTimeZone.Zone.GetUtcOffset(start));
    }

    /// <summary>
    /// The last number issued in the current period: the counter's value when it belongs to this period, otherwise 0 (the
    /// next number starts again from 1, as the allocation does).
    /// </summary>
    public static long LastIssued(long currentValue, string? currentPeriod, NumberResetPolicy policy, DateTimeOffset localNow) =>
        string.Equals(currentPeriod, PeriodFor(policy, localNow), StringComparison.Ordinal) ? currentValue : 0;

    /// <summary>
    /// The running number the next allocation issues after <paramref name="lastIssued"/>: the one after it, or the series'
    /// first number (<see cref="NumberSeriesDefinition.FirstNumber"/>) when the counter is below that, as the allocation does.
    /// </summary>
    public static long NextNumber(long lastIssued, long firstNumber) => Math.Max(lastIssued + 1, Math.Max(firstNumber, 1));

    /// <summary>
    /// The counter after an administrator's change. A new next number counts from there in the current period. A new
    /// reset keeps counting in the current period and starts again from 1 only at its next boundary, so no number already
    /// issued this period is issued again. Otherwise the counter is left as it is.
    /// </summary>
    public static NumberCounter CounterAfterChange(
        NumberCounter current, NumberResetPolicy currentReset, NumberResetPolicy newReset, long? startAt, DateTimeOffset localNow)
    {
        if (startAt is { } next)
        {
            return new NumberCounter(next - 1, PeriodFor(newReset, localNow));
        }

        return newReset == currentReset
            ? current
            : new NumberCounter(LastIssued(current.Value, current.Period, currentReset, localNow), PeriodFor(newReset, localNow));
    }

    private static NumberFormatPart Classify(string raw)
    {
        var name = raw[1..^1];
        var kind = name switch
        {
            "FAC" => NumberFormatPartKind.FacilityCode,
            "YYYY" => NumberFormatPartKind.Year,
            "YY" => NumberFormatPartKind.ShortYear,
            "MM" => NumberFormatPartKind.Month,
            "DD" => NumberFormatPartKind.Day,
            "SEQ" => NumberFormatPartKind.Sequence,
            "CHK" => NumberFormatPartKind.CheckDigit,
            _ => NumberFormatPartKind.Unknown,
        };
        if (kind != NumberFormatPartKind.Unknown)
        {
            return new NumberFormatPart(kind, raw);
        }

        // {SEQ:n}: n is checked by the rules (1 to 12); anything but digits after the colon is not a part.
        var digits = name.StartsWith("SEQ:", StringComparison.Ordinal) ? name[4..] : string.Empty;
        return digits.Length is > 0 and <= 9 && digits.All(char.IsAsciiDigit)
            ? new NumberFormatPart(NumberFormatPartKind.Sequence, raw, int.Parse(digits, CultureInfo.InvariantCulture))
            : new NumberFormatPart(NumberFormatPartKind.Unknown, raw);
    }
}
