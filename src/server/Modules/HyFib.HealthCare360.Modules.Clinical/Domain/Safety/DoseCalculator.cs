using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace HyFib.HealthCare360.Modules.Clinical.Domain.Safety;

public enum AmountUnit
{
    /// <summary>Mass, normalised to milligrams.</summary>
    Mg = 0,

    /// <summary>Countable units: tablets, capsules, sachets…</summary>
    Count,
    Ml,

    /// <summary>Puffs, drops, IU and other units that cannot be converted to mg.</summary>
    Other,
}

public sealed record DoseAmount(decimal Value, AmountUnit Unit);

/// <summary>
/// Parses the dose, frequency and strength text doctors write ("1 tab", "500 mg", "½", "1-0-1", "8 hourly",
/// "400 mg + 325 mg", "250 mg/5 ml") into numbers for quantity calculation and the maximum-dose check.
/// Anything ambiguous returns null rather than guessing — the caller then asks for the value or reports that the
/// dose could not be verified. A dose is read exactly or not at all (review medication-safety-1).
/// </summary>
public static partial class DoseCalculator
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>
    /// A dose: its number, a denominator ("1/2"), its unit, and the rest of the text. The number is plain, or grouped in
    /// thousands with commas (1,500,000) or with spaces (1 500; also the no-break and narrow no-break spaces word processors
    /// put in), or in lakhs with commas (15,00,000), with decimals after a point. A comma or space anywhere else is not a
    /// group's end, so the number stops before it and the rest begins with a digit (<see cref="ChangesTheAmount"/>). The
    /// digits are 0 to 9: a number in other digits ("५०० mg") is not read, as decimal.Parse cannot read it. The unit is every
    /// letter after the number, in any script, so that a unit the reader does not know ("500 मिलीग्राम") is read as one it
    /// does not know, not as a number of tablets.
    /// </summary>
    [GeneratedRegex(@"^(?<num>" + Number + @")(?:\s*/\s*(?<den>[0-9]+))?\s*(?<unit>[\p{L}\p{M}]+)?(?<rest>.*)$", RegexOptions.Singleline)]
    private static partial Regex DosePattern();

    /// <summary>A dose's number, as <see cref="DosePattern"/> reads it.</summary>
    private const string Number =
        @"(?:[0-9]{1,3}(?:,[0-9]{3})+|[0-9]{1,2}(?:,[0-9]{2})+,[0-9]{3}|[0-9]{1,3}(?:[ \u00a0\u202f][0-9]{3})+|[0-9]+)(?:\.[0-9]+)?";

    /// <summary>
    /// A dose of a mass per kilogram of body weight ("15 mg/kg", "15 mg per kg", "100 mcg/kg", "15 mg/kg/dose"), and the rest
    /// of the text.
    /// </summary>
    [GeneratedRegex(@"^(?<num>" + Number + @")\s*(?<unit>mg|mcg|µg|μg|gm|g)\s*(?:/|per\b)\s*kg\b(?:\s*(?:/|per\b)\s*dose\b)?(?<rest>.*)$", RegexOptions.Singleline)]
    private static partial Regex DosePerKgPattern();

    /// <summary>
    /// What may not follow a dose's number, because it changes the amount the number says: another number ("1 1/2 tab",
    /// "1-2 tab", "500 mg x 2", the "500" of "15,00 mg"), a rate or a dose by weight ("mg/kg", "mg per kg", "mg/day"), a
    /// sum or a product, or a fraction or multiple in words ("1 and a half", "1 lakh IU"). Words that leave the amount as
    /// it is ("1 tab twice a day", "500 mg SR") may follow.
    /// </summary>
    [GeneratedRegex(@"[\d/+×*]|\b(?:per|kg|half|quarter|thousand|lakhs?|lacs?|million|crores?)\b", RegexOptions.CultureInvariant)]
    private static partial Regex ChangesTheAmount();

    [GeneratedRegex(@"^\s*([0-9]+(?:\.[0-9]+)?)(\s*-\s*[0-9]+(?:\.[0-9]+)?){1,3}\s*$")]
    private static partial Regex TimesOfDayPattern();

    [GeneratedRegex(@"(?:q\s*|every\s*)?([0-9]{1,2})\s*(?:st|nd|rd|th)?\s*(?:h|hr|hrs|hour|hours|hourly)\b")]
    private static partial Regex HourlyPattern();

    /// <summary>
    /// A number of a strength and its unit: a mass, IU, a percentage, or any other word ("units"), which is not read as a
    /// mass (<see cref="ParseStrengthMg"/>).
    /// </summary>
    [GeneratedRegex(@"(?<num>[0-9]+(?:\.[0-9]+)?)\s*(?<unit>(?:mg|mcg|µg|μg|gm|g|iu)(?![\p{L}\p{M}])|%|[\p{L}\p{M}]+)?")]
    private static partial Regex StrengthPart();

    [GeneratedRegex(@"(?<num>[0-9]+(?:\.[0-9]+)?)\s*(?<unit>mg|mcg|µg|μg|gm|g)\s*(?:/|per)\s*(?<vol>[0-9]+(?:\.[0-9]+)?)?\s*ml")]
    private static partial Regex ConcentrationPart();

    public static DoseAmount? ParseDose(string? dose)
    {
        if (string.IsNullOrWhiteSpace(dose))
        {
            return null;
        }

        var text = ReplaceVulgarFractions(dose.Trim().ToLowerInvariant());
        var match = DosePattern().Match(text);
        if (!match.Success || ChangesTheAmount().IsMatch(match.Groups["unit"].Value + match.Groups["rest"].Value))
        {
            return null;
        }

        var value = decimal.Parse(WithoutGroupSeparators(match.Groups["num"].Value), Invariant);
        if (match.Groups["den"].Success)
        {
            var denominator = decimal.Parse(match.Groups["den"].Value, Invariant);
            if (denominator == 0)
            {
                return null;
            }

            value /= denominator;
        }

        var unit = match.Groups["unit"].Success ? match.Groups["unit"].Value : string.Empty;
        return unit switch
        {
            "mg" => new DoseAmount(value, AmountUnit.Mg),
            "g" or "gm" or "gram" or "grams" => new DoseAmount(value * 1000m, AmountUnit.Mg),
            "mcg" or "µg" or "μg" or "microgram" or "micrograms" => new DoseAmount(value / 1000m, AmountUnit.Mg),
            "ml" => new DoseAmount(value, AmountUnit.Ml),
            "" or "tab" or "tabs" or "tablet" or "tablets" or "cap" or "caps" or "capsule" or "capsules" or "sachet" or "sachets"
                or "supp" or "suppository" or "suppositories" or "lozenge" or "lozenges" or "no" or "nos" => new DoseAmount(value, AmountUnit.Count),
            _ => new DoseAmount(value, AmountUnit.Other),
        };
    }

    /// <summary>
    /// A dose per kilogram of body weight, in mg per kg ("15 mg/kg" and "15 mg/kg/dose" → 15, "100 mcg/kg" → 0.1), which
    /// <see cref="ParseDose"/> does not read: the caller works it out from the patient's weight. Null for any other dose,
    /// and when the text goes on to change the amount (<see cref="ChangesTheAmount"/>): "15 mg/kg/day" is a daily total,
    /// not a dose, and "15 mg/kg/hr" a rate.
    /// </summary>
    public static DoseAmount? ParseDosePerKg(string? dose)
    {
        if (string.IsNullOrWhiteSpace(dose))
        {
            return null;
        }

        var match = DosePerKgPattern().Match(dose.Trim().ToLowerInvariant());
        if (!match.Success || ChangesTheAmount().IsMatch(match.Groups["rest"].Value))
        {
            return null;
        }

        var value = decimal.Parse(WithoutGroupSeparators(match.Groups["num"].Value), Invariant);
        return new DoseAmount(ToMg(value, match.Groups["unit"].Value), AmountUnit.Mg);
    }

    /// <summary>
    /// Administrations per day. For custom "1-0-1" patterns the numbers are doses at each time of day, so "2-0-2"
    /// means four doses a day. A medicine given only when required (<see cref="IsWhenRequired"/>) is counted at the most
    /// it may be given in 24 hours: its stated maximum (<paramref name="explicitPerDay"/>), or as many as its least time
    /// between doses allows (<paramref name="minIntervalHours"/>, <see cref="MostDosesIn24Hours"/>), whichever is fewer.
    /// Returns null for SOS with neither, and for unreadable custom text.
    /// </summary>
    public static decimal? DosesPerDay(DoseFrequency frequency, string? customFrequency, decimal? explicitPerDay, decimal? minIntervalHours = null)
    {
        if (IsWhenRequired(frequency, customFrequency) || IsAsDirected(frequency, customFrequency))
        {
            var most = explicitPerDay is > 0 ? explicitPerDay : null;
            decimal? byInterval = minIntervalHours is > 0 ? MostDosesIn24Hours(minIntervalHours.Value) : null;
            return most is { } m && byInterval is { } b ? Math.Min(m, b) : most ?? byInterval;
        }

        if (explicitPerDay is > 0)
        {
            return explicitPerDay;
        }

        return frequency switch
        {
            DoseFrequency.OD or DoseFrequency.HS or DoseFrequency.STAT => 1m,
            DoseFrequency.BD => 2m,
            DoseFrequency.TDS => 3m,
            DoseFrequency.QID => 4m,
            DoseFrequency.Weekly => 1m / 7m,
            DoseFrequency.Custom => ParseCustomFrequency(customFrequency),
            _ => null,
        };
    }

    /// <summary>
    /// A medicine given only when required: SOS, or a custom frequency the ward writes for it ("PRN", "as needed", "as
    /// required"; <see cref="WardFrequency"/>). "As directed" is not: the doctor directs each dose.
    /// </summary>
    public static bool IsWhenRequired(DoseFrequency frequency, string? customFrequency) =>
        frequency == DoseFrequency.SOS
        || (frequency == DoseFrequency.Custom && WardFrequency.Parse(customFrequency).Frequency == DoseFrequency.SOS);

    /// <summary>
    /// A medicine the doctor directs dose by dose ("as directed"): a custom frequency of those words. It names no interval, so
    /// the ward asks its order for the limits an order given when required has (the least time between doses, the most doses in
    /// 24 hours), and keeps to them as it does for that order (SRS revision 2.7).
    /// </summary>
    public static bool IsAsDirected(DoseFrequency frequency, string? customFrequency) =>
        frequency == DoseFrequency.Custom && customFrequency is not null
        && new string([.. customFrequency.Where(c => !char.IsWhiteSpace(c) && c is not '.' and not '-' and not '_')]).Equals("ASDIRECTED", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The words of a medicine given only when required, as <see cref="Compact"/> leaves them: in English ("as reqd"; "as
    /// req" on its own is <see cref="AsReq"/>, as ASREQ alone would also find "as requested"), and in Hindi and Tamil as the printed directions say SOS (<see cref="FrequencyLabels"/>) and as
    /// doctors write it ("need", "if needed"). Compacting drops a Hindi or Tamil vowel sign, so a phrase is compacted here
    /// the same way as the text it is looked for in.
    /// </summary>
    private static readonly string[] WhenRequiredWords =
    [
        "SOS", "PRN", "ASNEEDED", "ASREQUIRED", "ASREQD", "WHENNEEDED", "WHENREQUIRED", "WHENEVER", "IFNEEDED", "IFREQUIRED", "IFNECESSARY",
        "ASNECESSARY", "NEEDBASED", "ONDEMAND",
        .. new[] { "आवश्यकता", "ज़रूरत", "தேவைப்படும்போது", "தேவைப்பட்டால்", "தேவையானால்", "தேவைக்கேற்ப" }.Select(Compact),
    ];

    /// <summary>
    /// Whether free text names a medicine given only when required ("SOS 6 hourly", "Q6H PRN", "PRN for pain", "when
    /// required", "आवश्यकता होने पर"), in whatever spacing, case or punctuation. Such text is refused as a custom frequency:
    /// the prescriber chooses SOS and gives its least time between doses and its most in 24 hours, which the ward keeps to,
    /// rather than a mixture no rule reads.
    /// </summary>
    public static bool MentionsWhenRequired(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var compact = Compact(text);
        return (compact.Length > 0 && WhenRequiredWords.Any(word => compact.Contains(word, StringComparison.Ordinal))) || AsReq().IsMatch(text);
    }

    /// <summary>"as req" or "as req." as words of their own: not "as requested".</summary>
    [GeneratedRegex(@"\bas\W*req\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex AsReq();

    /// <summary>
    /// The text's letters and digits, upper-case, with no spaces, punctuation, accents or (in Hindi and Tamil) vowel signs.
    /// It is decomposed first, so a Hindi letter with a dot below compacts alike whether it was typed as one character or as
    /// the letter and the dot.
    /// </summary>
    private static string Compact(string text)
    {
        string decomposed;
        try
        {
            decomposed = text.Normalize(NormalizationForm.FormD);
        }
        catch (ArgumentException)
        {
            decomposed = text;
        }

        return new string([.. decomposed.Where(char.IsLetterOrDigit)]).ToUpperInvariant();
    }

    /// <summary>
    /// The most doses a least time between doses allows in any 24 hours: 6 four-hourly, 5 five-hourly (at 0, 5, 10, 15
    /// and 20 hours; the sixth would be at 25), 4 seven-hourly.
    /// </summary>
    public static int MostDosesIn24Hours(decimal minIntervalHours) =>
        minIntervalHours <= 0 ? throw new ArgumentOutOfRangeException(nameof(minIntervalHours)) : (int)Math.Ceiling(24m / minIntervalHours);

    public static decimal? ParseCustomFrequency(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var value = ReplaceVulgarFractions(text.Trim().ToLowerInvariant());
        if (HasOtherDigits(value))
        {
            return null;
        }

        if (TimesOfDayPattern().IsMatch(value))
        {
            var total = value.Split('-').Sum(part => decimal.Parse(part.Trim(), Invariant));
            return total > 0 ? total : null;
        }

        var hourly = HourlyPattern().Match(value);
        if (hourly.Success && int.TryParse(hourly.Groups[1].Value, NumberStyles.None, Invariant, out var hours) && hours is >= 1 and <= 24)
        {
            return 24m / hours;
        }

        return value switch
        {
            _ when value.Contains("alternate", StringComparison.Ordinal) || value.Contains("every other day", StringComparison.Ordinal) => 0.5m,
            _ when value.Contains("thrice weekly", StringComparison.Ordinal) || value.Contains("three times a week", StringComparison.Ordinal) => 3m / 7m,
            _ when value.Contains("twice weekly", StringComparison.Ordinal) || value.Contains("twice a week", StringComparison.Ordinal) => 2m / 7m,
            _ when value.Contains("week", StringComparison.Ordinal) => 1m / 7m,
            _ => FixedDosesPerDay.TryGetValue(value, out var perDay) ? perDay : null,
        };
    }

    /// <summary>
    /// The custom frequencies, in words, that are read as a fixed number of doses a day (lower case, as
    /// <see cref="ParseCustomFrequency"/> reads them). The ward round schedules each of them as the round frequency of
    /// that many doses a day (<c>DoseSchedule</c>), and a test keeps the two lists together.
    /// </summary>
    public static IReadOnlyDictionary<string, decimal> FixedDosesPerDay { get; } = new Dictionary<string, decimal>(StringComparer.Ordinal)
    {
        ["once daily"] = 1m,
        ["once a day"] = 1m,
        ["daily"] = 1m,
        ["twice daily"] = 2m,
        ["twice a day"] = 2m,
        ["thrice daily"] = 3m,
        ["three times a day"] = 3m,
        ["three times daily"] = 3m,
        ["four times a day"] = 4m,
        ["four times daily"] = 4m,
    };

    /// <summary>
    /// Per-unit strengths in mg, in label order ("400 mg + 325 mg" → 400, 325). Empty for liquids, IU or percentages, for a
    /// unit that is not a mass ("5000 units"), and for digits other than 0 to 9: none is read as milligrams.
    /// </summary>
    public static IReadOnlyList<decimal> ParseStrengthMg(string? strength)
    {
        if (string.IsNullOrWhiteSpace(strength))
        {
            return [];
        }

        var text = strength.ToLowerInvariant();
        if (HasOtherDigits(text) || ConcentrationPart().IsMatch(text) || text.Contains("ml", StringComparison.Ordinal))
        {
            return [];
        }

        var parts = StrengthPart().Matches(text)
            .Select(m => (Value: decimal.Parse(m.Groups["num"].Value, Invariant), Unit: m.Groups["unit"].Success ? m.Groups["unit"].Value : null))
            .ToList();
        if (parts.Count == 0 || parts.Any(p => p.Unit is not (null or "mg" or "mcg" or "µg" or "μg" or "gm" or "g")))
        {
            return [];
        }

        // "400/325 mg": a trailing unit applies to the bare numbers before it; no unit at all means mg.
        var result = new List<decimal>(parts.Count);
        for (var i = 0; i < parts.Count; i++)
        {
            var unit = parts[i].Unit ?? parts.Skip(i + 1).Select(p => p.Unit).FirstOrDefault(u => u is not null) ?? "mg";
            result.Add(ToMg(parts[i].Value, unit));
        }

        return result;
    }

    /// <summary>Concentrations in mg per ml ("250 mg/5 ml" → 50); none in digits other than 0 to 9.</summary>
    public static IReadOnlyList<decimal> ParseConcentrationMgPerMl(string? strength)
    {
        if (string.IsNullOrWhiteSpace(strength) || HasOtherDigits(strength))
        {
            return [];
        }

        return ConcentrationPart().Matches(strength.ToLowerInvariant())
            .Select(m =>
            {
                var mg = ToMg(decimal.Parse(m.Groups["num"].Value, Invariant), m.Groups["unit"].Value);
                var volume = m.Groups["vol"].Success ? decimal.Parse(m.Groups["vol"].Value, Invariant) : 1m;
                return volume > 0 ? mg / volume : 0m;
            })
            .Where(v => v > 0)
            .ToList();
    }

    /// <summary>
    /// Units to dispense for solid forms: units per dose × doses per day × days (weekly doses counted per week),
    /// rounded up to whole units. Null when it cannot be computed safely (liquids, SOS without a maximum…).
    /// </summary>
    public static decimal? QuantityToDispense(string dose, string? strength, DoseFrequency frequency, string? customFrequency, decimal? dosesPerDay, int durationDays)
    {
        var amount = ParseDose(dose);
        if (amount is null || durationDays <= 0)
        {
            return null;
        }

        decimal? unitsPerDose = amount.Unit switch
        {
            AmountUnit.Count => amount.Value,
            AmountUnit.Mg when ParseStrengthMg(strength) is [var unitMg] && unitMg > 0 && amount.Value % (unitMg / 2m) == 0 => amount.Value / unitMg,
            _ => null,
        };
        if (unitsPerDose is not > 0)
        {
            return null;
        }

        if (frequency == DoseFrequency.STAT)
        {
            return Math.Ceiling(unitsPerDose.Value);
        }

        if (frequency == DoseFrequency.Weekly && dosesPerDay is null)
        {
            return Math.Ceiling(Math.Ceiling(durationDays / 7m) * unitsPerDose.Value);
        }

        var perDay = DosesPerDay(frequency, customFrequency, dosesPerDay);
        return perDay is > 0 ? Math.Ceiling(unitsPerDose.Value * perDay.Value * durationDays) : null;
    }

    public static decimal ToMg(decimal value, string unit) => unit switch
    {
        "g" or "gm" => value * 1000m,
        "mcg" or "µg" or "μg" => value / 1000m,
        _ => value,
    };

    /// <summary>
    /// Whether <paramref name="text"/> has a digit other than 0 to 9 ("५००"): such a number is not read, as decimal.Parse
    /// cannot read it, and reading the digits around it alone would read another number ("1 ५०० mg" as 1 mg).
    /// </summary>
    private static bool HasOtherDigits(string text) => text.Any(c => char.IsDigit(c) && !char.IsAsciiDigit(c));

    /// <summary>A number's digits and decimal point, without the commas and spaces that group its thousands.</summary>
    private static string WithoutGroupSeparators(string number) =>
        new([.. number.Where(c => c is not (',' or ' ' or '\u00a0' or '\u202f'))]);

    private static string ReplaceVulgarFractions(string text) =>
        text.Replace("1½", "1.5", StringComparison.Ordinal)
            .Replace("½", "0.5", StringComparison.Ordinal)
            .Replace("¼", "0.25", StringComparison.Ordinal)
            .Replace("¾", "0.75", StringComparison.Ordinal);
}
