using System.Text.RegularExpressions;

namespace HyFib.HealthCare360.Modules.Billing.Domain;

/// <summary>What a pre-authorisation's or claim's codes text codes.</summary>
public enum InsuranceCodeKind
{
    /// <summary>Diagnoses, from the hospital's ICD catalogue: WHO ICD-10 (<c>K35.8</c>), or ICD-11 (<c>1A00</c>) where Medical records added it.</summary>
    Diagnosis = 0,

    /// <summary>Procedures: ICD-10-PCS (<c>0FT44ZZ</c>), or a PM-JAY HBP procedure (<c>SG039A</c>) for a scheme.</summary>
    Procedure,
}

/// <summary>One entry of a codes text: the code it starts with (upper case, without a dagger or asterisk mark), and the entry as typed.</summary>
public sealed record InsuranceCodeEntry(string Code, string Text);

/// <summary>
/// The codes in a pre-authorisation's or claim's codes text (MB-03), read as HC360 writes them
/// (<see cref="VerifiedEpisodeCoding.AsText"/>, <see cref="PreAuthorization.ProcedureText"/>): entries of a code and its
/// description, as in "L03.1 Cellulitis of other parts of limb; I10 Essential (primary) hypertension". An entry ends at a
/// semicolon or a line break, or at a comma followed by another code ("K35.8, I10"); a comma followed by words is part of
/// the description ("J18.9 Pneumonia, unspecified"), and so is a code-like word inside it ("D51.0 Vitamin B12 deficiency
/// anaemia"). A list's bullet or number before an entry is not part of it.
/// </summary>
public static partial class InsuranceCodeText
{
    private const int QuotedLength = 40;

    /// <summary>The longest code the hospital's catalogues hold.</summary>
    private const int MaxCodeLength = 16;

    /// <summary>The entries of a codes text that start with a code, in order; an entry that does not is left out.</summary>
    public static IReadOnlyList<InsuranceCodeEntry> Entries(string? text, InsuranceCodeKind kind) =>
        [.. Segments(text, kind).Where(s => s.Code is not null).Select(s => new InsuranceCodeEntry(s.Code!, s.Text))];

    /// <summary>
    /// The entries of a codes text that start with no code, as <see cref="Read"/> quotes them. In a text HC360 wrote, such an
    /// entry is the rest of a title cut at a semicolon or a line break of its own ("I10 Hypertension; unspecified").
    /// </summary>
    public static IEnumerable<string> Uncoded(string? text, InsuranceCodeKind kind) =>
        Segments(text, kind).Where(s => s.Code is null).Select(s => s.Text);

    /// <summary>
    /// The entries of a codes text, in order, each of which must start with a code: one that does not is refused against
    /// <paramref name="field"/>, quoted, with the form expected, unless it is one of <paramref name="kept"/> (as
    /// <see cref="Uncoded"/> gives them), which is left out.
    /// </summary>
    public static Result<IReadOnlyList<InsuranceCodeEntry>> Read(
        string? text, InsuranceCodeKind kind, string field, IReadOnlySet<string>? kept = null)
    {
        var entries = new List<InsuranceCodeEntry>();
        foreach (var (code, entry) in Segments(text, kind))
        {
            if (code is null && kept is not null && kept.Contains(entry))
            {
                continue;
            }

            if (code is null)
            {
                var quoted = entry.Length > QuotedLength ? entry[..(QuotedLength - 1)].TrimEnd() + "…" : entry;
                return Error.Field(field, kind == InsuranceCodeKind.Diagnosis
                    ? $"\"{quoted}\" does not start with an ICD-10 code. Write each diagnosis as its code and description, as in \"K35.8 Acute appendicitis\", and separate them with \";\"."
                    : $"\"{quoted}\" does not start with a procedure code. Write each procedure as its ICD-10-PCS (or HBP) code and description, as in \"0FT44ZZ Laparoscopic cholecystectomy\", and separate them with \";\".");
            }

            entries.Add(new InsuranceCodeEntry(code, entry));
        }

        return Result<IReadOnlyList<InsuranceCodeEntry>>.Ok(entries);
    }

    /// <summary>
    /// Whether <paramref name="code"/> (upper case) can be a code of <paramref name="kind"/> in the hospital's catalogues,
    /// which hold codes of up to 16 letters, digits and dots (and, for ICD-11 clusters, "&amp;" and "/"): a diagnosis code has
    /// at least three characters and a digit (<c>I10</c>, <c>L03.1</c>, <c>K358</c>, <c>1A00</c>, <c>2C25.0&amp;XH4846</c>); a
    /// procedure code has at least four, and a digit (<c>0FT44ZZ</c>, <c>SG039A</c>, <c>51.23</c>) or a dot
    /// (<c>KDE.JA.AA</c>), or is seven letters as some ICD-10-PCS codes are (<c>GZFZZZZ</c>).
    /// </summary>
    public static bool IsCodeLike(string code, InsuranceCodeKind kind) => code.Length <= MaxCodeLength && (kind == InsuranceCodeKind.Diagnosis
        ? code.Length >= 3 && DiagnosisCode().IsMatch(code) && code.Any(char.IsAsciiDigit)
        : code.Length >= 4 && ProcedureCode().IsMatch(code)
            && (code.Any(char.IsAsciiDigit) || code.Contains('.', StringComparison.Ordinal) || PcsLike().IsMatch(code)));

    /// <summary>Whether <paramref name="code"/> (upper case) has the form of an ICD-10 code: <c>L03.1</c>, <c>L03.115</c>, <c>K358</c>.</summary>
    internal static bool IsIcd10Like(string code) => Icd10Like().IsMatch(code);

    /// <summary>
    /// Whether text after a comma starts a new entry: it starts with a code whose form leaves no doubt (an ICD-10 or ICD-11
    /// stem code; an ICD-10-PCS code with a digit, an HBP code, an ICD-9-CM code or a CPT code), not a word of the
    /// description. A code the catalogues may not hold is read all the same, for the check to refuse it, not to pass unread.
    /// </summary>
    private static bool StartsNewEntry(string text, InsuranceCodeKind kind) =>
        LeadingCode(text, kind) is { } code && (kind == InsuranceCodeKind.Diagnosis
            ? Icd10Like().IsMatch(code) || Icd11Like().IsMatch(code)
            : (PcsLike().IsMatch(code) && code.Any(char.IsAsciiDigit)) || HbpLike().IsMatch(code)
                || Icd9CmLike().IsMatch(code) || CptLike().IsMatch(code));

    /// <summary>Each entry (without its bullet or number) with the code it starts with, or null when it starts with none.</summary>
    private static IEnumerable<(string? Code, string Text)> Segments(string? text, InsuranceCodeKind kind)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        foreach (var line in text.Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(',');
            var entry = parts[0];
            foreach (var part in parts.Skip(1))
            {
                if (StartsNewEntry(WithoutMarker(part.Trim()), kind))
                {
                    if (Entry(entry, kind) is { } ended)
                    {
                        yield return ended;
                    }

                    entry = part;
                }
                else
                {
                    entry += "," + part;
                }
            }

            if (Entry(entry, kind) is { } last)
            {
                yield return last;
            }
        }
    }

    private static (string? Code, string Text)? Entry(string text, InsuranceCodeKind kind)
    {
        var entry = WithoutMarker(text.Trim());
        if (entry.Length == 0)
        {
            return null;
        }

        return LeadingCode(entry, kind) is { } code && IsCodeLike(code, kind) ? (code, entry) : (null, entry);
    }

    /// <summary>The first word of an entry as a code: upper case, without a trailing dot or a dagger or asterisk mark.</summary>
    private static string? LeadingCode(string entry, InsuranceCodeKind kind)
    {
        var match = (kind == InsuranceCodeKind.Diagnosis ? LeadingDiagnosis() : LeadingProcedure()).Match(entry);
        return match.Success ? match.Groups["code"].Value.ToUpperInvariant() : null;
    }

    private static string WithoutMarker(string entry) => ListMarker().Replace(entry, string.Empty, 1);

    [GeneratedRegex(@"^(?<code>[A-Za-z0-9]+(?:[.&/][A-Za-z0-9]+)*)", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingDiagnosis();

    [GeneratedRegex(@"^(?<code>[A-Za-z0-9]+(?:\.[A-Za-z0-9]+)*)", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingProcedure();

    /// <summary>The characters of a diagnosis code, as Medical records' catalogue screen allows them.</summary>
    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9.&/]*$", RegexOptions.CultureInvariant)]
    private static partial Regex DiagnosisCode();

    /// <summary>The characters of a procedure code, as Medical records' catalogue screen allows them.</summary>
    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9.]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ProcedureCode();

    /// <summary>
    /// A bullet, dash or asterisk, or a number with a dot or bracket and a space ("1. ", "2) "), before an entry; a dotted
    /// code ("51.23") is not one.
    /// </summary>
    [GeneratedRegex(@"^(?:[-–—•·*]+\s*|\(?[0-9]{1,2}[.)]\s+)", RegexOptions.CultureInvariant)]
    private static partial Regex ListMarker();

    [GeneratedRegex(@"^[A-Z][0-9]{2}(?:\.?[0-9A-Z]{1,4})?$", RegexOptions.CultureInvariant)]
    private static partial Regex Icd10Like();

    [GeneratedRegex(@"^[0-9A-HJ-NP-Z][A-HJ-NP-Z][0-9][0-9A-HJ-NP-Z](?:\.[0-9A-HJ-NP-Z]{1,4})?$", RegexOptions.CultureInvariant)]
    private static partial Regex Icd11Like();

    [GeneratedRegex(@"^[0-9A-HJ-NP-Z]{7}$", RegexOptions.CultureInvariant)]
    private static partial Regex PcsLike();

    [GeneratedRegex(@"^[A-Z]{2}[0-9]{3}[A-Z]?$", RegexOptions.CultureInvariant)]
    private static partial Regex HbpLike();

    /// <summary>An ICD-9-CM procedure code (<c>51.23</c>), of a system Medical records may add to the procedure catalogue.</summary>
    [GeneratedRegex(@"^[0-9]{2}\.[0-9]{1,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex Icd9CmLike();

    /// <summary>A CPT code (<c>47562</c>, or <c>0042T</c> of its category III).</summary>
    [GeneratedRegex(@"^[0-9]{4}[0-9FTU]$", RegexOptions.CultureInvariant)]
    private static partial Regex CptLike();
}
