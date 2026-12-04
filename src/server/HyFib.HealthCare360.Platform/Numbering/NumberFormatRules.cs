using System.Globalization;
using System.Text;

namespace HyFib.HealthCare360.Platform.Numbering;

/// <summary>What an administrator asks to change in one series, and what the rules need to know about the hospital.</summary>
public sealed record NumberFormatChange
{
    public required NumberSeriesDefinition Series { get; init; }

    public required string Format { get; init; }

    public required NumberResetPolicy ResetPolicy { get; init; }

    /// <summary>The next number to issue, when the administrator sets it.</summary>
    public long? StartAt { get; init; }

    /// <summary>The format in use now (the default until the series is first changed).</summary>
    public required string CurrentFormat { get; init; }

    public required NumberResetPolicy CurrentResetPolicy { get; init; }

    /// <summary>
    /// The formats this series used before the one in use, as its changes were audited (<c>numbering.changed</c>): the numbers
    /// they issued stay, and a changed format must not make them again either.
    /// </summary>
    public IReadOnlyCollection<string> EarlierFormats { get; init; } = [];

    /// <summary>
    /// Every reset policy the series had since its first audited change (each change's from and to): when they and the
    /// policies now are one, its count started again only at that policy's boundaries.
    /// </summary>
    public IReadOnlyCollection<NumberResetPolicy> EarlierResetPolicies { get; init; } = [];

    /// <summary>The last number issued in the current period (0 if none yet).</summary>
    public long LastNumber { get; init; }

    public int FacilityCount { get; init; } = 1;

    /// <summary>The length of the longest facility code in use ({FAC} is at most 6 letters).</summary>
    public int LongestFacilityCode { get; init; } = NumberFormatRules.MaxFacilityCodeLength;

    /// <summary>The formats of the other series, which a changed format must differ from.</summary>
    public IReadOnlyCollection<OtherNumberFormat> OtherFormats { get; init; } = [];

    /// <summary>
    /// The facility code this series' numbers carry for {FAC}: the facility's own for a per-facility series, the main
    /// facility's for a shared one. Null when unknown, and {FAC} is then compared as written.
    /// </summary>
    public string? FacilityCode { get; init; }
}

/// <summary>
/// Another format now in use, whether that is its series' default, and the facility code its numbers carry for {FAC}
/// (null when unknown). <paramref name="SameSeries"/>: the series being changed, as another facility has it.
/// </summary>
public sealed record OtherNumberFormat(string Name, string Format, bool IsDefault, string? FacilityCode = null, bool SameSeries = false);

/// <summary>How long the numbers of a format can get, part by part (<paramref name="CheckDigit"/>: 1 for {CHK}).</summary>
public sealed record NumberFormatLength(int FacilityCode, int Date, int RunningNumber, int FixedText, int CheckDigit = 0)
{
    public int Total => FacilityCode + Date + RunningNumber + FixedText + CheckDigit;
}

/// <summary>
/// The rules a number format must follow before an administrator may save it, with messages written for them. The staff
/// app checks the same rules as the administrator types (<c>modules/numbering/numberFormat.ts</c>); keep the two alike.
/// </summary>
public static class NumberFormatRules
{
    public const string FormatField = "format";
    public const string ResetPolicyField = "resetPolicy";
    public const string StartAtField = "startAt";

    /// <summary>The longest format the database keeps.</summary>
    public const int FormatColumnLength = 64;

    public const int MaxSequenceWidth = 12;

    /// <summary>A running number is measured as at least this many digits: it grows past its padding over the years.</summary>
    public const int AssumedSequenceDigits = 8;

    public const int MaxFacilityCodeLength = 6;

    /// <summary>GST rules 46(b), 49(b) and 53(1)(b): an invoice's, bill of supply's or note's serial number has at most 16 characters.</summary>
    public const int GstMaxLength = 16;

    /// <summary>
    /// A GST document's running number, when its numbers start again at least every year, is measured at its padding and
    /// at least this many digits: a facility's documents of one year. One that never starts again grows past any padding,
    /// and is measured at <see cref="AssumedSequenceDigits"/>.
    /// </summary>
    public const int GstAssumedSequenceDigits = 6;

    /// <summary>What is wrong with how a format is written, most important first (nothing when it is well formed).</summary>
    public static IReadOnlyList<string> FormatProblems(string? format)
    {
        if (string.IsNullOrWhiteSpace(format))
        {
            return ["Enter a format, for example {FAC}{YY}{SEQ:6}."];
        }

        var problems = new List<string>();
        if (format.Length > FormatColumnLength)
        {
            problems.Add($"Use at most {FormatColumnLength} characters.");
        }

        var parts = NumberFormat.Parse(format);
        if (parts.Any(p => p.Kind == NumberFormatPartKind.Unclosed))
        {
            problems.Add("A { has no closing }. Parts in braces look like {YY} or {SEQ:6}.");
        }

        var unknown = parts.Where(p => p.Kind == NumberFormatPartKind.Unknown).Select(p => p.Text).Distinct(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
        {
            problems.Add($"{JoinWords(unknown, "and")} {(unknown.Count == 1 ? "is not a part" : "are not parts")} a number can have. " +
                         "Use {FAC}, {YYYY}, {YY}, {MM}, {DD}, {SEQ:n} and {CHK}.");
        }

        var notAllowed = parts.Where(p => p.Kind == NumberFormatPartKind.Text).SelectMany(p => p.Text).Where(c => !IsFixedTextCharacter(c)).ToList();
        if (notAllowed.Count > 0)
        {
            problems.Add($"Outside the braces use only capital letters A to Z, digits, - and /. Not allowed: {DescribeCharacters(notAllowed)}.");
        }

        var sequences = parts.Where(p => p.Kind == NumberFormatPartKind.Sequence).ToList();
        if (sequences.Count == 0)
        {
            problems.Add("Add {SEQ} or {SEQ:n} for the running number.");
        }
        else if (sequences.Count > 1)
        {
            problems.Add("Use the running number {SEQ} only once.");
        }

        if (sequences.Any(s => s.Width is < 1 or > MaxSequenceWidth))
        {
            problems.Add($"In {{SEQ:n}}, n is the number of digits and must be from 1 to {MaxSequenceWidth}.");
        }

        // The check digit is worked out from the digits before it: once, and last, so the running number comes before it.
        var checks = parts.Count(p => p.Kind == NumberFormatPartKind.CheckDigit);
        if (checks > 1)
        {
            problems.Add("Use the check digit {CHK} only once.");
        }
        else if (checks == 1 && parts[^1].Kind != NumberFormatPartKind.CheckDigit)
        {
            problems.Add("Put the check digit {CHK} at the end, after the running number: it checks every digit before it.");
        }

        return problems;
    }

    /// <summary>
    /// The longest number <paramref name="format"/> can make: the facility code at <paramref name="facilityCodeLength"/>
    /// letters, the date parts, the running number at its padding or <see cref="AssumedSequenceDigits"/> digits, whichever
    /// is more, its check digit, and the fixed text.
    /// </summary>
    public static NumberFormatLength LongestNumber(string format, int facilityCodeLength)
    {
        int facility = 0, date = 0, sequence = 0, text = 0, check = 0;
        foreach (var part in NumberFormat.Parse(format))
        {
            switch (part.Kind)
            {
                case NumberFormatPartKind.FacilityCode:
                    facility += facilityCodeLength;
                    break;
                case NumberFormatPartKind.Year:
                    date += 4;
                    break;
                case NumberFormatPartKind.ShortYear or NumberFormatPartKind.Month or NumberFormatPartKind.Day:
                    date += 2;
                    break;
                case NumberFormatPartKind.Sequence:
                    sequence += Math.Max(part.Width ?? 0, AssumedSequenceDigits);
                    break;
                case NumberFormatPartKind.CheckDigit:
                    check++;
                    break;
                default:
                    text += part.Text.Length;
                    break;
            }
        }

        return new NumberFormatLength(facility, date, sequence, text, check);
    }

    /// <summary>
    /// The longest GST document number <paramref name="format"/> can make within a year (<see cref="GstAssumedSequenceDigits"/>),
    /// or ever when its numbers never start again, with the facility code at <paramref name="facilityCodeLength"/> letters.
    /// </summary>
    public static NumberFormatLength GstLongestNumber(string format, NumberResetPolicy policy, int facilityCodeLength)
    {
        var length = LongestNumber(format, facilityCodeLength);
        var width = NumberFormat.Parse(format).Where(p => p.Kind == NumberFormatPartKind.Sequence).Select(p => p.Width ?? 0).DefaultIfEmpty(0).Max();
        var digits = policy == NumberResetPolicy.Never ? Math.Max(width, AssumedSequenceDigits) : Math.Max(width, GstAssumedSequenceDigits);
        return length with { RunningNumber = digits };
    }

    /// <summary>
    /// What stops <paramref name="format"/> from numbering a GST document (<see cref="NumberSeriesDefinition.GstDocument"/>):
    /// numbers longer than 16 characters (GST rule 46) with the longest facility code in use, and numbers that can start
    /// with 0, which the e-invoice portal refuses (its document number is <c>[A-Z1-9][A-Z0-9/-]{0,15}</c>).
    /// </summary>
    public static IReadOnlyList<string> GstProblems(string format, NumberResetPolicy policy, int facilityCodeLength)
    {
        var problems = new List<string>();
        var length = GstLongestNumber(format, policy, facilityCodeLength);
        if (length.Total > GstMaxLength)
        {
            var pieces = new List<string>();
            if (length.FacilityCode > 0)
            {
                pieces.Add($"facility code {length.FacilityCode}");
            }

            if (length.Date > 0)
            {
                pieces.Add($"date {length.Date}");
            }

            pieces.Add(policy == NumberResetPolicy.Never
                ? $"running number {length.RunningNumber}, since it never starts again"
                : $"running number {length.RunningNumber}");
            if (length.CheckDigit > 0)
            {
                pieces.Add($"check digit {length.CheckDigit}");
            }

            if (length.FixedText > 0)
            {
                pieces.Add($"fixed text {length.FixedText}");
            }

            problems.Add($"GST rule 46 allows at most {GstMaxLength} characters in an invoice or note number; numbers in this format can reach {length.Total} " +
                         $"({string.Join(", ", pieces)}). Shorten the fixed text, use {{YY}} instead of {{YYYY}}, or use fewer digits in {{SEQ:n}}" +
                         (policy == NumberResetPolicy.Never ? ", and start again every year." : "."));
        }

        var parsed = NumberFormat.Parse(format);
        if (parsed.Count > 0 && (parsed[0].Kind is NumberFormatPartKind.Sequence or NumberFormatPartKind.Month or NumberFormatPartKind.Day
                                 || (parsed[0].Kind == NumberFormatPartKind.Text && parsed[0].Text.StartsWith('0'))))
        {
            problems.Add("The e-invoice portal refuses invoice and note numbers that start with 0. Start the format with a letter, {FAC} or the year.");
        }

        return problems;
    }

    /// <summary>
    /// Why numbers that restart with <paramref name="policy"/> cannot use <paramref name="format"/>: without the date parts
    /// of the period, the same numbers would be issued again after the restart. Null when they can.
    /// </summary>
    public static string? ResetProblem(string format, NumberResetPolicy policy)
    {
        var kinds = NumberFormat.Parse(format).Select(p => p.Kind).ToHashSet();
        var year = kinds.Contains(NumberFormatPartKind.Year) || kinds.Contains(NumberFormatPartKind.ShortYear);
        var month = kinds.Contains(NumberFormatPartKind.Month);
        var day = kinds.Contains(NumberFormatPartKind.Day);
        return policy switch
        {
            NumberResetPolicy.Yearly when !year =>
                "Numbers that start again every year must contain the year ({YY} or {YYYY}), or numbers from earlier years would be issued again.",
            NumberResetPolicy.Monthly when !(year && month) =>
                "Numbers that start again every month must contain the year and the month ({YY} or {YYYY}, and {MM}), or earlier numbers would be issued again.",
            NumberResetPolicy.Daily when !(year && month && day) =>
                "Numbers that start again every day must contain the year, the month and the day ({YY} or {YYYY}, {MM} and {DD}), or earlier numbers would be issued again.",
            _ => null,
        };
    }

    /// <summary>
    /// How the numbers of <paramref name="format"/> read with every run of digits (the date parts, the running number, its
    /// check digit and digits in the fixed text) taken as one place, "#": {FAC}OB{YY}{SEQ:7}, {FAC}OB{SEQ:9} and
    /// {FAC}OB26{SEQ} all read "{FAC}OB#". Two formats that read alike can make the same number: once a running number
    /// outgrows its padding ({SEQ:6} reaching 1000000 matches {SEQ:7}), in the year written into one of them, or as {SEQ}
    /// and {SEQ:1}. With <paramref name="facilityCode"/>, {FAC} reads as that code, so {FAC}AB{SEQ} and AB{FAC}{SEQ} both
    /// read "ABAB#" at facility AB; without it, {FAC} stays as written.
    /// </summary>
    public static string Outline(string format, string? facilityCode = null)
    {
        var outline = new StringBuilder();
        void Digits()
        {
            if (outline.Length == 0 || outline[^1] != '#')
            {
                outline.Append('#');
            }
        }

        void Characters(string text)
        {
            foreach (var c in text)
            {
                if (char.IsAsciiDigit(c))
                {
                    Digits();
                }
                else
                {
                    outline.Append(c);
                }
            }
        }

        foreach (var part in NumberFormat.Parse(format))
        {
            switch (part.Kind)
            {
                case NumberFormatPartKind.Year or NumberFormatPartKind.ShortYear or NumberFormatPartKind.Month
                    or NumberFormatPartKind.Day or NumberFormatPartKind.Sequence or NumberFormatPartKind.CheckDigit:
                    Digits();
                    break;
                case NumberFormatPartKind.Text:
                    Characters(part.Text);
                    break;
                case NumberFormatPartKind.FacilityCode when facilityCode is not null:
                    Characters(facilityCode);
                    break;
                default:
                    outline.Append(part.Text);
                    break;
            }
        }

        return outline.ToString();
    }

    /// <summary>
    /// The largest next number <paramref name="format"/> allows: as many digits as the running number is measured with,
    /// or for a locked series its padding, so that its numbers keep the shape other systems read. Null when the format
    /// has no single, valid running number.
    /// </summary>
    public static long? LargestStartAt(NumberSeriesDefinition series, string format)
    {
        var sequences = NumberFormat.Parse(format).Where(p => p.Kind == NumberFormatPartKind.Sequence).ToList();
        if (sequences is not [{ Width: null or (>= 1 and <= MaxSequenceWidth) } sequence])
        {
            return null;
        }

        var digits = series.IsLocked ? sequence.Width ?? AssumedSequenceDigits : Math.Max(sequence.Width ?? 0, AssumedSequenceDigits);
        var largest = 0L;
        for (var digit = 0; digit < digits; digit++)
        {
            largest = (largest * 10) + 9;
        }

        return largest;
    }

    /// <summary>
    /// Everything that stops the change from being saved, keyed by the request field it is about (empty when it can be
    /// saved). The format is checked in full when it or the reset changes; only the next number otherwise. A locked
    /// series' format and reset are refused before these rules (see the endpoint).
    /// </summary>
    public static IReadOnlyDictionary<string, string[]> Check(NumberFormatChange change)
    {
        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Add(string field, string message)
        {
            if (!errors.TryGetValue(field, out var messages))
            {
                errors[field] = messages = [];
            }

            messages.Add(message);
        }

        var series = change.Series;
        var formatChanged = !string.Equals(change.Format, change.CurrentFormat, StringComparison.Ordinal);
        var resetChanged = change.ResetPolicy != change.CurrentResetPolicy;
        var syntax = FormatProblems(change.Format);
        foreach (var problem in syntax)
        {
            Add(FormatField, problem);
        }

        if (syntax.Count == 0 && (formatChanged || resetChanged))
        {
            if (ResetProblem(change.Format, change.ResetPolicy) is { } resetProblem)
            {
                Add(ResetPolicyField, resetProblem);
            }

            var parts = NumberFormat.Parse(change.Format);
            if (series.RequiresFacilityCode && parts.All(p => p.Kind != NumberFormatPartKind.FacilityCode))
            {
                Add(FormatField, "Add {FAC}. " + series.FacilityCodeReason);
            }
            else if (series.PerFacility && change.FacilityCount > 1 && parts.All(p => p.Kind != NumberFormatPartKind.FacilityCode))
            {
                Add(FormatField, "Add {FAC}. Each facility counts its own numbers, so without the facility code two facilities would issue the same numbers.");
            }

            var length = LongestNumber(change.Format, Math.Clamp(change.LongestFacilityCode, 0, MaxFacilityCodeLength));
            if (length.Total > series.MaxLength)
            {
                Add(FormatField, TooLong(series, parts, length));
            }

            if (series.GstDocument)
            {
                foreach (var problem in GstProblems(change.Format, change.ResetPolicy, Math.Clamp(change.LongestFacilityCode, 0, MaxFacilityCodeLength)))
                {
                    Add(FormatField, problem);
                }
            }

            // Two series whose numbers read alike, with their facility codes in place of {FAC}, can issue the same numbers
            // (OP and IP bills share a table). Two defaults that look alike were chosen that way and are kept apart by
            // their tables, so restoring a default is always allowed.
            var same = formatChanged
                ? change.OtherFormats.FirstOrDefault(other => Alike(change.Format, change.FacilityCode, other.Format, other.FacilityCode)
                                                              && !(other.IsDefault && string.Equals(change.Format, series.DefaultFormat, StringComparison.Ordinal)))
                : null;
            if (same is not null)
            {
                Add(FormatField, SameNumbersMessage(change, same));
            }

            if (formatChanged && IssuedNumbersMessage(change) is { } issued)
            {
                Add(FormatField, issued);
            }
            else if (formatChanged && EarlierNumbersMessage(change) is { } earlier)
            {
                Add(FormatField, earlier);
            }
        }

        if (change.StartAt is { } startAt)
        {
            if (series.FirstNumber > 1 && startAt < series.FirstNumber)
            {
                Add(StartAtField, $"The next number must be {series.FirstNumber.ToString(CultureInfo.InvariantCulture)} or more, so that these numbers keep the shape other systems read.");
            }
            else if (startAt < 1)
            {
                Add(StartAtField, "Enter a number of 1 or more.");
            }
            else if (startAt <= change.LastNumber)
            {
                Add(StartAtField, $"Number {change.LastNumber} has already been issued{PeriodWords(change.CurrentResetPolicy)}. Enter a number above {change.LastNumber}.");
            }
            else if (syntax.Count == 0 && LargestStartAt(series, change.Format) is { } largest && startAt > largest)
            {
                Add(StartAtField, series.IsLocked
                    ? $"The next number can be at most {largest.ToString(CultureInfo.InvariantCulture)}, so that these numbers keep the shape other systems read."
                    : $"The next number can have at most {largest.ToString(CultureInfo.InvariantCulture).Length} digits.");
            }
        }

        return errors.ToDictionary(e => e.Key, e => e.Value.ToArray(), StringComparer.Ordinal);
    }

    /// <summary>
    /// Whether <paramref name="format"/> and <paramref name="other"/> can make the same number, with the facility codes in
    /// place of {FAC} (as written where a code is null). A number is characters (letters, -, / and the facility code's)
    /// and runs of digits. Two numbers can only be equal when their characters are the same in the same places, as
    /// <see cref="Outline"/> shows, and each pair of digit runs can come out the same: lengths that can meet, and the same
    /// fixed digits where both start or end with some. So {SEQ:6} and {SEQ:7}, or {YY}{SEQ} and 26{SEQ}, can make the same
    /// number, while B1{SEQ} and B2{SEQ}, or {FAC}OB{SEQ} at facilities NH1 and NH2, never can. Dates are taken as any
    /// digits and running numbers as growing without end, so formats that might meet are never missed.
    /// </summary>
    public static bool CanMakeSameNumbers(string format, string? facilityCode, string other, string? otherFacilityCode)
    {
        var shape = Shape(format, facilityCode);
        var otherShape = Shape(other, otherFacilityCode);
        return shape.Count == otherShape.Count && shape.Zip(otherShape).All(pair => pair.First.Run is { } run
            ? pair.Second.Run is { } otherRun && run.CanMeet(otherRun)
            : pair.Second.Run is null && pair.First.Character == pair.Second.Character);
    }

    /// <summary>The characters and digit runs of the numbers a format makes, in order.</summary>
    private static List<ShapePiece> Shape(string format, string? facilityCode)
    {
        var pieces = new List<ShapePiece>();
        var run = new List<(char? Digit, int Length, bool Grows)>();
        void EndRun()
        {
            if (run.Count == 0)
            {
                return;
            }

            var prefix = string.Concat(run.TakeWhile(e => e.Digit is not null).Select(e => e.Digit!.Value));
            var suffix = string.Concat(Enumerable.Reverse(run).TakeWhile(e => e.Digit is not null).Select(e => e.Digit!.Value).Reverse());
            var length = run.Sum(e => e.Length);
            pieces.Add(new ShapePiece('#', new DigitRun(prefix, suffix, length, run.Any(e => e.Grows) ? null : length)));
            run.Clear();
        }

        void Characters(string text)
        {
            foreach (var c in text)
            {
                if (char.IsAsciiDigit(c))
                {
                    run.Add((c, 1, false));
                }
                else
                {
                    EndRun();
                    pieces.Add(new ShapePiece(c, null));
                }
            }
        }

        foreach (var part in NumberFormat.Parse(format))
        {
            switch (part.Kind)
            {
                case NumberFormatPartKind.Year:
                    run.Add((null, 4, false));
                    break;
                case NumberFormatPartKind.ShortYear or NumberFormatPartKind.Month or NumberFormatPartKind.Day:
                    run.Add((null, 2, false));
                    break;
                case NumberFormatPartKind.Sequence:
                    // A running number is at least its padding long (and at least one digit), and grows past it.
                    run.Add((null, Math.Max(Math.Min(part.Width ?? 0, MaxSequenceWidth), 1), true));
                    break;
                case NumberFormatPartKind.CheckDigit:
                    run.Add((null, 1, false));
                    break;
                case NumberFormatPartKind.FacilityCode when facilityCode is not null:
                    Characters(facilityCode);
                    break;
                default:
                    Characters(part.Text);
                    break;
            }
        }

        EndRun();
        return pieces;
    }

    /// <summary>A character of a number, or (with <paramref name="Run"/>) a run of digits.</summary>
    private readonly record struct ShapePiece(char Character, DigitRun? Run);

    /// <summary>
    /// A run of digits: the fixed digits it starts and ends with (all of them when nothing in it varies), and how long it
    /// can be (no limit when a running number is in it).
    /// </summary>
    private sealed record DigitRun(string Prefix, string Suffix, int MinLength, int? MaxLength)
    {
        public bool CanMeet(DigitRun other) =>
            Math.Max(MinLength, other.MinLength) <= Math.Min(MaxLength ?? int.MaxValue, other.MaxLength ?? int.MaxValue)
            && (Prefix.StartsWith(other.Prefix, StringComparison.Ordinal) || other.Prefix.StartsWith(Prefix, StringComparison.Ordinal))
            && (Suffix.EndsWith(other.Suffix, StringComparison.Ordinal) || other.Suffix.EndsWith(Suffix, StringComparison.Ordinal));
    }

    /// <summary>Why <paramref name="other"/> can make the numbers the change would make, and what to do about it.</summary>
    private static string SameNumbersMessage(NumberFormatChange change, OtherNumberFormat other)
    {
        var fix = other.SameSeries
            ? "Change the letters, - or / so the two facilities' numbers can be told apart."
            : "Change the letters, - or / so the two kinds of number can be told apart.";
        var withCode = new[] { (change.Format, change.FacilityCode), (other.Format, other.FacilityCode) }
            .Where(f => f.FacilityCode is not null && HasFacilityCode(f.Format))
            .Select(f => f.FacilityCode!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // Alike as written, and not because of where a code is filled in: the plainer explanations apply.
        var codesAgree = withCode.Count <= 1 && HasFacilityCode(change.Format) == HasFacilityCode(other.Format);
        if (codesAgree && string.Equals(other.Format, change.Format, StringComparison.Ordinal))
        {
            return $"{other.Name} already uses this format. Change the fixed text so the two kinds of number can be told apart.";
        }

        if (codesAgree && CanMakeSameNumbers(other.Format, null, change.Format, null))
        {
            return $"{other.Name} uses {other.Format}, which can make the same numbers: the two differ only in digits, dates or the length of the running number. {fix}";
        }

        var codes = withCode.Count == 1 ? $"code {withCode[0]}" : $"codes {JoinWords(withCode, "and")}";
        return $"{other.Name} uses {other.Format}. With the facility {codes} in place of {{FAC}}, the two can make the same numbers. {fix}";
    }

    /// <summary>
    /// Why the changed format can make numbers this series has issued already, or null when it cannot. Numbers already
    /// issued keep the format they were made in (with {FAC} in front of a stored format that lacks it, for a series that
    /// must carry it), and the count goes on from them after the change, but a new format that can make the same numbers
    /// makes them again: OP bills counted every year as {FAC}OB{YY}{SEQ:6}, changed to start again every month as
    /// {FAC}OB{YY}{MM}{SEQ:4}, make bill 110001 of the year again on 1 November as the month's first. The check is that of
    /// two series (<see cref="CanMakeSameNumbers"/>), with one exception: a format that differs from the one in use only
    /// in the running number's padding ({SEQ:6} to {SEQ:7}), when that one contains the date of its period, never makes a
    /// number again. Its numbers equal earlier ones only with the same running number and the same date parts, and the
    /// count goes on past every number issued in the current period (the next number set is above them too), while the
    /// date parts of every earlier period differ.
    /// </summary>
    private static string? IssuedNumbersMessage(NumberFormatChange change)
    {
        var issued = NumberSeriesService.WithFacilityCode(change.Series, change.CurrentFormat);
        if ((PaddingAlone(issued, change.Format) && ResetProblem(issued, change.CurrentResetPolicy) is null)
            || !Alike(change.Format, change.FacilityCode, issued, change.FacilityCode))
        {
            return null;
        }

        const string Fix = "Change the letters, - or / so that new numbers can be told apart from those already issued.";
        return HasFacilityCode(issued) == HasFacilityCode(change.Format) && CanMakeSameNumbers(issued, null, change.Format, null)
            ? $"This series has issued numbers in {issued}, which can make the same numbers: the two differ only in digits, dates or the length of the running number. {Fix}"
            : $"This series has issued numbers in {issued}. With the facility code {change.FacilityCode} in place of {{FAC}}, the two can make the same numbers. {Fix}";
    }

    /// <summary>
    /// Why the changed format can make numbers this series issued in a format it used before the one in use, or null. A
    /// format that can make the same numbers is refused, as for the format in use, with one exception: going back to an
    /// earlier format, or one that differs from it only in the running number's padding, when the series' count has
    /// started again only at the boundaries of one reset policy all along (never, for a series that never starts again)
    /// and that format contains the date of its period. The count then only went up within each period (a next number set
    /// must be above the last issued), so it is above every number the earlier format issued in the current period, and
    /// the earlier periods' numbers have other dates. Changed from a yearly A to a monthly B and back to A, B's count started
    /// again every month and would make A's numbers of the year again: refused.
    /// </summary>
    private static string? EarlierNumbersMessage(NumberFormatChange change)
    {
        var policies = change.EarlierResetPolicies.Append(change.CurrentResetPolicy).Append(change.ResetPolicy).ToHashSet();
        foreach (var format in change.EarlierFormats)
        {
            var issued = NumberSeriesService.WithFacilityCode(change.Series, format);
            if (!Alike(change.Format, change.FacilityCode, issued, change.FacilityCode)
                || (policies.Count == 1 && PaddingAlone(issued, change.Format) && ResetProblem(issued, change.ResetPolicy) is null))
            {
                continue;
            }

            const string Fix = "Change the letters, - or / so that new numbers can be told apart from those already issued.";
            return HasFacilityCode(issued) == HasFacilityCode(change.Format) && CanMakeSameNumbers(issued, null, change.Format, null)
                ? $"This series issued numbers in {issued} before, which can make the same numbers: the two differ only in digits, dates or the length of the running number. {Fix}"
                : $"This series issued numbers in {issued} before. With the facility code {change.FacilityCode} in place of {{FAC}}, the two can make the same numbers. {Fix}";
        }

        return null;
    }

    /// <summary>Whether two formats have the same parts in the same order, the running number's padding aside.</summary>
    private static bool PaddingAlone(string format, string other)
    {
        var parts = NumberFormat.Parse(format);
        var otherParts = NumberFormat.Parse(other);
        return parts.Count == otherParts.Count && parts.Zip(otherParts).All(pair => pair.First.Kind == pair.Second.Kind
            && (pair.First.Kind == NumberFormatPartKind.Sequence || string.Equals(pair.First.Text, pair.Second.Text, StringComparison.Ordinal)));
    }

    /// <summary>
    /// Whether two formats can make the same numbers: with their facility codes in place of {FAC}, or as written when a
    /// code they need is unknown.
    /// </summary>
    private static bool Alike(string format, string? facilityCode, string other, string? otherFacilityCode) =>
        (facilityCode is not null || !HasFacilityCode(format)) && (otherFacilityCode is not null || !HasFacilityCode(other))
            ? CanMakeSameNumbers(format, facilityCode, other, otherFacilityCode)
            : CanMakeSameNumbers(format, null, other, null);

    private static bool HasFacilityCode(string format) => NumberFormat.Parse(format).Any(p => p.Kind == NumberFormatPartKind.FacilityCode);

    private static string TooLong(NumberSeriesDefinition series, IReadOnlyList<NumberFormatPart> parts, NumberFormatLength length)
    {
        var pieces = new List<string>();
        if (length.FacilityCode > 0)
        {
            pieces.Add($"facility code {length.FacilityCode}");
        }

        if (length.Date > 0)
        {
            pieces.Add($"date {length.Date}");
        }

        pieces.Add($"running number {length.RunningNumber}");
        if (length.CheckDigit > 0)
        {
            pieces.Add($"check digit {length.CheckDigit}");
        }

        if (length.FixedText > 0)
        {
            pieces.Add($"fixed text {length.FixedText}");
        }

        var fixes = new List<string>();
        if (length.FixedText > 0)
        {
            fixes.Add("shorten the fixed text");
        }

        if (parts.Any(p => p.Kind == NumberFormatPartKind.Year))
        {
            fixes.Add("use {YY} instead of {YYYY}");
        }

        if (parts.Any(p => p.Kind == NumberFormatPartKind.Sequence && p.Width > AssumedSequenceDigits))
        {
            fixes.Add("use fewer digits in {SEQ:n}");
        }

        if (!series.PerFacility && length.FacilityCode > 0)
        {
            fixes.Add("leave out {FAC}");
        }

        var fix = fixes.Count == 0 ? "Leave out a part." : char.ToUpperInvariant(fixes[0][0]) + JoinWords(fixes, "or")[1..] + ".";
        return $"Numbers in this format can be up to {length.Total} characters long ({string.Join(", ", pieces)}), and only {series.MaxLength} fit. {fix}";
    }

    private static string PeriodWords(NumberResetPolicy policy) => policy switch
    {
        NumberResetPolicy.Yearly => " this year",
        NumberResetPolicy.Monthly => " this month",
        NumberResetPolicy.Daily => " today",
        _ => string.Empty,
    };

    private static bool IsFixedTextCharacter(char c) => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '-' or '/';

    /// <summary>"small letters, spaces and "."": the characters, in the order first seen, described for a reader.</summary>
    private static string DescribeCharacters(IEnumerable<char> characters)
    {
        var words = new List<string>();
        foreach (var c in characters)
        {
            var word = char.IsAsciiLetterLower(c) ? "small letters" : char.IsWhiteSpace(c) ? "spaces" : $"\"{c}\"";
            if (!words.Contains(word, StringComparer.Ordinal))
            {
                words.Add(word);
            }
        }

        return JoinWords(words, "and");
    }

    /// <summary>"a", "a and b", "a, b and c".</summary>
    private static string JoinWords(IReadOnlyList<string> words, string conjunction) => words.Count switch
    {
        0 => string.Empty,
        1 => words[0],
        _ => $"{string.Join(", ", words.Take(words.Count - 1))} {conjunction} {words[^1]}",
    };
}
