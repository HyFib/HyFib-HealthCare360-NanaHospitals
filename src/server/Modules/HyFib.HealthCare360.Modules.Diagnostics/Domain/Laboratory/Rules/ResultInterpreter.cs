using System.Globalization;

namespace HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;

/// <summary>A result as it will be printed, with its interpretation against the patient's reference interval.</summary>
public sealed record InterpretedResult(string ValueText, decimal? NumericValue, ResultFlag? Flag, string? ReferenceText);

/// <summary>
/// Parses and flags a raw result (pure; unit-tested). Numeric results accept analyser comparators ("&lt;0.005",
/// "&gt;600") so values beyond the measuring range are still flagged. Flags are computed on the unrounded value: a
/// potassium of 6.54 is critical against a limit of 6.5 even though it prints as "6.5".
/// </summary>
internal static class ResultInterpreter
{
    public const int MaxTextLength = 2000;

    /// <summary>Stored precision of numeric values (the column is numeric(18,4)).</summary>
    private const int StoredDecimals = 4;

    private static readonly string[] Comparators = ["<=", ">=", "<", ">"];

    /// <summary>Reads <paramref name="rawValue"/> as a result of <paramref name="test"/>.</summary>
    /// <param name="fromAnalyser">
    /// An analyser sent the value, not a person: its number is read without grouping (<see cref="InterpretNumeric"/>).
    /// </param>
    public static Result<InterpretedResult> Interpret(
        LabTest test, ReferenceRange? range, string? rawValue, string? organism = null, bool fromAnalyser = false)
    {
        var raw = rawValue?.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return Error.Field("value", $"Enter a result for {test.Name}.");
        }

        if (raw.Length > MaxTextLength)
        {
            return Error.Field("value", $"The result for {test.Name} is too long ({MaxTextLength} characters at most).");
        }

        var reference = ReferenceText(range, test.Decimals);
        switch (test.ResultType)
        {
            case LabResultType.Numeric:
                return InterpretNumeric(test, range, raw, reference, fromAnalyser);

            case LabResultType.Options:
                // The test's own answer, or the same answer written as analysers write it ("Neg" for Nil, "++" for 2+).
                var chosen = test.Options.Count == 0
                    ? raw
                    : test.Options.FirstOrDefault(o => string.Equals(o, raw, StringComparison.OrdinalIgnoreCase))
                      ?? AnalyserAnswers.Match(test.Options, raw);
                return chosen is null
                    ? Error.Field("value", $"Choose one of: {string.Join(", ", test.Options)}.")
                    : new InterpretedResult(chosen, null, TextFlag(range, chosen), reference);

            case LabResultType.Culture:
                return new InterpretedResult(raw, null, CultureFlag(range, raw, organism), reference);

            default:
                return new InterpretedResult(raw, null, TextFlag(range, raw), reference);
        }
    }

    /// <summary>
    /// Accepts "12.5", "-2.5", "&lt;0.01", "≥ 600", and, as a person types them, digits grouped by commas the Indian way
    /// ("1,20,000", "1,23,456.7") or the Western way ("120,000", "123,456.7"); an analyser's value with a comma is refused
    /// before it gets here (<see cref="InterpretNumeric"/>). A comma anywhere else is not grouping: a decimal comma
    /// ("0,3", "3,5") or a slip ("12,34") is not a number, so it is refused rather than read as 3 or 35 (DX-5), and so is a
    /// space between digits. Spaces after the comparator or the sign are allowed. The result sheet reads a number the same
    /// way (<c>parseNumericResult</c> in <c>lab/flags.ts</c>), so it previews what is stored; both are tested against
    /// <c>src/web/apps/staff/src/modules/lab/numericResults.json</c>.
    /// </summary>
    internal static bool TryParseNumeric(string raw, out string? comparator, out decimal value)
    {
        comparator = null;
        value = 0;
        var text = raw.Trim().Replace("≤", "<=", StringComparison.Ordinal).Replace("≥", ">=", StringComparison.Ordinal);
        foreach (var candidate in Comparators)
        {
            if (text.StartsWith(candidate, StringComparison.Ordinal))
            {
                comparator = candidate;
                text = text[candidate.Length..].TrimStart();
                break;
            }
        }

        var sign = string.Empty;
        if (text.StartsWith('-') || text.StartsWith('+'))
        {
            sign = text[..1];
            text = text[1..].TrimStart();
        }

        var point = text.IndexOf('.', StringComparison.Ordinal);
        var whole = point < 0 ? text : text[..point];
        var fraction = point < 0 ? string.Empty : text[(point + 1)..];
        if ((whole.Length == 0 && fraction.Length == 0) || !fraction.All(char.IsAsciiDigit) || !IsWholeNumber(whole))
        {
            return false;
        }

        var digits = (whole.Length == 0 ? "0" : whole.Replace(",", string.Empty, StringComparison.Ordinal)) + (fraction.Length == 0 ? string.Empty : "." + fraction);
        return decimal.TryParse(sign + digits, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// The digits before the decimal point: none (".5"), plain digits, or digits grouped by commas the Indian way (one or two
    /// digits, then groups of two, then a last group of three: 1,23,456) or the Western way (one to three digits, then groups
    /// of three: 123,456). A grouped number does not start with 0: "0,300" is a decimal comma, not three hundred.
    /// </summary>
    internal static bool IsWholeNumber(string whole)
    {
        if (!whole.Contains(',', StringComparison.Ordinal))
        {
            return whole.All(char.IsAsciiDigit);
        }

        var groups = whole.Split(',');
        if (groups.Any(g => g.Length == 0 || !g.All(char.IsAsciiDigit)) || groups[0][0] == '0' || groups[^1].Length != 3)
        {
            return false;
        }

        var first = groups[0].Length;
        var between = groups[1..^1];
        var western = first <= 3 && between.All(g => g.Length == 3);
        var indian = first <= 2 && between.All(g => g.Length == 2);
        return western || indian;
    }

    /// <summary>Flag for an exact numeric value. Limits are exclusive: a value equal to a limit is inside the interval.</summary>
    internal static ResultFlag? Classify(ReferenceRange range, decimal value)
    {
        if (range.CriticalLow is { } criticalLow && value < criticalLow)
        {
            return ResultFlag.CriticalLow;
        }

        if (range.CriticalHigh is { } criticalHigh && value > criticalHigh)
        {
            return ResultFlag.CriticalHigh;
        }

        if (range.Low is { } low && value < low)
        {
            return ResultFlag.Low;
        }

        if (range.High is { } high && value > high)
        {
            return ResultFlag.High;
        }

        return HasNumericLimits(range) ? ResultFlag.Normal : null;
    }

    /// <summary>
    /// "&lt;x": the true value may be anywhere below x. If the interval has a critical low, it is treated as possibly
    /// critical, which forces a documented review. It is Normal only when x itself is within an interval that has no lower
    /// limit. Otherwise the flag is left undetermined for manual review.
    /// </summary>
    internal static ResultFlag? ClassifyBelow(ReferenceRange range, decimal bound)
    {
        if (range.CriticalLow is not null)
        {
            return ResultFlag.CriticalLow;
        }

        if (range.Low is not null)
        {
            return ResultFlag.Low;
        }

        var ceiling = range.High ?? range.CriticalHigh;
        return ceiling is { } limit && bound <= limit ? ResultFlag.Normal : null;
    }

    /// <summary>"&gt;x": mirror image of <see cref="ClassifyBelow"/>.</summary>
    internal static ResultFlag? ClassifyAbove(ReferenceRange range, decimal bound)
    {
        if (range.CriticalHigh is not null)
        {
            return ResultFlag.CriticalHigh;
        }

        if (range.High is not null)
        {
            return ResultFlag.High;
        }

        var floor = range.Low ?? range.CriticalLow;
        return floor is { } limit && bound >= limit ? ResultFlag.Normal : null;
    }

    /// <summary>The reference text printed beside the result ("13.0 - 17.0", "Up to 40", "Non-reactive").</summary>
    internal static string? ReferenceText(ReferenceRange? range, int decimals)
    {
        if (range is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(range.Text))
        {
            return range.Text.Trim();
        }

        return (range.Low, range.High) switch
        {
            ({ } low, { } high) => $"{Format(low, decimals)} - {Format(high, decimals)}",
            (null, { } high) => $"Up to {Format(high, decimals)}",
            ({ } low, null) => $"{Format(low, decimals)} and above",
            _ => range.NormalValues.Count > 0 ? string.Join(" / ", range.NormalValues) : null,
        };
    }

    internal static string Format(decimal value, int decimals) =>
        Math.Round(value, Math.Clamp(decimals, 0, 6), MidpointRounding.AwayFromZero)
            .ToString("F" + Math.Clamp(decimals, 0, 6).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    /// <summary>
    /// A number, flagged against the interval. A person may group its digits (<see cref="TryParseNumeric"/>); an analyser
    /// may not (<paramref name="fromAnalyser"/>): HL7's NM and ASTM's numbers are digits and a decimal point, so a comma an
    /// analyser sends is a decimal comma ("2,345" from one set to a decimal comma is 2.345), never grouping. Read as
    /// grouping, it would be a thousand times the value (DX-5), so it is refused, and the analyser's result is kept among
    /// the unmatched results as an invalid value, as "9,0" is.
    /// </summary>
    private static Result<InterpretedResult> InterpretNumeric(LabTest test, ReferenceRange? range, string raw, string? reference, bool fromAnalyser)
    {
        if (fromAnalyser && raw.Contains(',', StringComparison.Ordinal))
        {
            return Error.Field("value",
                $"{test.Name} needs a number with a decimal point: the analyser sent {raw}, and a comma from an analyser may be a decimal comma, so it is not read. Set the analyser to send a decimal point.");
        }

        if (!TryParseNumeric(raw, out var comparator, out var number))
        {
            return Error.Field("value", raw.Contains(',', StringComparison.Ordinal)
                ? $"{test.Name} needs a number: write decimals with a point (3.5, not 3,5), and commas only between groups of digits (1,20,000 or 120,000)."
                : $"{test.Name} needs a number (for example 12.5, <0.01 or >600).");
        }

        var flag = range is null
            ? null
            : comparator switch
            {
                null => Classify(range, number),
                "<" or "<=" => ClassifyBelow(range, number),
                _ => ClassifyAbove(range, number),
            };

        var stored = Math.Round(number, StoredDecimals, MidpointRounding.AwayFromZero);
        return new InterpretedResult(comparator + Format(number, test.Decimals), stored, flag, reference);
    }

    private static ResultFlag? TextFlag(ReferenceRange? range, string value)
    {
        if (range is null)
        {
            return null;
        }

        if (range.CriticalValues.Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            return ResultFlag.Critical;
        }

        if (range.NormalValues.Count == 0)
        {
            return null;
        }

        return range.NormalValues.Contains(value, StringComparer.OrdinalIgnoreCase) ? ResultFlag.Normal : ResultFlag.Abnormal;
    }

    /// <summary>An isolated organism is always abnormal; listed organisms/growth statements can be critical (e.g. blood culture).</summary>
    private static ResultFlag? CultureFlag(ReferenceRange? range, string value, string? organism)
    {
        var hasOrganism = !string.IsNullOrWhiteSpace(organism);
        if (range is not null && hasOrganism && range.CriticalValues.Contains(organism!.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            return ResultFlag.Critical;
        }

        var flag = TextFlag(range, value);
        return hasOrganism && flag is null or ResultFlag.Normal ? ResultFlag.Abnormal : flag;
    }

    private static bool HasNumericLimits(ReferenceRange range) =>
        range.Low is not null || range.High is not null || range.CriticalLow is not null || range.CriticalHigh is not null;
}
